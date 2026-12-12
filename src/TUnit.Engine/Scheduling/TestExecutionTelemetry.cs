using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;
using TUnit.Core;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Per-test execution signals collected while adaptive parallelism is active: normalized
/// per-class latency ratios (Little's Law queueing detection), [Before(Test)] hook wait
/// share, contention/timeout failure counts, and per-test durations for execution profiling.
/// </summary>
/// <remarks>
/// Nothing is recorded until <see cref="IsObserved"/> is enabled, so runs without adaptive
/// parallelism or profiling pay a single volatile bool check.
/// </remarks>
internal sealed class TestExecutionTelemetry
{
    private const int MaxTrackedClasses = 4096;
    private const int MaxTrackedMethods = 8192;
    private const int MaxTrackedTests = 16384;

    // Ignore ultra-short tests (< 1ms) for latency-ratio calculations so timer jitter does
    // not look like 3x queueing inflation.
    private static readonly long MinLatencyBaselineTicks = Stopwatch.Frequency / 1000;

    // Require >= 5ms for per-class [Before(Test)] hook latency baselines to ignore timer jitter
    // while catching downstream queueing in shared setup hooks across unique test methods (#8003).
    private static readonly long MinHookLatencyBaselineTicks = Stopwatch.Frequency / 200;

    private volatile bool _isObserved;
    private volatile bool _recordPerTestDurations;
    private volatile bool _sessionLatencyBaselineFrozen;

    // Window accumulators guarded by _windowLock so related numerator/denominator pairs
    // (slotTicks/hookTicks and ratioSum/ratioCount) are drained as one coherent snapshot.
    private readonly Lock _windowLock = new();
    private long _windowSlotTicks;
    private long _windowHookTicks;
    private long _windowCompletions;
    private long _windowCurrentEpochCompletions;
    private long _windowFailures;
    private long _windowContentionFailures;
    private long _windowLatencyRatioMilliSum;
    private long _windowLatencyRatioCount;
    private long _currentSessionEpoch;

    // Session-wide hook wait attribution for end-of-run diagnostics.
    private long _totalSlotTicks;
    private long _totalHookTicks;
    private readonly ConcurrentDictionary<string, long> _hookWaitByClass = new(StringComparer.Ordinal);

    // Per-method symmetric EWMA baseline duration for normalized latency gradient.
    // Keyed by test method (not just class) so unrelated fast and slow methods in the same
    // class never fabricate latency inflation (#7915).
    private readonly ConcurrentDictionary<string, MethodLatencyState> _methodLatency = new(StringComparer.Ordinal);

    // Per-class [Before(Test)] hook latency baselines: gives suites of unique [Test] methods
    // sharing a setup hook (e.g. DB reset, connection/browser page acquisition) a clean
    // queueing signal when method-level baselines have not yet been seen (#8003).
    private readonly ConcurrentDictionary<string, MethodLatencyState> _hookLatency = new(StringComparer.Ordinal);

    // Optional read-only per-test duration baselines (ms) seeded from --adaptive-profile (#8003).
    private IReadOnlyDictionary<string, int>? _profileBaselinesMs;

    // Per-test observed durations (ticks) when execution profiling is enabled.
    private readonly ConcurrentDictionary<string, long> _testDurations = new(StringComparer.Ordinal);

    // Per-[ParallelLimiter] window accumulators so each limiter's policy receives its own
    // LatencyRatio and HookWaitShare rather than unrelated tests' session-wide signals.
    private readonly ConcurrentDictionary<Type, LimiterWindowState> _limiterWindows = new();

    private sealed class MethodLatencyState
    {
        // Guarded by lock on this small per-method object (contended only when rows of the
        // same method finish at the exact same microsecond).
        public double BaselineTicks;
        public int Samples;
    }

