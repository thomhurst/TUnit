#if NET
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TUnit.Core;
using TUnit.Engine.Configuration;

namespace TUnit.Engine.Reporters.Html;

internal sealed class ActivityCollector : IDisposable
{
    // Cap external (non-TUnit) spans to keep the report manageable. Applied per test,
    // or per trace when the test-case association can't be determined (e.g. broken
    // Activity.Parent chains from async connection pooling). TUnit's own spans are
    // always captured regardless. Soft cap — intentionally racy for performance; may
    // be slightly exceeded under high concurrency. Override via
    // EnvironmentConstants.MaxOtelExternalSpans for users with busy SUTs.
    private const int DefaultMaxExternalSpans = 100;
    internal static readonly int MaxExternalSpans = ResolveExternalSpanCap();

    private static int _capWarningEmitted;

    private static int ResolveExternalSpanCap()
    {
        var raw = Environment.GetEnvironmentVariable(EnvironmentConstants.MaxOtelExternalSpans);
        if (!string.IsNullOrEmpty(raw)
            && int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            return parsed;
        }

        return DefaultMaxExternalSpans;
    }

    private static void WarnCapHitOnce()
    {
        // CompareExchange avoids re-writing the flag on every overflow span once the
        // cap has been breached — on busy SUTs this runs at every dropped span.
        if (Interlocked.CompareExchange(ref _capWarningEmitted, 1, 0) == 0)
        {
            ReporterConsole.Error.WriteLine(
                $"[TUnit] External span cap of {MaxExternalSpans} reached; subsequent spans will be dropped. " +
                $"Set {EnvironmentConstants.MaxOtelExternalSpans} to raise the limit.");
        }
    }

    // Process-wide pointer to the currently-running collector, used by the OTLP receiver
    // (in TUnit.OpenTelemetry) to feed external spans without an explicit wiring step.
    // KNOWN LIMITATION (#6001): under MTP server mode with multiple concurrent sessions in
    // one host, only the first-started session claims this slot — subsequent sessions'
    // HtmlReporters end up sharing collectors with the first, and once the first session
    // stops the slot is cleared while later sessions are still running. Acceptable for the
    // common case (single session per host) and orthogonal to the discovery/execution race
    // fixes in #6001; a session-keyed registry is the proper long-term fix.
    private static ActivityCollector? _current;

    public static ActivityCollector? Current => _current;

    // All trace/span ID dictionaries use OrdinalIgnoreCase because external spans
    // arrive hex-encoded as uppercase (Convert.ToHexString) while in-process Activity
    // IDs serialize lowercase. Without case-insensitive keys the two would split into
    // separate buckets for the same logical trace.
    // One bucket per trace — and every test case starts its own trace, so this holds one
    // bucket per test. A ConcurrentQueue's first segment alone is several hundred bytes;
    // SpanBucket is a small locked list since a trace's spans rarely contend.
    private readonly ConcurrentDictionary<string, SpanBucket> _spansByTrace = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _externalSpanCountsByTest = new(StringComparer.OrdinalIgnoreCase);
    // Fallback per-trace cap for external spans whose parent chain is broken
    // (e.g. Npgsql async pooling where Activity.Parent is null but traceId is correct).
    private readonly ConcurrentDictionary<string, int> _externalSpanCountsByTrace = new(StringComparer.OrdinalIgnoreCase);
    // Known test case span IDs, populated at activity start time so they're available
    // before child spans stop (children stop before parents in Activity ordering).
    private readonly ConcurrentDictionary<string, byte> _testCaseSpanIds = new(StringComparer.OrdinalIgnoreCase);
    // Fast-path cache of trace IDs that should be collected. Subsumes TraceRegistry lookups
    // so that subsequent activities on the same trace avoid cross-class dictionary checks.
    private readonly ConcurrentDictionary<string, byte> _knownTraceIds = new(StringComparer.OrdinalIgnoreCase);
    private ActivityListener? _listener;
    private Action<SpanData>? _externalSinkDelegate;

    public void Start()
    {
        // First-started-wins: HtmlReporter creates one collector per session before any
        // test runs, so this slot is claimed for the rest of the session. Later ad-hoc
        // collectors (e.g. created from a test) don't race-steal the global pointer.
        Interlocked.CompareExchange(ref _current, this, null);
        _externalSinkDelegate = IngestExternalSpan;
        ExternalSpanSink.Register(_externalSinkDelegate);
        // Listen to ALL sources so we can capture child spans from HttpClient, ASP.NET Core,
        // EF Core, etc. The Sample callback uses smart filtering to avoid overhead: only spans
        // belonging to known test traces are fully recorded; everything else gets PropagationData
        // (near-zero cost — enables context flow without timing/tags).
        _listener = new ActivityListener
        {
            ShouldListenTo = static _ => true,
            Sample = SampleActivity,
            SampleUsingParentId = SampleActivityUsingParentId,
            ActivityStarted = OnActivityStarted,
            ActivityStopped = OnActivityStopped
        };

        ActivitySource.AddActivityListener(_listener);
    }

