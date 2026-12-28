#if NET
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Testing.Platform.CommandLine;
using TUnit.Core;
using TUnit.Engine.ImpactData;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Services;

internal sealed class ImpactSession : IDisposable
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>? _hits;
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, byte>>? _methods;
    private readonly ConcurrentDictionary<string, string>? _parents;
    private readonly ConcurrentDictionary<int, byte>? _shared;
    private readonly ConcurrentDictionary<string, byte>? _skipped;
    // Only exists while recording.
    private static AsyncLocal<bool>? _inSharedHook;
    private readonly string? _record = Environment.GetEnvironmentVariable("TUNIT_IMPACT_RECORD_DIRECTORY")
        ?? Environment.GetEnvironmentVariable("TUNIT_IMPACT_RECORD");
    private readonly ActivityListener? _listener;
    private readonly ImpactTraceMap? _traces;
    private readonly string? _shadow = Environment.GetEnvironmentVariable("TUNIT_IMPACT_SHADOW");
    private readonly ConcurrentQueue<(ImpactOutcome Outcome, bool Child)>? _outcomes;
    private HashSet<string>? _excluded;
    private HashSet<string>? _expected;
    private HashSet<string>? _placeholders;
    private readonly ConcurrentDictionary<string, byte>? _finished;
    internal CancellationToken FailFast { get; set; }
    private volatile bool _cancelled;

    private readonly string? _planPath;
    private readonly ICommandLineOptions _options;
    private readonly ISessionMessageLogger _logger;

    internal ImpactSession(ICommandLineOptions options, ISessionMessageLogger logger)
    {
        _options = options;
        _planPath = options.TryGetOptionArgumentList("impact-plan", out var paths) ? paths[0] : null;
        _logger = logger;
        var shadow = _shadow != null || options.TryGetOptionArgumentList("impact-shadow", out _);
        if (shadow || _record != null)
        {
            _finished = new();
        }

        if (shadow)
        {
            _outcomes = new();
        }

        if (_record == null)
        {
            return;
        }

        // The record command injects calls only into private copies of application binaries.
        _hits = new();
        _methods = new();
        _parents = new();
        _shared = new();
        _skipped = new();
        _inSharedHook = new();
        AppContext.SetData("TUnit.Impact.Hit", (Action<int>)Hit);
        _traces = new();
        TraceRegistry.ImpactOwner = _traces.Register;
        TraceRegistry.ImpactLink = _traces.Link;
        TraceRegistry.ImpactService = _traces.Observe;
        _listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                foreach (var link in activity.Links)
                {
                    _traces.Link(activity.TraceId.ToString(), link.Context.TraceId.ToString());
                }

                foreach (var key in TraceRegistry.ImpactTags)
                {
                    if (activity.GetTagItem(key) is string service)
                    {
                        _traces.Observe(activity.TraceId.ToString(), service);
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>
    /// Marks the current async flow as a session, assembly or class hook. The first test that needs such a hook runs it,
    /// so its calls would otherwise count for that test alone.
    /// </summary>
    internal static void EnterSharedHook()
    {
        if (_inSharedHook is { } shared)
        {
            shared.Value = true;
        }
    }

    private void Hit(int method)
    {
        if (TestContext.Current == null || _inSharedHook?.Value == true)
        {
            _shared!.TryAdd(method, 0);
        }

        if (TestContext.Current?.Metadata.TestDetails is { } test)
        {
            Add(_methods!, test.TestId, method);
        }
    }

    private static void Add<T>(ConcurrentDictionary<string, ConcurrentDictionary<T, byte>> hits, string id, T key) where T : notnull =>
        hits.GetOrAdd(id, static _ => new ConcurrentDictionary<T, byte>()).TryAdd(key, 0);

    // Attribute the hits of runtime variants to the test that created them.
    private Dictionary<string, T[]> MergeVariants<T>(ConcurrentDictionary<string, ConcurrentDictionary<T, byte>> hits, IComparer<T> order)
        where T : notnull =>
        hits.GroupBy(p => _parents!.TryGetValue(p.Key, out var parent) ? parent : p.Key)
            .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Value.Keys).Distinct().Order(order).ToArray());

    private static string? BuildMetadata(string name) =>
        Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "TUnit.Impact." + name)?.Value;

    internal bool RequiresFullDiscovery => _planPath != null || _outcomes != null;

    private static string Id(AbstractExecutableTest test) => test.Context.Metadata.TestDetails.TestId;

    internal async ValueTask PrepareAsync(IReadOnlyCollection<AbstractExecutableTest> tests,
        CancellationToken token)
    {
        // The execution filter may omit a deferred prerequisite that the
        // dependency resolver adds back later. Classify before that filter.
        if (_outcomes != null)
        {
            _placeholders = tests.OfType<DeferredEnumerationExecutableTest>()
                .Select(t => t.Context.Metadata.TestDetails.TestId).ToHashSet();
        }

        if (_planPath != null)
        {
            try
            {
                var host = await ImpactPlan.CreateAsync(BuildMetadata("Framework"), tests.Select(Id), [], token).ConfigureAwait(false);
                var (excluded, digest) = await host.ReadAsync(_planPath, token).ConfigureAwait(false);
                _excluded = excluded;
                _logger.LogSessionMessage($"Replaying Impact plan SHA-256 {digest}.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _excluded = null;
                _logger.LogSessionMessage($"Impact plan unavailable ({ex.Message}). Running all matching tests.");
            }

            return;
        }

        var directory = Environment.GetEnvironmentVariable("TUNIT_IMPACT_MANIFEST");
        var exclusions = Environment.GetEnvironmentVariable("TUNIT_IMPACT_EXCLUSIONS");
        var native = _options.TryGetOptionArgumentList("impact", out _);
        if (directory == null && !native && exclusions == null)
        {
            return;
        }

        var export = _options.TryGetOptionArgumentList("impact-export", out var outputs);
        if (export && tests.Count == 0)
        {
            _logger.LogSessionMessage("Impact plan not exported because discovery found no tests.");
            return;
        }

        var temporary = native ? Directory.CreateTempSubdirectory("tunit-impact-") : null;
        try
        {
            if (temporary != null)
            {
                directory = temporary.FullName;
            }

            if (directory != null)
            {
                var manifest = new ImpactManifest(Assembly.GetEntryAssembly()?.GetName().Name ?? "",
                    tests.Select(t =>
                    {
                        var d = t.Context.Metadata.TestDetails;
                        var links = d.CustomPropertiesIfCreated?.Where(p => p.Key.StartsWith("TUnit.Impact.", StringComparison.Ordinal))
                            .ToDictionary(p => p.Key.Substring("TUnit.Impact.".Length), p => p.Value) ?? [];
                        return new ImpactTest(d.TestId, d.ClassType.FullName ?? d.ClassType.Name, d.MethodName, links);
                    }).ToArray(), Framework: BuildMetadata("Framework"));
                var file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(manifest, ImpactJson.Default.ImpactManifest), token).ConfigureAwait(false);

                if (native)
                {
                    exclusions = await SelectAsync(file, token).ConfigureAwait(false);
                }
            }

            if (exclusions != null)
            {
                var data = await File.ReadAllTextAsync(exclusions, token).ConfigureAwait(false);
                _excluded = new HashSet<string>(JsonSerializer.Deserialize(data, ImpactJson.Default.StringArray)!);
            }

            if (export)
            {
                var plan = await ImpactPlan.CreateAsync(BuildMetadata("Framework"), tests.Select(Id),
                    _excluded ?? [], token).ConfigureAwait(false);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, ImpactPlanJson.Default.ImpactPlan);
                await File.WriteAllBytesAsync(outputs![0], bytes, token).ConfigureAwait(false);
                _logger.LogSessionMessage($"Exported Impact plan SHA-256 {ImpactPlan.Digest(bytes)}.");
            }
        }
        finally
        {
            temporary?.Delete(true);
        }
    }

    private async Task<string?> SelectAsync(string file, CancellationToken token)
    {
        var options = new Dictionary<string, string[]>();
        if (_options.TryGetOptionArgumentList("base", out var values))
        {
            options["base"] = values;
        }

        if (_options.TryGetOptionArgumentList("impact-semantic", out _))
        {
            options["semantic"] = [];
        }

        var explain = _options.TryGetOptionArgumentList("impact-explain", out _);
        if (explain)
        {
            options["explain"] = [];
        }

        if (BuildMetadata("Configuration") is not { Length: > 0 } configuration)
        {
            // Without the build variant, a conditional dependency could be missed.
            _logger.LogSessionMessage("Impact build metadata unavailable. Running all matching tests.");
            return null;
        }

        options["configuration"] = [configuration];
        if (BuildMetadata("Runtime") is { Length: > 0 } runtime)
        {
            options["runtime"] = [runtime];
        }

        await new ImpactRequest("select", options, file).RunAsync(token, message => _logger.LogSessionMessage(message)).ConfigureAwait(false);

        if (explain)
        {
            _logger.LogSessionMessage(await File.ReadAllTextAsync(file + ".explanation", token).ConfigureAwait(false));
        }

        return file + ".excluded";
    }

    internal bool IsFiltering => _excluded != null && _outcomes == null;
    internal bool Include(AbstractExecutableTest test) => _excluded == null || !_excluded.Contains(Id(test));

    internal void ReportEmptyIntersection()
    {
        if (_planPath != null)
        {
            _logger.LogSessionMessage("Impact plan: empty intersection with matching tests.");
        }
    }

    internal void Expect(IReadOnlyCollection<AbstractExecutableTest> roots, IReadOnlyCollection<AbstractExecutableTest> expanded)
    {
        if (_finished != null)
        {
            _expected = expanded.Select(Id).ToHashSet();
        }

        if (_outcomes != null && _excluded != null)
        {
            // A prerequisite outside the filter is only selected if a selected root needs it.
            var selected = TestDiscoveryService.ExpandPrerequisites(roots.Where(Include));
            _excluded = _expected!.Except(selected.Select(Id)).ToHashSet();
        }
    }

    internal void Skipped(TestContext context, bool cancelled)
    {
        if (cancelled)
        {
            _cancelled = true;
        }

        var id = context.ParentTestId ?? context.Metadata.TestDetails.TestId;
        _finished?.TryAdd(id, 0);
        _skipped?.TryAdd(id, 0);
        if (!cancelled)
        {
            _outcomes?.Enqueue((new ImpactOutcome(id, false, _excluded?.Contains(id) == true, 0, Skipped: true),
                context.ParentTestId != null));
        }
    }

    internal void Completed(TestContext context, bool failed)
    {
        if (_parents != null && context.ParentTestId is { } parent)
        {
            _parents[context.Metadata.TestDetails.TestId] = parent;
        }

        if (_finished == null)
        {
            return;
        }

        var id = context.ParentTestId ?? context.Metadata.TestDetails.TestId;
        _finished.TryAdd(id, 0);
        if (_outcomes == null)
        {
            return;
        }

        var elapsed = context.Execution.TestEnd - context.Execution.TestStart;
        _outcomes.Enqueue((new ImpactOutcome(id, failed, _excluded?.Contains(id) == true,
            Math.Max(0, elapsed?.TotalMilliseconds ?? 0)), context.ParentTestId != null));
    }

    internal static ImpactOutcome[] Aggregate(IEnumerable<(ImpactOutcome Outcome, bool Child)> outcomes, HashSet<string>? placeholders)
    {
        return outcomes.GroupBy(item => item.Outcome.Id).Select(group =>
        {
            // Only deferred placeholders summarize their children. A test that
            // creates runtime variants executes a real body of its own.
            var omitParent = placeholders?.Contains(group.Key) == true && group.Any(item => item.Child);
            var results = group.Where(item => !omitParent || item.Child).Select(item => item.Outcome);
            return new ImpactOutcome(group.Key, group.Any(item => item.Outcome.Failed),
                group.Any(item => item.Outcome.Excluded), results.Sum(item => item.Milliseconds),
                results.All(item => item.Skipped) && !group.Any(item => item.Outcome.Failed));
        }).ToArray();
    }

    public void Dispose()
    {
        var complete = !_cancelled && !FailFast.IsCancellationRequested && _expected is { Count: > 0 }
            && _expected.All(_finished!.ContainsKey);
        if (_outcomes != null)
        {
            if (_planPath != null && _excluded == null)
            {
                // No valid comparison was possible, even if the fallback run completed.
                complete = false;
            }

            var receipt = new ImpactReceipt(Assembly.GetEntryAssembly()?.GetName().Name ?? "", Aggregate(_outcomes, _placeholders),
                complete, BuildMetadata("Framework") ?? AppContext.TargetFrameworkName);
            var scoped = _options.TryGetOptionArgumentList("treenode-filter", out var filters);
            if (_shadow != null && !scoped)
            {
                File.WriteAllText(Path.Combine(_shadow, Guid.NewGuid().ToString("N") + ".receipt"),
                    JsonSerializer.Serialize(receipt, ImpactJson.Default.ImpactReceipt));
            }
            else
            {
                var excluded = receipt.Outcomes.Where(t => t.Excluded).ToArray();
                foreach (var failure in excluded.Where(t => t.Failed))
                {
                    _logger.LogSessionMessage($"Impact would have missed failure in {failure.Id}.");
                }

                var scope = scoped ? $" shard [{string.Join(" ", filters!)}]" : "";
                _logger.LogSessionMessage($"Impact shadow{scope} ({receipt.Assembly}): {excluded.Length} of {receipt.Outcomes.Length} tests outside selection, " +
                    $"{excluded.Count(t => t.Failed)} failed. Complete: {complete}. " +
                    $"Test time: {receipt.Outcomes.Sum(t => t.Milliseconds):F1} ms, outside selection: {excluded.Sum(t => t.Milliseconds):F1} ms.");
            }
        }

        if (_record != null)
        {
            _listener?.Dispose();
            TraceRegistry.ImpactService = null;
            TraceRegistry.ImpactOwner = null;
            TraceRegistry.ImpactLink = null;
            _traces!.Flush((id, key) => Add(_hits!, id, key));
            AppContext.SetData("TUnit.Impact.Hit", null);
            _inSharedHook = null;
            var hits = MergeVariants(_hits!, StringComparer.Ordinal);
            if (Directory.Exists(_record))
            {
                // A framework may legitimately have no instrumented calls for a
                // completed test. Keep its identity for cross-target validation.
                foreach (var id in _finished!.Keys)
                {
                    hits.TryAdd(id, []);
                }

                var recording = new ImpactRecording(ImpactRecording.CurrentVersion, Environment.ProcessId,
                    Assembly.GetEntryAssembly()?.GetName().Name ?? "", complete, hits, MergeVariants(_methods!, Comparer<int>.Default),
                    _shared!.Keys.Order().ToArray(), _skipped!.Keys.Order(StringComparer.Ordinal).ToArray());
                File.WriteAllText(Path.Combine(_record, $"{Environment.ProcessId}-{Guid.NewGuid():N}.json"),
                    JsonSerializer.Serialize(recording, ImpactJson.Default.ImpactRecording));
            }
            else
            {
                File.WriteAllText(_record, JsonSerializer.Serialize(hits, ImpactJson.Default.DictionaryStringStringArray));
            }
        }
    }
}
#endif