    private sealed class LimiterWindowState
    {
        public readonly Lock Sync = new();
        public readonly ConcurrentDictionary<string, MethodLatencyState> MethodLatency = new(StringComparer.Ordinal);
        public readonly ConcurrentDictionary<string, MethodLatencyState> HookLatency = new(StringComparer.Ordinal);
        public long SlotTicks;
        public long HookTicks;
        public long CurrentEpochCompletions;
        public long LatencyRatioMilliSum;
        public long LatencyRatioCount;
        public long CurrentEpoch;
        public volatile bool BaselineFrozen;
    }

    public bool IsObserved
    {
        get => _isObserved;
        set => _isObserved = value;
    }

    public bool RecordPerTestDurations
    {
        get => _recordPerTestDurations;
        set => _recordPerTestDurations = value;
    }

    /// <summary>
    /// Seeds read-only per-test duration baselines (in milliseconds) from a saved execution
    /// profile so unique test methods have exact Little's Law queueing detection on first run.
    /// </summary>
    public void SeedProfileBaselines(IReadOnlyDictionary<string, int>? testDurationsMs)
    {
        if (testDurationsMs is { Count: > 0 })
        {
            // Snapshot into an immutable private dictionary so subsequent profile saves
            // can never race with concurrent test completion lookups (#8003).
            var snapshot = new Dictionary<string, int>(testDurationsMs.Count, StringComparer.Ordinal);
            foreach (var entry in testDurationsMs)
            {
                snapshot[entry.Key] = entry.Value;
            }

            Volatile.Write(ref _profileBaselinesMs, snapshot);
        }
    }

    /// <summary>
    /// Freezes or unfreezes EWMA updates to established method latency baselines while a
    /// session-wide raise probe is active so settling rows do not erode the pre-probe reference.
    /// </summary>
    public void SetSessionLatencyBaselineFrozen(bool frozen) => _sessionLatencyBaselineFrozen = frozen;

    /// <summary>
    /// Freezes or unfreezes EWMA updates to method latency baselines for tests inside
    /// <paramref name="limiterType"/> while that limiter has an active raise probe.
    /// </summary>
    public void SetLimiterLatencyBaselineFrozen(Type limiterType, bool frozen)
    {
        if (frozen)
        {
            var state = _limiterWindows.GetOrAdd(limiterType, static _ => new LimiterWindowState());
            state.BaselineFrozen = true;
        }
        else if (_limiterWindows.TryGetValue(limiterType, out var state))
        {
            state.BaselineFrozen = false;
        }
    }

    /// <summary>
    /// Advances the session limit epoch and discards any epoch-specific completion or latency
    /// evidence that arrived under the previous epoch before the resize took effect.
    /// </summary>
    public void AdvanceSessionEpoch(long epoch)
    {
        lock (_windowLock)
        {
            Volatile.Write(ref _currentSessionEpoch, epoch);
            _windowCurrentEpochCompletions = 0;
            _windowLatencyRatioMilliSum = 0;
            _windowLatencyRatioCount = 0;
        }
    }

    /// <summary>
    /// Advances a [ParallelLimiter]'s limit epoch and resets its epoch-specific accumulators
    /// under the same lock used when recording completions.
    /// </summary>
    public void AdvanceLimiterEpoch(Type limiterType, long epoch)
    {
        var limiterWindow = _limiterWindows.GetOrAdd(limiterType, static _ => new LimiterWindowState());
        lock (limiterWindow.Sync)
        {
            Volatile.Write(ref limiterWindow.CurrentEpoch, epoch);
            limiterWindow.CurrentEpochCompletions = 0;
            limiterWindow.LatencyRatioMilliSum = 0;
            limiterWindow.LatencyRatioCount = 0;
        }
    }