    private ActivitySamplingResult SampleActivity(ref ActivityCreationOptions<ActivityContext> options)
    {
        var sourceName = options.Source.Name;

        // TUnit/Microsoft.Testing sources: always record, register trace
        if (IsTUnitSource(sourceName))
        {
            if (options.Parent.TraceId != default)
            {
                MarkTraceKnown(options.Parent.TraceId.ToString());
            }

            return ActivitySamplingResult.AllDataAndRecorded;
        }

        // No parent trace → nothing to correlate with
        if (options.Parent.TraceId == default)
        {
            return ActivitySamplingResult.PropagationData;
        }

        var parentTraceId = options.Parent.TraceId.ToString();

        // Parent trace is known (child of a TUnit activity, e.g. HttpClient)
        if (_knownTraceIds.ContainsKey(parentTraceId))
        {
            return ActivitySamplingResult.AllDataAndRecorded;
        }

        // Trace registered via TestContext.RegisterTrace
        if (TraceRegistry.IsRegistered(parentTraceId))
        {
            MarkTraceKnown(parentTraceId);
            return ActivitySamplingResult.AllDataAndRecorded;
        }

        // Everything else: create the Activity for context propagation but no timing/tags
        return ActivitySamplingResult.PropagationData;
    }

    private ActivitySamplingResult SampleActivityUsingParentId(ref ActivityCreationOptions<string> options)
    {
        if (IsTUnitSource(options.Source.Name))
        {
            return ActivitySamplingResult.AllDataAndRecorded;
        }

        // Try to extract the trace ID from W3C format: "00-{32-hex-traceId}-{16-hex-spanId}-{2-hex-flags}"
        var parentId = options.Parent;
        if (parentId is { Length: >= 35 } && parentId[2] == '-')
        {
            var traceIdStr = parentId.Substring(3, 32);
            if (_knownTraceIds.ContainsKey(traceIdStr) || TraceRegistry.IsRegistered(traceIdStr))
            {
                MarkTraceKnown(traceIdStr);
                return ActivitySamplingResult.AllDataAndRecorded;
            }
        }

        return ActivitySamplingResult.PropagationData;
    }

    public void Stop()
    {
        Interlocked.CompareExchange(ref _current, null, this);
        if (_externalSinkDelegate is { } sink)
        {
            ExternalSpanSink.Unregister(sink);
            _externalSinkDelegate = null;
        }
        _listener?.Dispose();
        _listener = null;
    }

    /// <summary>
    /// Marks a trace ID as eligible for external span ingestion. Called by the OTLP
    /// receiver when the test process has started or observed a trace that external
    /// processes (e.g. a WebApplicationFactory SUT) may report spans against.
    /// </summary>
    internal void RegisterExternalTrace(string traceId)
    {
        MarkTraceKnown(traceId);
    }

    /// <summary>
    /// Enqueues an externally-sourced span (typically from an OTLP receiver) into
    /// the report. Dropped if the trace is not known, or if per-test/per-trace caps
    /// for external spans have been exceeded.
    /// </summary>
    internal void IngestExternalSpan(SpanData span)
    {
        if (!_knownTraceIds.ContainsKey(span.TraceId))
        {
            if (!TraceRegistry.IsRegistered(span.TraceId))
            {
                return;
            }

            MarkTraceKnown(span.TraceId);
        }

        // Prefer per-test cap when the span's direct parent is a known test case span.
        // Falls back to per-trace cap otherwise, mirroring OnActivityStopped's logic.
        if (span.ParentSpanId is { } parentSpanId && _testCaseSpanIds.ContainsKey(parentSpanId))
        {
            if (_externalSpanCountsByTest.TryGetValue(parentSpanId, out var existing) && existing >= MaxExternalSpans)
            {
                WarnCapHitOnce();
                return;
            }

            var count = _externalSpanCountsByTest.AddOrUpdate(parentSpanId, 1, static (_, c) => c + 1);
            if (count > MaxExternalSpans)
            {
                WarnCapHitOnce();
                return;
            }
        }
        else
        {
            if (_externalSpanCountsByTrace.TryGetValue(span.TraceId, out var existing) && existing >= MaxExternalSpans)
            {
                WarnCapHitOnce();
                return;
            }

            var count = _externalSpanCountsByTrace.AddOrUpdate(span.TraceId, 1, static (_, c) => c + 1);
            if (count > MaxExternalSpans)
            {
                WarnCapHitOnce();
                return;
            }
        }

        var bucket = _spansByTrace.GetOrAdd(span.TraceId, static _ => new SpanBucket());
        bucket.Add(span);
    }

