using System.Collections.Concurrent;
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
    private const int MaxTrackedTests = 16384;

    // Ignore ultra-short tests (< 1ms) for latency-ratio calculations so timer jitter does
    // not look like 3x queueing inflation.
    private static readonly long MinLatencyBaselineTicks = Stopwatch.Frequency / 1000;

    private volatile bool _isObserved;
    private volatile bool _recordPerTestDurations;

    // Window accumulators (drained by the controller on each sample via Interlocked.Exchange).
    private long _windowSlotTicks;
    private long _windowHookTicks;
    private long _windowCompletions;
    private long _windowFailures;
    private long _windowContentionFailures;

    // Scaled by 1000 so Interlocked.Add can accumulate fractional ratios lock-free.
    private long _windowLatencyRatioMilliSum;
    private long _windowLatencyRatioCount;

    // Session-wide hook wait attribution for end-of-run diagnostics.
    private long _totalSlotTicks;
    private long _totalHookTicks;
    private readonly ConcurrentDictionary<string, long> _hookWaitByClass = new(StringComparer.Ordinal);

    // Per-class baseline & recent EWMA duration for normalized latency gradient.
    private readonly ConcurrentDictionary<string, ClassLatencyState> _classLatency = new(StringComparer.Ordinal);

    // Per-test observed durations (ticks) when execution profiling is enabled.
    private readonly ConcurrentDictionary<string, long> _testDurations = new(StringComparer.Ordinal);

    private sealed class ClassLatencyState
    {
        // Guarded by lock on this small per-class object (contended only when tests of the
        // same class finish at the exact same microsecond).
        public double BaselineTicks;
        public int Samples;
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
    /// Records a completed test's slot duration, before-hook duration, and failure status.
    /// </summary>
    public void RecordCompletion(
        string testKey,
        string className,
        long slotDurationTicks,
        long hookDurationTicks,
        bool failed,
        bool isContentionFailure)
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

        Interlocked.Increment(ref _windowCompletions);
        Interlocked.Add(ref _windowSlotTicks, slotDurationTicks);
        Interlocked.Add(ref _windowHookTicks, hookDurationTicks);
        Interlocked.Add(ref _totalSlotTicks, slotDurationTicks);
        Interlocked.Add(ref _totalHookTicks, hookDurationTicks);

        if (failed)
        {
            Interlocked.Increment(ref _windowFailures);
        }

        if (isContentionFailure)
        {
            Interlocked.Increment(ref _windowContentionFailures);
        }

        if (hookDurationTicks > MinLatencyBaselineTicks && !string.IsNullOrEmpty(className) && _hookWaitByClass.Count < MaxTrackedClasses)
        {
#if NET
            _hookWaitByClass.AddOrUpdate(className, static (_, ticks) => ticks, static (_, total, ticks) => total + ticks, hookDurationTicks);
#else
            _hookWaitByClass.AddOrUpdate(className, hookDurationTicks, (_, total) => total + hookDurationTicks);
#endif
        }

        if (slotDurationTicks >= MinLatencyBaselineTicks && !string.IsNullOrEmpty(className))
        {
            RecordClassLatency(className, slotDurationTicks);
        }
    }

    private void RecordClassLatency(string className, long durationTicks)
    {
        if (!_classLatency.TryGetValue(className, out var state))
        {
            if (_classLatency.Count >= MaxTrackedClasses)
            {
                return;
            }

            state = _classLatency.GetOrAdd(className, static _ => new ClassLatencyState());
        }

        double ratio = 0;
        lock (state)
        {
            if (state.Samples == 0)
            {
                state.BaselineTicks = durationTicks;
                state.Samples = 1;
                return;
            }

            // Compare against the class's established baseline (observed before queueing).
            if (state.Samples >= 2 && state.BaselineTicks >= MinLatencyBaselineTicks)
            {
                ratio = Math.Clamp(durationTicks / state.BaselineTicks, 0.25, 4.0);
            }

            // Track a slow-drifting lower envelope (inspired by TCP Vegas / Gradient2):
            // drops quickly when faster runs occur, drifts upward very slowly so genuine
            // workload shifts don't stay stale forever while queueing spikes remain visible.
            if (durationTicks < state.BaselineTicks)
            {
                state.BaselineTicks = state.BaselineTicks * 0.7 + durationTicks * 0.3;
            }
            else
            {
                state.BaselineTicks = state.BaselineTicks * 0.98 + durationTicks * 0.02;
            }

            state.Samples++;
        }

        if (ratio > 0)
        {
            Interlocked.Add(ref _windowLatencyRatioMilliSum, (long)(ratio * 1000));
            Interlocked.Increment(ref _windowLatencyRatioCount);
        }
    }

    /// <summary>
    /// Drains the measurements accumulated since the previous sample.
    /// </summary>
    public TelemetryWindow DrainSample()
    {
        var completions = Interlocked.Exchange(ref _windowCompletions, 0);
        var slotTicks = Interlocked.Exchange(ref _windowSlotTicks, 0);
        var hookTicks = Interlocked.Exchange(ref _windowHookTicks, 0);
        var failures = Interlocked.Exchange(ref _windowFailures, 0);
        var contentionFailures = Interlocked.Exchange(ref _windowContentionFailures, 0);
        var ratioSum = Interlocked.Exchange(ref _windowLatencyRatioMilliSum, 0);
        var ratioCount = Interlocked.Exchange(ref _windowLatencyRatioCount, 0);

        var latencyRatio = ratioCount > 0 ? (double)ratioSum / (ratioCount * 1000.0) : 0;
        var hookWaitShare = slotTicks > 0 ? Math.Clamp((double)hookTicks / slotTicks, 0, 1) : 0;

        return new TelemetryWindow(
            completions,
            failures,
            contentionFailures,
            latencyRatio,
            hookWaitShare);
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

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    if (IsContentionException(inner))
                    {
                        return true;
                    }
                }
            }

            var message = current.Message;
            if (!string.IsNullOrEmpty(message)
                && (message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("connection pool", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("too many connections", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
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
    double HookWaitShare);