    /// <summary>
    /// Records a completed test's slot duration, before-hook duration, failure status,
    /// and optional owning [ParallelLimiter] type.
    /// </summary>
    public void RecordCompletion(
        string testKey,
        string className,
        long slotDurationTicks,
        long hookDurationTicks,
        bool failed,
        bool isContentionFailure,
        Type? limiterType = null,
        long sessionEpoch = -1,
        long limiterEpoch = -1,
        string? methodKey = null)
    {
        if (!_isObserved && !_recordPerTestDurations)
        {
            return;
        }

        if (slotDurationTicks < 0)
        {
            slotDurationTicks = 0;
        }

        if (hookDurationTicks < 0)
        {
            hookDurationTicks = 0;
        }
        else if (hookDurationTicks > slotDurationTicks)
        {
            hookDurationTicks = slotDurationTicks;
        }

        if (_recordPerTestDurations && _testDurations.Count < MaxTrackedTests)
        {
            _testDurations[testKey] = slotDurationTicks;
        }

        if (!_isObserved)
        {
            return;
        }

        double sessionRatio = 0;
        var latencyKey = !string.IsNullOrEmpty(methodKey) ? methodKey : className;
        var hasLatencySignal = slotDurationTicks >= MinLatencyBaselineTicks && latencyKey is { Length: > 0 };
        var hasHookLatencySignal = hookDurationTicks >= MinHookLatencyBaselineTicks && !string.IsNullOrEmpty(className);
        // Ignore stale completions from prior/reverted epochs so rows admitted during a
        // rolled-back raise probe cannot train the restored session baseline (#7915).
        var isCurrentSessionEpochUnchecked = sessionEpoch < 0 || sessionEpoch >= Volatile.Read(ref _currentSessionEpoch);
        if (isCurrentSessionEpochUnchecked)
        {
            if (hasLatencySignal)
            {
                sessionRatio = RecordMethodLatency(_methodLatency, latencyKey!, slotDurationTicks, _sessionLatencyBaselineFrozen, MaxTrackedMethods);
            }

            if (sessionRatio <= 0 && slotDurationTicks >= MinLatencyBaselineTicks)
            {
                sessionRatio = TryComputeProfileLatencyRatio(testKey, slotDurationTicks);
            }

            if (hasHookLatencySignal)
            {
                var hookRatio = RecordMethodLatency(_hookLatency, className, hookDurationTicks, _sessionLatencyBaselineFrozen, MaxTrackedClasses);
                if (sessionRatio <= 0 && hookRatio > 0)
                {
                    sessionRatio = hookRatio;
                }
            }
        }

        lock (_windowLock)
        {
            var isCurrentSessionEpoch = sessionEpoch < 0 || sessionEpoch >= _currentSessionEpoch;
            _windowCompletions++;
            if (isCurrentSessionEpoch)
            {
                _windowCurrentEpochCompletions++;
            }

            _windowSlotTicks += slotDurationTicks;
            _windowHookTicks += hookDurationTicks;

            if (failed)
            {
                _windowFailures++;
            }

            if (isContentionFailure)
            {
                _windowContentionFailures++;
            }

            if (sessionRatio > 0 && isCurrentSessionEpoch)
            {
                _windowLatencyRatioMilliSum += (long)(sessionRatio * 1000);
                _windowLatencyRatioCount++;
            }
        }

        if (limiterType is not null)
        {
            var limiterWindow = _limiterWindows.GetOrAdd(limiterType, static _ => new LimiterWindowState());
            // Keep each [ParallelLimiter]'s method baselines isolated so sibling limiters
            // sharing a test method cannot train or shift an active probe's baseline (#7915).
            double limiterRatio = 0;
            var isCurrentLimiterEpochUnchecked = limiterEpoch < 0 || limiterEpoch >= Volatile.Read(ref limiterWindow.CurrentEpoch);
            if (isCurrentLimiterEpochUnchecked)
            {
                if (hasLatencySignal)
                {
                    limiterRatio = RecordMethodLatency(limiterWindow.MethodLatency, latencyKey!, slotDurationTicks, limiterWindow.BaselineFrozen, MaxTrackedMethods);
                }

                if (limiterRatio <= 0 && slotDurationTicks >= MinLatencyBaselineTicks)
                {
                    limiterRatio = TryComputeProfileLatencyRatio(testKey, slotDurationTicks);
                }

                if (hasHookLatencySignal)
                {
                    var limiterHookRatio = RecordMethodLatency(limiterWindow.HookLatency, className, hookDurationTicks, limiterWindow.BaselineFrozen, MaxTrackedClasses);
                    if (limiterRatio <= 0 && limiterHookRatio > 0)
                    {
                        limiterRatio = limiterHookRatio;
                    }
                }
            }

            lock (limiterWindow.Sync)
            {
                var isCurrentLimiterEpoch = limiterEpoch < 0 || limiterEpoch >= limiterWindow.CurrentEpoch;
                if (isCurrentLimiterEpoch)
                {
                    limiterWindow.CurrentEpochCompletions++;
                }

                limiterWindow.SlotTicks += slotDurationTicks;
                limiterWindow.HookTicks += hookDurationTicks;

                if (limiterRatio > 0 && isCurrentLimiterEpoch)
                {
                    limiterWindow.LatencyRatioMilliSum += (long)(limiterRatio * 1000);
                    limiterWindow.LatencyRatioCount++;
                }
            }
        }

        Interlocked.Add(ref _totalSlotTicks, slotDurationTicks);
        Interlocked.Add(ref _totalHookTicks, hookDurationTicks);

        if (hookDurationTicks > MinLatencyBaselineTicks && !string.IsNullOrEmpty(className) && _hookWaitByClass.Count < MaxTrackedClasses)
        {
#if NET
            _hookWaitByClass.AddOrUpdate(className, static (_, ticks) => ticks, static (_, total, ticks) => total + ticks, hookDurationTicks);
#else
            _hookWaitByClass.AddOrUpdate(className, hookDurationTicks, (_, total) => total + hookDurationTicks);
#endif
        }
    }