    public SpanData[] GetAllSpans()
    {
        var all = new List<SpanData>();
        foreach (var kvp in _spansByTrace)
        {
            kvp.Value.CopyTo(all);
        }

        return all.ToArray();
    }

    /// <summary>
    /// Builds a lookup from TestNode UID to (TraceId, SpanId) by finding the root
    /// "test case" span for each test via the <c>tunit.test.node_uid</c> activity tag.
    /// </summary>
    public Dictionary<string, (string TraceId, string SpanId)> GetTestSpanLookup()
    {
        var lookup = new Dictionary<string, (string, string)>();

        foreach (var kvp in _spansByTrace)
        {
            foreach (var span in kvp.Value.Snapshot())
            {
                if (span.Tags is null)
                {
                    continue;
                }

                foreach (var tag in span.Tags)
                {
                    if (tag.Key == TUnitActivitySource.TagTestNodeUid && !string.IsNullOrEmpty(tag.Value))
                    {
                        lookup[tag.Value] = (span.TraceId, span.SpanId);
                        break;
                    }
                }
            }
        }

        return lookup;
    }

    private void OnActivityStarted(Activity activity)
    {
        // Register TUnit activities' trace IDs early so child spans from other sources
        // (HttpClient, EF Core, etc.) can be sampled correctly. This is especially
        // important for test case activities that start their own trace (parentContext: default),
        // since their traceId is only assigned by the runtime after StartActivity returns.
        if (IsTUnitSource(activity.Source.Name))
        {
            MarkTraceKnown(activity.TraceId.ToString());

            // Register test case span IDs early so they're available for child span lookups.
            // Children stop before parents in Activity ordering, so we need this pre-registered.
            if (activity.GetTagItem(TUnitActivitySource.TagTestNodeUid) is not null)
            {
                _testCaseSpanIds.TryAdd(activity.SpanId.ToString(), 0);
            }
        }
    }

    private string? FindTestCaseAncestor(Activity activity)
    {
        // First: walk in-memory parent chain (works when parent Activity is alive)
        var current = activity.Parent;
        while (current is not null)
        {
            if (IsTUnitSource(current.Source.Name) &&
                current.GetTagItem(TUnitActivitySource.TagTestNodeUid) is not null)
            {
                return current.SpanId.ToString();
            }

            current = current.Parent;
        }

        // Fallback: check if the direct ParentSpanId is a known test case span.
        // Note: only one level — deeper broken chains fall through to the per-trace cap.
        // This handles Npgsql async pooling where the direct parent reference is broken
        // but W3C ParentSpanId is still correct.
        if (activity.ParentSpanId != default)
        {
            var parentSpanId = activity.ParentSpanId.ToString();
            if (_testCaseSpanIds.ContainsKey(parentSpanId))
            {
                return parentSpanId;
            }
        }

        return null;
    }

    // ConcurrentDictionary.TryAdd takes a bucket lock even when the key is already present.
    // Nearly every call here repeats a known trace (each span reports its trace at sample,
    // start and stop), so check lock-free first to keep parallel tests off the lock stripes.
    private void MarkTraceKnown(string traceId)
    {
        if (!_knownTraceIds.ContainsKey(traceId))
        {
            _knownTraceIds.TryAdd(traceId, 0);
        }
    }

    private static bool IsTUnitSource(string sourceName) =>
        sourceName.StartsWith("TUnit", StringComparison.Ordinal) ||
        sourceName.StartsWith("Microsoft.Testing", StringComparison.Ordinal);

