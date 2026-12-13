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
    private long _windowRejectOnlyLatencyRatioMilliSum;
    private long _windowRejectOnlyLatencyRatioCount;
    private long _currentSessionEpoch;

    // Run-level scale between saved profile durations and this run's durations, learned only
    // from rows outside any raise probe, so saved timings from another machine or an older
    // version of the tests are compared like for like before they judge a probe.
    private readonly ProfileCalibration _profileCalibration = new();
    private const int MinProfileCalibrationSamples = 8;

    private sealed class ProfileCalibration
    {
        public readonly Lock Sync = new();
        public double Scale;
        public int Samples;
    }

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
        // Each limiter keeps its own saved-profile scale so a probing limiter's rows train
        // neither its own reference nor anyone else's, and siblings keep training theirs (#8003).
        public readonly ProfileCalibration ProfileCalibration = new();
        public long SlotTicks;
        public long HookTicks;
        public long CurrentEpochCompletions;
        public long LatencyRatioMilliSum;
        public long LatencyRatioCount;
        public long RejectOnlyLatencyRatioMilliSum;
        public long RejectOnlyLatencyRatioCount;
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
            _windowRejectOnlyLatencyRatioMilliSum = 0;
            _windowRejectOnlyLatencyRatioCount = 0;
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
            limiterWindow.RejectOnlyLatencyRatioMilliSum = 0;
            limiterWindow.RejectOnlyLatencyRatioCount = 0;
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

        var latencyKey = !string.IsNullOrEmpty(methodKey) ? methodKey : className;
        var hasLatencySignal = slotDurationTicks >= MinLatencyBaselineTicks && latencyKey is { Length: > 0 };
        var hasHookLatencySignal = hookDurationTicks >= MinHookLatencyBaselineTicks && !string.IsNullOrEmpty(className);
        var limiterWindow = limiterType is not null
            ? _limiterWindows.GetOrAdd(limiterType, static _ => new LimiterWindowState())
            : null;

        // Hook baselines and saved-profile calibrations are shared by every test in their scope,
        // so a row trains one only when it is clean in both scopes: outside any session raise
        // probe under the current session epoch (read under _windowLock below) and outside any
        // probe of its [ParallelLimiter] under that limiter's current epoch (#8003).
        var outsideSessionProbe = false;
        var outsideLimiterProbe = limiterWindow is null
            || (!limiterWindow.BaselineFrozen
                && (limiterEpoch < 0 || limiterEpoch >= Volatile.Read(ref limiterWindow.CurrentEpoch)));

        lock (_windowLock)
        {
            // Check the epoch and train baselines under the lock that advances the epoch, so a
            // stale completion from a reverted raise cannot pass the check and then train the
            // restored session baseline after the epoch moves on (#7915, #8003).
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

            if (isCurrentSessionEpoch)
            {
                var frozen = _sessionLatencyBaselineFrozen;
                outsideSessionProbe = !frozen;
                var sessionRatio = hasLatencySignal
                    ? RecordMethodLatency(_methodLatency, latencyKey!, slotDurationTicks, frozen, MaxTrackedMethods)
                    : 0;
                var hookRatio = hasHookLatencySignal
                    ? RecordMethodLatency(_hookLatency, className, hookDurationTicks, frozen || !outsideLimiterProbe, MaxTrackedClasses)
                    : 0;

                if (sessionRatio > 0)
                {
                    _windowLatencyRatioMilliSum += (long)(sessionRatio * 1000);
                    _windowLatencyRatioCount++;
                }

                // Saved-profile and hook-only ratios measure part of the evidence: they may
                // reject a raise that inflated latency, but never confirm one on their own. Hook
                // inflation counts even when whole-test latency is also measured (#8003).
                var profileRatio = sessionRatio <= 0 && slotDurationTicks >= MinLatencyBaselineTicks
                    ? TryComputeProfileLatencyRatio(_profileCalibration, testKey, slotDurationTicks,
                        trainCalibration: !frozen && outsideLimiterProbe)
                    : 0;
                var rejectOnlyRatio = Math.Max(profileRatio, hookRatio);

                if (rejectOnlyRatio > 0)
                {
                    _windowRejectOnlyLatencyRatioMilliSum += (long)(rejectOnlyRatio * 1000);
                    _windowRejectOnlyLatencyRatioCount++;
                }
            }
        }

        if (limiterWindow is not null)
        {
            // Keep each [ParallelLimiter]'s method baselines isolated so sibling limiters
            // sharing a test method cannot train or shift an active probe's baseline (#7915).
            lock (limiterWindow.Sync)
            {
                var isCurrentLimiterEpoch = limiterEpoch < 0 || limiterEpoch >= limiterWindow.CurrentEpoch;
                limiterWindow.SlotTicks += slotDurationTicks;
                limiterWindow.HookTicks += hookDurationTicks;

                if (isCurrentLimiterEpoch)
                {
                    limiterWindow.CurrentEpochCompletions++;

                    var frozen = limiterWindow.BaselineFrozen;
                    var limiterRatio = hasLatencySignal
                        ? RecordMethodLatency(limiterWindow.MethodLatency, latencyKey!, slotDurationTicks, frozen, MaxTrackedMethods)
                        : 0;
                    var hookRatio = hasHookLatencySignal
                        ? RecordMethodLatency(limiterWindow.HookLatency, className, hookDurationTicks, frozen || !outsideSessionProbe, MaxTrackedClasses)
                        : 0;

                    if (limiterRatio > 0)
                    {
                        limiterWindow.LatencyRatioMilliSum += (long)(limiterRatio * 1000);
                        limiterWindow.LatencyRatioCount++;
                    }

                    var profileRatio = limiterRatio <= 0 && slotDurationTicks >= MinLatencyBaselineTicks
                        ? TryComputeProfileLatencyRatio(limiterWindow.ProfileCalibration, testKey, slotDurationTicks,
                            trainCalibration: !frozen && outsideSessionProbe)
                        : 0;
                    var rejectOnlyRatio = Math.Max(profileRatio, hookRatio);

                    if (rejectOnlyRatio > 0)
                    {
                        limiterWindow.RejectOnlyLatencyRatioMilliSum += (long)(rejectOnlyRatio * 1000);
                        limiterWindow.RejectOnlyLatencyRatioCount++;
                    }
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

    private double TryComputeProfileLatencyRatio(ProfileCalibration calibration, string testKey, long durationTicks, bool trainCalibration)
    {
        var baselines = Volatile.Read(ref _profileBaselinesMs);
        if (baselines is null || string.IsNullOrEmpty(testKey) || !baselines.TryGetValue(testKey, out var baselineMs) || baselineMs < 50)
        {
            return 0;
        }

        var baselineTicks = (double) baselineMs * Stopwatch.Frequency / 1000.0;
        if (baselineTicks < MinLatencyBaselineTicks)
        {
            return 0;
        }

        // Calibrate on the unclamped ratio and clamp only the result, so a machine much slower
        // or faster than the saved run still shows a probe's further slowdown (#8003).
        var rawRatio = durationTicks / baselineTicks;
        double scale;
        lock (calibration.Sync)
        {
            // Saved durations come from an earlier run, possibly on another machine or before
            // the tests changed. Scale them by this run's own unprobed durations first, and
            // report nothing until enough of those have been seen (#8003).
            if (trainCalibration)
            {
                calibration.Scale = calibration.Samples == 0 ? rawRatio : calibration.Scale * 0.88 + rawRatio * 0.12;
                calibration.Samples++;
            }

            if (calibration.Samples < MinProfileCalibrationSamples || calibration.Scale <= 0)
            {
                return 0;
            }

            scale = calibration.Scale;
        }

        return Math.Clamp(rawRatio / scale, 0.25, 4.0);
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
        long rejectOnlySum;
        long rejectOnlyCount;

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
            rejectOnlySum = _windowRejectOnlyLatencyRatioMilliSum;
            rejectOnlyCount = _windowRejectOnlyLatencyRatioCount;

            _windowCompletions = 0;
            _windowCurrentEpochCompletions = 0;
            _windowSlotTicks = 0;
            _windowHookTicks = 0;
            _windowFailures = 0;
            _windowContentionFailures = 0;
            _windowLatencyRatioMilliSum = 0;
            _windowLatencyRatioCount = 0;
            _windowRejectOnlyLatencyRatioMilliSum = 0;
            _windowRejectOnlyLatencyRatioCount = 0;
        }

        var latencyRatio = ratioCount > 0 ? (double)ratioSum / (ratioCount * 1000.0) : 0;
        var rejectOnlyRatio = rejectOnlyCount > 0 ? (double)rejectOnlySum / (rejectOnlyCount * 1000.0) : 0;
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
            (int) Math.Min(int.MaxValue, ratioCount),
            rejectOnlyRatio,
            (int) Math.Min(int.MaxValue, rejectOnlyCount));
    }

    /// <summary>
    /// Drains the latency ratio, hook-wait timing, and current-epoch completions accumulated
    /// specifically by tests inside <paramref name="limiterType"/> since the previous sample.
    /// </summary>
    public TelemetryWindow DrainLimiterSample(Type limiterType)
    {
        if (!_limiterWindows.TryGetValue(limiterType, out var state))
        {
            return default;
        }

        long slotTicks;
        long hookTicks;
        long currentEpochCompletions;
        long ratioSum;
        long ratioCount;
        long rejectOnlySum;
        long rejectOnlyCount;

        lock (state.Sync)
        {
            slotTicks = state.SlotTicks;
            hookTicks = state.HookTicks;
            currentEpochCompletions = state.CurrentEpochCompletions;
            ratioSum = state.LatencyRatioMilliSum;
            ratioCount = state.LatencyRatioCount;
            rejectOnlySum = state.RejectOnlyLatencyRatioMilliSum;
            rejectOnlyCount = state.RejectOnlyLatencyRatioCount;

            state.SlotTicks = 0;
            state.HookTicks = 0;
            state.CurrentEpochCompletions = 0;
            state.LatencyRatioMilliSum = 0;
            state.LatencyRatioCount = 0;
            state.RejectOnlyLatencyRatioMilliSum = 0;
            state.RejectOnlyLatencyRatioCount = 0;
        }

        var latencyRatio = ratioCount > 0 ? (double)ratioSum / (ratioCount * 1000.0) : 0;
        var rejectOnlyRatio = rejectOnlyCount > 0 ? (double)rejectOnlySum / (rejectOnlyCount * 1000.0) : 0;
        var hookWaitShare = slotTicks > 0 ? Math.Clamp((double)hookTicks / slotTicks, 0, 1) : 0;
        return new TelemetryWindow(
            Completions: 0,
            Failures: 0,
            ContentionFailures: 0,
            latencyRatio,
            hookWaitShare,
            slotTicks,
            hookTicks,
            currentEpochCompletions,
            (int) Math.Min(int.MaxValue, ratioCount),
            rejectOnlyRatio,
            (int) Math.Min(int.MaxValue, rejectOnlyCount));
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
    int LatencyRatioSamples = 0,
    double RejectOnlyLatencyRatio = 0,
    int RejectOnlyLatencyRatioSamples = 0);