    private double TryComputeProfileLatencyRatio(string testKey, long durationTicks)
    {
        var baselines = Volatile.Read(ref _profileBaselinesMs);
        if (baselines is null || string.IsNullOrEmpty(testKey) || !baselines.TryGetValue(testKey, out var baselineMs) || baselineMs < 50)
        {
            return 0;
        }

        var baselineTicks = (double) baselineMs * Stopwatch.Frequency / 1000.0;
        return baselineTicks >= MinLatencyBaselineTicks
            ? Math.Clamp(durationTicks / baselineTicks, 0.25, 4.0)
            : 0;
    }

    private static double RecordMethodLatency(
        ConcurrentDictionary<string, MethodLatencyState> table,
        string latencyKey,
        long durationTicks,
        bool freezeBaseline,
        int maxTrackedEntries)
    {
        if (!table.TryGetValue(latencyKey, out var state))
        {
            // Do not reserve a baseline entry for a cold method while baselines are frozen:
            // otherwise frozen probe completions could exhaust the table without seeding (#7915).
            if (freezeBaseline || table.Count >= maxTrackedEntries)
            {
                return 0;
            }

            state = table.GetOrAdd(latencyKey, static _ => new MethodLatencyState());
        }

        double ratio = 0;
        lock (state)
        {
            if (state.Samples < 2)
            {
                // Do not seed a brand-new method's baseline from probe-concurrency rows:
                // only methods with a pre-probe baseline should judge a raise probe (#7915).
                if (freezeBaseline)
                {
                    return 0;
                }

                if (state.Samples == 0)
                {
                    state.BaselineTicks = durationTicks;
                    state.Samples = 1;
                    return 0;
                }

                state.BaselineTicks = state.BaselineTicks * 0.5 + durationTicks * 0.5;
                state.Samples = 2;
                return 0;
            }

            // Compare against the method's established baseline (observed before queueing).
            if (state.BaselineTicks >= MinLatencyBaselineTicks)
            {
                ratio = Math.Clamp(durationTicks / state.BaselineTicks, 0.25, 4.0);
            }

            // Keep the pre-probe reference stable while a raise probe is settling/scoring so
            // rows running under higher concurrency cannot drift the baseline upward and hide
            // genuine queueing inflation (#7915).
            if (!freezeBaseline)
            {
                // Symmetric EWMA baseline: adapts smoothly to normal data-row variance without
                // sinking to the fastest outlier (as a lower envelope does), while damping
                // extreme outliers so genuine queueing spikes stay visible (#7915).
                var isOutlier = ratio is > 0 and (< 0.5 or > 2.0);
                var alpha = isOutlier ? 0.04 : 0.12;
                state.BaselineTicks = state.BaselineTicks * (1 - alpha) + durationTicks * alpha;
            }

            state.Samples++;
        }

        return ratio;
    }