    private static string EnrichSpanName(Activity activity)
    {
        var displayName = activity.DisplayName;

        // Look up the semantic name tag to produce a more descriptive label
        var tagKey = displayName switch
        {
            TUnitActivitySource.SpanTestCase => TUnitActivitySource.TagTestCaseName,
            TUnitActivitySource.SpanTestSuite => TUnitActivitySource.TagTestSuiteName,
            TUnitActivitySource.SpanTestAssembly => TUnitActivitySource.TagAssemblyName,
            _ => null
        };

        if (tagKey is not null)
        {
            var value = activity.GetTagItem(tagKey)?.ToString();
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return displayName;
    }

    private void OnActivityStopped(Activity activity)
    {
        var traceId = activity.TraceId.ToString();
        var isTUnit = IsTUnitSource(activity.Source.Name);

        // TUnit activities always register their own trace ID. This catches root activities
        // (e.g. "test session") whose TraceId is assigned by the runtime after sampling,
        // so it couldn't be registered in SampleActivity where only the parent TraceId is known.
        if (isTUnit)
        {
            MarkTraceKnown(traceId);
        }
        else if (!_knownTraceIds.ContainsKey(traceId))
        {
            return;
        }

        // Cap external spans per test to keep the report size manageable.
        // TUnit's own spans are always captured — they're essential for the report.
        if (!isTUnit)
        {
            var testSpanId = FindTestCaseAncestor(activity);
            if (testSpanId is not null)
            {
                var count = _externalSpanCountsByTest.AddOrUpdate(testSpanId, 1, (_, c) => c + 1);
                if (count > MaxExternalSpans)
                {
                    WarnCapHitOnce();
                    return;
                }
            }
            else
            {
                // Fallback cap by trace ID to prevent unbounded growth for spans
                // with broken parent chains (e.g., Npgsql async connection pooling).
                var count = _externalSpanCountsByTrace.AddOrUpdate(traceId, 1, (_, c) => c + 1);
                if (count > MaxExternalSpans)
                {
                    WarnCapHitOnce();
                    return;
                }
            }
        }

        var bucket = _spansByTrace.GetOrAdd(traceId, static _ => new SpanBucket());

        // Enumerate* struct enumerators instead of LINQ ToArray over the IEnumerable
        // properties: no boxed enumerator or intermediate array per span. Two passes over
        // the (short) linked lists — count, then fill — keep the arrays exactly sized.
        // Another thread can still add or remove tags/events/links on the activity between
        // the passes, so the fill pass is bounded by the count and the array trimmed to what
        // it actually saw. An exception here would escape through Activity.Stop() into
        // whatever code stopped the activity.
        var tags = ToReportKeyValues(activity.EnumerateTagObjects());

        SpanEvent[]? events = null;
        var eventCount = 0;
        foreach (ref readonly var _ in activity.EnumerateEvents())
        {
            eventCount++;
        }

        if (eventCount > 0)
        {
            events = new SpanEvent[eventCount];
            var i = 0;
            foreach (ref readonly var evt in activity.EnumerateEvents())
            {
                if (i == events.Length)
                {
                    break;
                }

                events[i++] = new SpanEvent
                {
                    Name = evt.Name,
                    TimestampMs = evt.Timestamp.ToUnixTimeMilliseconds(),
                    Tags = ToReportKeyValues(evt.EnumerateTagObjects())
                };
            }

            events = TrimToFilled(events, i);
        }

        var parentSpanId = activity.ParentSpanId != default ? activity.ParentSpanId.ToString() : null;

        SpanLink[]? links = null;
        var linkCount = 0;
        foreach (ref readonly var _ in activity.EnumerateLinks())
        {
            linkCount++;
        }

        if (linkCount > 0)
        {
            links = new SpanLink[linkCount];
            var i = 0;
            foreach (ref readonly var link in activity.EnumerateLinks())
            {
                if (i == links.Length)
                {
                    break;
                }

                links[i++] = new SpanLink
                {
                    TraceId = link.Context.TraceId.ToString(),
                    SpanId = link.Context.SpanId.ToString()
                };
            }

            links = TrimToFilled(links, i);
        }

        var statusStr = activity.Status switch
        {
            ActivityStatusCode.Ok => "Ok",
            ActivityStatusCode.Error => "Error",
            _ => "Unset"
        };

        var spanData = new SpanData
        {
            TraceId = traceId,
            SpanId = activity.SpanId.ToString(),
            ParentSpanId = parentSpanId,
            Name = EnrichSpanName(activity),
            SpanType = activity.DisplayName,
            Source = activity.Source.Name,
            Kind = activity.Kind.ToString(),
            StartTimeMs = activity.StartTimeUtc.Subtract(DateTime.UnixEpoch).TotalMilliseconds,
            DurationMs = activity.Duration.TotalMilliseconds,
            Status = statusStr,
            StatusMessage = activity.StatusDescription,
            Tags = tags,
            Events = events,
            Links = links
        };

        bucket.Add(spanData);

        // Cleanup: remove test case span from tracking sets once it stops.
        // All child spans will have already stopped by this point (children stop before parents).
        if (isTUnit && activity.GetTagItem(TUnitActivitySource.TagTestNodeUid) is not null)
        {
            var spanId = activity.SpanId.ToString();
            _testCaseSpanIds.TryRemove(spanId, out _);
            _externalSpanCountsByTest.TryRemove(spanId, out _);
            _externalSpanCountsByTrace.TryRemove(traceId, out _);
        }
    }

    private static ReportKeyValue[]? ToReportKeyValues(Activity.Enumerator<KeyValuePair<string, object?>> tagObjects)
    {
        var count = 0;
        foreach (ref readonly var _ in tagObjects)
        {
            count++;
        }

        if (count == 0)
        {
            return null;
        }

        var result = new ReportKeyValue[count];
        var i = 0;
        foreach (ref readonly var tag in tagObjects)
        {
            if (i == result.Length)
            {
                break;
            }

            result[i++] = new ReportKeyValue
            {
                Key = tag.Key,
                Value = FormatTagValue(tag.Value)
            };
        }

        return TrimToFilled(result, i);
    }

    /// <summary>
    /// Formats an Activity tag value for the report. Numbers use the invariant culture so
    /// <c>0.2</c> never renders as <c>0,2</c>, and OpenTelemetry array attributes (such as
    /// <c>string[]</c> or <c>int[]</c>) become JSON arrays instead of <c>System.String[]</c>.
    /// </summary>
    internal static string FormatTagValue(object? value) => FormatTagValue(value, depth: 0);

    // OpenTelemetry arrays are flat; nesting is capped so a self-referencing object[] can't
    // overflow the stack inside Activity.Stop().
    private const int MaxArrayDepth = 8;

    private static string FormatTagValue(object? value, int depth)
    {
        switch (value)
        {
            case null:
                return "";
            case string s:
                return s;
            case bool b:
                return b ? "true" : "false";
            // OpenTelemetry only defines arrays of primitives; other collections keep ToString()
            // rather than being enumerated inside Activity.Stop().
            case Array items:
                return depth >= MaxArrayDepth ? "[…]" : FormatArray(items, depth + 1);
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            default:
                return value.ToString() ?? "";
        }
    }

    private static string FormatArray(Array items, int depth)
    {
        if (items.Length == 0)
        {
            return "[]";
        }

        var sb = new StringBuilder("[");
        var first = true;
        foreach (var item in items)
        {
            if (!first)
            {
                sb.Append(',');
            }

            first = false;
            switch (item)
            {
                case null:
                    sb.Append("null");
                    break;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    break;
                case string or char:
                    sb.Append('"').Append(JsonEncodedText.Encode(item.ToString()!, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString()).Append('"');
                    break;
                case double d when !double.IsFinite(d):
                case float f when !float.IsFinite(f):
                    // NaN/Infinity aren't valid JSON; matches the OTLP receiver.
                    sb.Append("null");
                    break;
                case IFormattable formattable when item is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    sb.Append(formattable.ToString(null, CultureInfo.InvariantCulture));
                    break;
                case Array nested:
                    sb.Append(depth >= MaxArrayDepth ? "null" : FormatArray(nested, depth + 1));
                    break;
                default:
                    sb.Append('"').Append(JsonEncodedText.Encode(FormatTagValue(item, depth), JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString()).Append('"');
                    break;
            }
        }

        return sb.Append(']').ToString();
    }

    private static T[]? TrimToFilled<T>(T[] array, int filled)
    {
        if (filled == array.Length)
        {
            return array;
        }

        if (filled == 0)
        {
            return null;
        }

        Array.Resize(ref array, filled);
        return array;
    }

    public void Dispose()
    {
        Stop();
    }

    /// <summary>
    /// Spans recorded for one trace, in arrival order. Writers are the activity listener and
    /// the OTLP receiver; reads happen at report time, so contention is negligible.
    /// </summary>
    private sealed class SpanBucket
    {
        private readonly List<SpanData> _spans = new(4);

        public void Add(SpanData span)
        {
            lock (_spans)
            {
                _spans.Add(span);
            }
        }

        public void CopyTo(List<SpanData> destination)
        {
            lock (_spans)
            {
                destination.AddRange(_spans);
            }
        }

        public SpanData[] Snapshot()
        {
            lock (_spans)
            {
                return _spans.ToArray();
            }
        }
    }
}
#endif