    /// <summary>
    /// Drains the measurements accumulated since the previous sample.
    /// </summary>
    public TelemetryWindow DrainSample()
    {
        long completions;
        long currentEpochCompletions;
        long slotTicks;
        long hookTicks;
        long failures;
        long contentionFailures;
        long ratioSum;
        long ratioCount;

        lock (_windowLock)
        {
            completions = _windowCompletions;
            currentEpochCompletions = _windowCurrentEpochCompletions;
            slotTicks = _windowSlotTicks;
            hookTicks = _windowHookTicks;
            failures = _windowFailures;
            contentionFailures = _windowContentionFailures;
            ratioSum = _windowLatencyRatioMilliSum;
            ratioCount = _windowLatencyRatioCount;

            _windowCompletions = 0;
            _windowCurrentEpochCompletions = 0;
            _windowSlotTicks = 0;
            _windowHookTicks = 0;
            _windowFailures = 0;
            _windowContentionFailures = 0;
            _windowLatencyRatioMilliSum = 0;
            _windowLatencyRatioCount = 0;
        }

        var latencyRatio = ratioCount > 0 ? (double)ratioSum / (ratioCount * 1000.0) : 0;
        var hookWaitShare = slotTicks > 0 ? Math.Clamp((double)hookTicks / slotTicks, 0, 1) : 0;

        return new TelemetryWindow(
            completions,
            failures,
            contentionFailures,
            latencyRatio,
            hookWaitShare,
            slotTicks,
            hookTicks,
            currentEpochCompletions,
            (int) Math.Min(int.MaxValue, ratioCount));
    }

    /// <summary>
    /// Drains the latency ratio, hook-wait timing, and current-epoch completions accumulated
    /// specifically by tests inside <paramref name="limiterType"/> since the previous sample.
    /// </summary>
    public (double LatencyRatio, double HookWaitShare, long SlotTicks, long HookTicks, long CurrentEpochCompletions, int LatencyRatioSamples) DrainLimiterSample(Type limiterType)
    {
        if (!_limiterWindows.TryGetValue(limiterType, out var state))
        {
            return (0, 0, 0, 0, 0, 0);
        }

        long slotTicks;
        long hookTicks;
        long currentEpochCompletions;
        long ratioSum;
        long ratioCount;

        lock (state.Sync)
        {
            slotTicks = state.SlotTicks;
            hookTicks = state.HookTicks;
            currentEpochCompletions = state.CurrentEpochCompletions;
            ratioSum = state.LatencyRatioMilliSum;
            ratioCount = state.LatencyRatioCount;

            state.SlotTicks = 0;
            state.HookTicks = 0;
            state.CurrentEpochCompletions = 0;
            state.LatencyRatioMilliSum = 0;
            state.LatencyRatioCount = 0;
        }

        var latencyRatio = ratioCount > 0 ? (double)ratioSum / (ratioCount * 1000.0) : 0;
        var hookWaitShare = slotTicks > 0 ? Math.Clamp((double)hookTicks / slotTicks, 0, 1) : 0;
        return (latencyRatio, hookWaitShare, slotTicks, hookTicks, currentEpochCompletions, (int) Math.Min(int.MaxValue, ratioCount));
    }

    /// <summary>
    /// Overall share of test slot time spent inside [Before(Test)] hooks, and the class with the largest wait.
    /// </summary>
    public (double HookWaitShare, TimeSpan TotalHookWait, string? TopHookClass) GetHookWaitSummary()
    {
        var totalSlot = Volatile.Read(ref _totalSlotTicks);
        var totalHook = Volatile.Read(ref _totalHookTicks);
        if (totalSlot <= 0 || totalHook <= 0)
        {
            return (0, TimeSpan.Zero, null);
        }

        string? topClass = null;
        long topTicks = 0;
        foreach (var entry in _hookWaitByClass)
        {
            if (entry.Value > topTicks)
            {
                topTicks = entry.Value;
                topClass = entry.Key;
            }
        }

        var share = Math.Clamp((double)totalHook / totalSlot, 0, 1);
        var waitTime = TimeSpan.FromSeconds((double)totalHook / Stopwatch.Frequency);
        return (share, waitTime, topClass);
    }

    public IReadOnlyDictionary<string, long> ObservedTestDurations => _testDurations;

    /// <summary>
    /// Classifies whether a test failure looks like concurrency/resource contention (timeouts,
    /// transient socket/IO/pool exhaustion) rather than a deterministic assertion failure.
    /// </summary>
    internal static bool IsContentionFailure(TestResult? result, bool runCancelled)
    {
        if (result is null || runCancelled)
        {
            return false;
        }

        if (result.State == TestState.Timeout)
        {
            return true;
        }

        if (result.State != TestState.Failed || result.Exception is null)
        {
            return false;
        }

        return IsContentionException(result.Exception);
    }

    internal static bool IsContentionException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is TimeoutException or SocketException)
            {
                return true;
            }

            // Inspect AggregateException children directly rather than matching its combined
            // Message, so grouped assertions (e.g. AssertionScope) mentioning "timeout" do
            // not bypass the assertion filter.
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    if (IsContentionException(inner))
                    {
                        return true;
                    }
                }

                return false;
            }

#if NET
            // SQLSTATE class 53 = Insufficient Resources (e.g., Postgres 53300 too_many_connections,
            // 53200 out_of_memory, 53400 configuration_limit_exceeded) and HYT00/HYT01 = timeout expired.
            if (current is DbException dbException
                && dbException.SqlState is { Length: >= 2 } sqlState
                && (sqlState.StartsWith("53", StringComparison.Ordinal)
                    || sqlState.Equals("HYT00", StringComparison.OrdinalIgnoreCase)
                    || sqlState.Equals("HYT01", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
#endif

            // Never misclassify a normal test assertion whose expected/actual text happens
            // to contain words like "timeout" or "connection pool" as resource contention.
            var typeName = current.GetType().Name;
            var isAssertion = typeName.EndsWith("AssertionException", StringComparison.Ordinal)
                || typeName.StartsWith("Assert", StringComparison.Ordinal);

            if (!isAssertion)
            {
                string? message;
                try
                {
                    message = current.Message;
                }
                catch
                {
                    message = null;
                }

                if (!string.IsNullOrEmpty(message)
                    && (message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("connection pool", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("too many connections", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("too many clients", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("53300", StringComparison.Ordinal)
                        || message.Contains("remaining connection slots", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("max pool size", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("pool exhausted", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("too many open files", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("database is locked", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("sqlite_busy", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("resource temporarily unavailable", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("cannot allocate memory", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("no buffer space available", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

internal readonly record struct TelemetryWindow(
    long Completions,
    long Failures,
    long ContentionFailures,
    double LatencyRatio,
    double HookWaitShare,
    long SlotTicks = 0,
    long HookTicks = 0,
    long CurrentEpochCompletions = 0,
    int LatencyRatioSamples = 0);
