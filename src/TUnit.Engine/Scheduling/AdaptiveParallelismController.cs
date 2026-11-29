using TUnit.Core;
using TUnit.Core.Logging;
#if NET
using System.Diagnostics;
using System.Runtime.Versioning;
#endif

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Resizes the parallel test limit while tests run. It samples machine load and test progress
/// on its own thread and applies what <see cref="AdaptiveParallelismPolicy"/> decides to the
/// <see cref="MaxParallelismLimiter"/>.
/// </summary>
internal sealed class AdaptiveParallelismController : IDisposable
{
#if NET
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    // The CPU time of child processes is read only from here up, and only while this process
    // alone uses too little to count as the cause: the one case where it changes the decision.
    // Reading it walks the process tree, which is too much work for every sample of every
    // run. Below the level that counts as saturated, so a reading exists when that is reached.
    private const double ChildProcessSamplingCpuUtilization = 0.9;

    // And then once a second, not at every sample: a walk reads one file or makes one call
    // for each process on the machine, and a shared CI runner stays saturated for the whole run.
    private const int SamplesPerChildProcessSample = 4;

    // Never disposed: the sampling thread may still be waiting on it after Dispose returns.
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly MaxParallelismLimiter _limiter;
    private readonly ILogger _logger;
    private Thread? _thread;

    // The limits of adaptive [ParallelLimiter]s, when the session has a place to find them.
    private readonly AdaptiveLimiterTrials? _limiterTrials;
    private readonly ParallelLimitLockProvider? _lockProvider;

    // 1 once the thread that only adjusts limiters has been started.
    private int _limiterThreadStarted;

    // Timestamp of the queued probe work item, or 0 once a pool thread has run it.
    private long _probeQueuedAt;
    private long _lastProbeDelayTicks;

    // Guards the fields below, so no limit change lands after Dispose has reported the summary.
    private readonly Lock _stateLock = new();
    private int _lowestLimit;
    private int _highestLimit;
    private int _changes;
    private int _changesPutBack;
    private bool _stopped;
    private bool _failed;

    // How long the run spent at each limit, for the summary.
    private readonly SortedDictionary<int, TimeSpan> _timeAtLimit = [];
    private long _limitSince = Stopwatch.GetTimestamp();

    // What the samples added up to, for the summary.
    private readonly AdaptiveRunTotals _totals = new();

    private AdaptiveParallelismController(MaxParallelismLimiter limiter, ILogger logger, ParallelLimitLockProvider? lockProvider)
    {
        _limiter = limiter;
        _logger = logger;
        _lockProvider = lockProvider;
        _limiterTrials = lockProvider is null ? null : new AdaptiveLimiterTrials(lockProvider, logger);
        _lowestLimit = _highestLimit = limiter.CurrentLimit;
    }
#endif

    /// <summary>
    /// Whether this runtime and operating system can be measured. Where they cannot, the
    /// limit must be resolved as fixed, because nothing would ever move an adaptive one.
    /// </summary>
#if NET
    [SupportedOSPlatformGuard("windows")]
    [SupportedOSPlatformGuard("linux")]
    [SupportedOSPlatformGuard("macos")]
#endif
    public static bool IsSupported
    {
        get
        {
#if NET
            // The systems MachineResourceSampler has a reader for.
            return OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// Starts adjusting the session-wide limit when it is adaptive, and the limit of each
    /// adaptive [ParallelLimiter] that <paramref name="lockProvider"/> hands out. Returns
    /// <c>null</c> when there is nothing it could ever adjust.
    /// </summary>
    public static AdaptiveParallelismController? Start(MaxParallelismLimiter limiter, ILogger logger, ParallelLimitLockProvider? lockProvider = null)
    {
#if NET
        // TestScheduler.GetParallelismLimits resolves a fixed limit on other systems, and
        // an adaptive [ParallelLimiter] stays at the limit it starts with there.
        if (!IsSupported)
        {
            return null;
        }

        var adjustsSessionLimit = limiter.Limits.IsAdaptive;

        if (!adjustsSessionLimit && lockProvider is null)
        {
            return null;
        }

        var controller = new AdaptiveParallelismController(limiter, logger, lockProvider);

        if (adjustsSessionLimit)
        {
            controller.StartThread(controller.Run);
        }
        else
        {
            // Most suites have no adaptive limiter, so the thread starts with the first one.
            lockProvider!.AdaptiveLockCreated = controller.StartLimiterThread;

            if (lockProvider.AdaptiveLocks.Length > 0)
            {
                controller.StartLimiterThread();
            }
        }

        return controller;
#else
        return null;
#endif
    }

#if NET
    // A dedicated thread: sampling must continue while every pool thread is busy or blocked,
    // which is exactly when the limit needs lowering.
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private void StartThread(ThreadStart run)
    {
        var thread = new Thread(run)
        {
            IsBackground = true,
            Name = "TUnit adaptive parallelism controller",
        };
        _thread = thread;
        thread.Start();
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private void StartLimiterThread()
    {
        if (Interlocked.Exchange(ref _limiterThreadStarted, 1) == 0)
        {
            StartThread(RunLimitersOnly);
        }
    }

    /// <summary>
    /// The loop for a session whose own limit is fixed: only the limiters are adjusted, which
    /// takes no reading of the machine.
    /// </summary>
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private void RunLimitersOnly()
    {
        try
        {
            var previousTimestamp = Stopwatch.GetTimestamp();
            var previousSlotChanges = _limiter.SlotChanges;

            while (!_stopSignal.Wait(SampleInterval))
            {
                var timestamp = Stopwatch.GetTimestamp();

                // The number of slots is fixed here, except for this process's part of a
                // budget it shares with other test processes, which changes as they start
                // and finish. A count of the changes, not the number itself: a part that
                // went down and came back between two samples still spoils the measurement.
                var slotChanges = _limiter.SlotChanges;

                _limiterTrials!.Update(Stopwatch.GetElapsedTime(previousTimestamp, timestamp), sessionLimitBusy: false, sessionLimitChanged: slotChanges != previousSlotChanges);
                previousTimestamp = timestamp;
                previousSlotChanges = slotChanges;
            }
        }
        catch (Exception ex)
        {
            // An exception escaping a dedicated thread terminates the process.
            _logger.LogDebug($"Adaptive [ParallelLimiter] limits stopped after an error and were reset: {ex}");
            _limiterTrials!.Stop(resetLimits: true);
        }
    }
#endif

#if NET
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private void Run()
    {
        var limits = _limiter.Limits;
        _logger.LogDebug($"Adaptive parallelism enabled: limit starts at {limits.Initial} and moves between {limits.Minimum} and {limits.Maximum}");

        try
        {
            Sample(limits);
        }
        catch (Exception ex)
        {
            // An exception escaping a dedicated thread terminates the process. Fall back to the
            // limit a run without adaptive parallelism uses.
            _logger.LogDebug($"Adaptive parallelism stopped after an error; limit reset to {limits.Initial}: {ex}");
            TrySetLimit(limits.Initial, putBack: false, out _, out _);
            _limiterTrials?.Stop(resetLimits: true);

            lock (_stateLock)
            {
                _failed = true;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private void Sample(ParallelismLimits limits)
    {
#if NET9_0_OR_GREATER
        Func<TimeSpan> getProcessCpuTime = static () => Environment.CpuUsage.TotalTime;
#else
        // One Process instance for the controller's lifetime instead of one allocation per sample.
        using var process = Process.GetCurrentProcess();
        Func<TimeSpan> getProcessCpuTime = () =>
        {
            process.Refresh();
            return process.TotalProcessorTime;
        };
#endif
        var machine = MachineResourceSampler.Create();
        machine?.Sample();
        var childProcesses = new ChildProcessLoadTracker(ProcessTreeCpuSampler.Create(), SamplesPerChildProcessSample);
        var saidChildProcessesUnavailable = false;

        var processorCount = Environment.ProcessorCount;
        var policy = new AdaptiveParallelismPolicy(limits, processorCount);
        var previousCpuTime = getProcessCpuTime();
        var previousTimestamp = Stopwatch.GetTimestamp();
        var previousReleasedSlots = _limiter.ReleasedSlots;
        var previousSlotChanges = _limiter.SlotChanges;
        var machineCpuUtilization = 0d;

        // False until the operating system gives a first reading, and for good without a reader.
        var hasMachineCpuReading = false;
        var memoryStalledSamples = 0;
        var raiseBlocker = AdaptiveRaiseBlocker.None;
        var saidHeldForOutsideLoad = false;

        // What the machine's reading covers and what this process may use, as of the latest
        // reading. Kept with it, so a sample without a reading compares like with like.
        var machineCpuCount = processorCount;
        double? cpuQuota = null;

        while (!_stopSignal.Wait(SampleInterval))
        {
            var cpuTime = getProcessCpuTime();
            var timestamp = Stopwatch.GetTimestamp();
            var releasedSlots = _limiter.ReleasedSlots;
            var elapsed = Stopwatch.GetElapsedTime(previousTimestamp, timestamp);

            // How many processors' worth of CPU time this process used.
            var processCores = elapsed <= TimeSpan.Zero ? 0 : (cpuTime - previousCpuTime) / elapsed;

            var machineLoad = machine?.Sample() ?? default;

            // The operating system does not advance its counters on every sample (macOS can
            // go a second without), so keep the last reading until the next one arrives.
            machineCpuUtilization = machineLoad.CpuUtilization ?? machineCpuUtilization;
            hasMachineCpuReading |= machineLoad.CpuUtilization is not null;

            // Every reader reports the count with each successful reading.
            if (machineLoad.CpuCount > 0)
            {
                machineCpuCount = machineLoad.CpuCount;
                cpuQuota = machineLoad.CpuQuota;
            }

            // What this process may use differs from what the machine's reading covers under a
            // container CPU quota, and when the process is bound to some of the processors:
            // Environment.ProcessorCount follows both, rounding a quota up.
            var ownCapacity = cpuQuota is { } quota ? Math.Min(quota, processorCount) : processorCount;

            // Under a container CPU quota the process can be at its limit while the host is
            // mostly idle, so take the higher of the two.
            var cpuUtilization = Math.Min(1, Math.Max(processCores / ownCapacity, machineCpuUtilization));

            // Tests that drive browsers or other programs use most of their CPU time there.
            // It is this process's load all the same: fewer tests would start fewer of them.
            var childProcessesWanted = GetProcessShare(processCores, ownCapacity, machineCpuCount, machineCpuUtilization, machineLoad.CpuThrottled) < AdaptiveParallelismPolicy.OwnSaturationShare
                && (machineLoad.CpuStalled || cpuUtilization >= ChildProcessSamplingCpuUtilization);

            var childProcessCores = childProcesses.Update(
                timestamp,
                childProcessesWanted);

            if (childProcesses.Unavailable && !saidChildProcessesUnavailable)
            {
                saidChildProcessesUnavailable = true;
                _logger.LogDebug("Adaptive parallelism: the CPU time of child processes cannot be read on this machine, so only the test process's own CPU time counts as its load");
            }

            var processShare = GetProcessShare(processCores + childProcessCores, ownCapacity, machineCpuCount, machineCpuUtilization, machineLoad.CpuThrottled);

            // For the log and the summary, both as shares of the machine.
            var processCpu = Math.Min(1, processCores / machineCpuCount);
            var childProcessCpu = Math.Min(1 - processCpu, childProcessCores / machineCpuCount);

            var memoryLoad = machineLoad.MemoryUsed is { } memoryUsed
                ? memoryUsed / HighMemoryUse
                : ReadRuntimeMemoryLoad();

            // One stalled sample can be a single burst of reclaim. Two in a row is the machine
            // short of memory, whatever the share in use says.
            memoryStalledSamples = machineLoad.MemoryStalled ? memoryStalledSamples + 1 : 0;
            if (memoryStalledSamples >= 2)
            {
                memoryLoad = Math.Max(memoryLoad, 1);
            }

            // The last sample ended with this count, after the policy's own change. A
            // different count now means this process's part of a shared budget changed the
            // number of slots since, so this sample was measured under more than one limit.
            // It is discarded, along with the trial and the measurements it would add to.
            var queueDelay = SampleQueueDelay(timestamp);

            var decision = _limiter.SlotChanges != previousSlotChanges
                ? policy.Abandon(elapsed)
                : policy.OnSample(new AdaptiveSample(
                    elapsed,
                    cpuUtilization,
                    processShare,
                    memoryLoad,
                    queueDelay,
                    releasedSlots - previousReleasedSlots,
                    LimitReached: _limiter.AvailableSlots == 0,
                    machineLoad.CpuStalled,
                    TrialsBlocked: _limiterTrials?.IsBusy ?? false));

            if (decision.Change != AdaptiveLimitChange.None
                && TrySetLimit(decision.Limit, IsPutBack(decision.Change), out var previousLimit, out var limit)
                && _logger.IsEnabled(LogLevel.Debug))
            {
                // Both CPU figures: a busy machine with an idle test process means the load
                // comes from elsewhere, such as other test processes.
                _logger.LogDebug($"Adaptive parallelism: limit {previousLimit} -> {limit} ({Describe(decision.Change)}); CPU {cpuUtilization * 100:0}% in the latest sample ({processCpu * 100:0}% from this process, {childProcessCpu * 100:0}% from its child processes), memory load {memoryLoad * 100:0}%");
            }

            lock (_stateLock)
            {
                _totals.Add(
                    elapsed,
                    hasMachineCpuReading ? machineCpuUtilization : cpuUtilization,
                    processCpu,
                    policy.RaiseBlocker,
                    policy.HeldForOutsideLoad,
                    childProcesses.HasReading ? childProcessCpu : null);
            }

            // The number of slots, which is what the limiters' tests compete for. It changes
            // with this policy's decisions, and with this process's part of a budget it
            // shares with other test processes.
            // A count of the changes, not the number itself: a part that went down and came
            // back between two samples still spoils the measurement.
            var slotChanges = _limiter.SlotChanges;
            _limiterTrials?.Update(elapsed, policy.IsBusy, sessionLimitChanged: slotChanges != previousSlotChanges);
            previousSlotChanges = slotChanges;

            // Said once: the state can come and go with every sample, and the summary has the total.
            if (policy.HeldForOutsideLoad && !saidHeldForOutsideLoad)
            {
                saidHeldForOutsideLoad = true;

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug($"Adaptive parallelism: not lowering the limit of {decision.Limit} for CPU saturation: the CPUs are saturated, but this process and its child processes use only {processShare * 100:0}% of them, so running fewer tests would not relieve them. Containers, and processes whose parent has exited, are not counted as child processes");
                }
            }

            // Said once each time the reason changes, so a limit that never moves still
            // shows why in the log.
            if (policy.RaiseBlocker != raiseBlocker)
            {
                raiseBlocker = policy.RaiseBlocker;

                if (raiseBlocker != AdaptiveRaiseBlocker.None && _logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug($"Adaptive parallelism: not raising the limit of {decision.Limit}: {Describe(raiseBlocker)}");
                }
            }

            previousCpuTime = cpuTime;
            previousTimestamp = timestamp;
            previousReleasedSlots = releasedSlots;
        }
    }

    /// <summary>
    /// The share of CPU capacity that this process and its child processes use, 0 to 1, for
    /// deciding whether saturated CPUs are their doing.
    /// </summary>
    /// <param name="cores">How many processors' worth of CPU time they use.</param>
    /// <param name="ownCapacity">How many processors' worth this process may use: its quota, or the processors it may run on.</param>
    /// <param name="machineCpuCount">How many processors <paramref name="machineCpuUtilization"/> covers.</param>
    /// <param name="machineCpuUtilization">Share of the machine's CPU capacity in use, 0 to 1.</param>
    /// <param name="throttled">Whether a CPU quota throttled this process.</param>
    internal static double GetProcessShare(double cores, double ownCapacity, int machineCpuCount, double machineCpuUtilization, bool throttled)
    {
        var shareOfOwnCapacity = ownCapacity > 0 ? Math.Min(1, cores / ownCapacity) : 0;

        // Which capacity is the one that ran out decides what the share is of. A quota that
        // throttles, or processors of its own that are busier than the machine as a whole,
        // are this process's capacity: a process at a quota of a quarter of a processor is
        // the whole cause, however little of the machine that is. Otherwise the machine is
        // what is saturated, and a process bound to two of its eight processors that uses
        // one and a half of them causes under a fifth of that.
        return throttled || shareOfOwnCapacity >= machineCpuUtilization
            ? shareOfOwnCapacity
            : Math.Min(1, cores / Math.Max(1, machineCpuCount));
    }

    /// <summary>
    /// Resizes the limiter unless the controller has stopped. Returns whether the limit changed.
    /// </summary>
    private bool TrySetLimit(int requestedLimit, bool putBack, out int previousLimit, out int limit)
    {
        lock (_stateLock)
        {
            previousLimit = limit = _limiter.CurrentLimit;

            if (_stopped)
            {
                return false;
            }

            limit = _limiter.SetLimit(requestedLimit);

            if (limit == previousLimit)
            {
                return false;
            }

            AddTimeAtLimit(previousLimit);
            _lowestLimit = Math.Min(_lowestLimit, limit);
            _highestLimit = Math.Max(_highestLimit, limit);
            _changes++;

            if (putBack)
            {
                _changesPutBack++;
            }

            return true;
        }
    }

    // Called with _stateLock held.
    private void AddTimeAtLimit(int limit)
    {
        var now = Stopwatch.GetTimestamp();
        _timeAtLimit[limit] = _timeAtLimit.GetValueOrDefault(limit) + Stopwatch.GetElapsedTime(_limitSince, now);
        _limitSince = now;
    }

    private static bool IsPutBack(AdaptiveLimitChange change)
        => change is AdaptiveLimitChange.ProbeReverted or AdaptiveLimitChange.ProbeAborted or AdaptiveLimitChange.LowerReverted;

    /// <summary>
    /// The line that ends the run: where the limit went, how many of its changes were undone,
    /// and how long the run spent at each limit.
    /// </summary>
    internal static string FormatSummary(
        int currentLimit,
        int lowestLimit,
        int highestLimit,
        int changes,
        int changesPutBack,
        IEnumerable<KeyValuePair<int, TimeSpan>> timeAtLimit,
        AdaptiveRunStatistics? statistics = null)
    {
        var summary = new System.Text.StringBuilder();

        if (changes == 0)
        {
            summary.Append("Adaptive parallelism: the parallel test limit stayed at ").Append(currentLimit);
        }
        else
        {
            AppendChanges(summary, currentLimit, lowestLimit, highestLimit, changes, changesPutBack, timeAtLimit);
        }

        if (statistics is { } run)
        {
            AppendStatistics(summary, run);
        }

        return summary.ToString();
    }

    private static void AppendChanges(
        System.Text.StringBuilder summary,
        int currentLimit,
        int lowestLimit,
        int highestLimit,
        int changes,
        int changesPutBack,
        IEnumerable<KeyValuePair<int, TimeSpan>> timeAtLimit)
    {
        summary
            .Append("Adaptive parallelism: the parallel test limit ranged from ").Append(lowestLimit)
            .Append(" to ").Append(highestLimit)
            .Append(" over ").Append(changes).Append(changes == 1 ? " change" : " changes");

        if (changesPutBack > 0)
        {
            summary.Append(" (").Append(changesPutBack).Append(" put back because ").Append(changesPutBack == 1 ? "it" : "they").Append(" did not help)");
        }

        summary.Append(" and ended at ").Append(currentLimit).Append(". Time at each limit: ");

        var first = true;
        foreach (var entry in timeAtLimit)
        {
            if (!first)
            {
                summary.Append(", ");
            }

            first = false;
            summary.Append(entry.Key).Append(" for ").Append(FormatDuration(entry.Value));
        }
    }

    // Both CPU figures, because the limit is read differently on a machine that other
    // processes keep busy, and the reason the limit most often stayed where it was.
    private static void AppendStatistics(System.Text.StringBuilder summary, AdaptiveRunStatistics run)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;

        summary.Append(invariant, $". The machine's CPUs were {run.MachineCpuUtilization * 100:0}% busy on average, and this process alone used {run.ProcessCpuUtilization * 100:0}% of them");

        // Child processes are read only while the figure can change a decision, so there is
        // no average over the whole run to give.
        if (run.ChildProcessesMeasured > TimeSpan.Zero)
        {
            summary.Append(invariant, $". Its child processes used {run.ChildProcessCpuUtilization * 100:0}% in the ")
                .Append(FormatDuration(run.ChildProcessesMeasured))
                .Append(" they were measured, which is while the CPUs were nearly saturated");
        }

        if (run.HeldForOutsideLoad > TimeSpan.Zero)
        {
            summary.Append(". For ").Append(FormatDuration(run.HeldForOutsideLoad))
                .Append(" the CPUs were saturated while this process and its child processes used less than half of them, so the limit was not lowered for CPU saturation");
        }

        if (run.MostCommonRaiseBlocker != AdaptiveRaiseBlocker.None)
        {
            summary.Append(". Most common reason for not raising the limit: ").Append(Describe(run.MostCommonRaiseBlocker));
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        var seconds = (long) Math.Round(duration.TotalSeconds);
        return seconds < 60
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{seconds}s")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{seconds / 60}m {seconds % 60}s");
    }

    private static string Describe(AdaptiveRaiseBlocker blocker) => blocker switch
    {
        AdaptiveRaiseBlocker.LimitNotReached => "fewer tests are ready to run than the limit allows, so the limit is not what holds them back",
        AdaptiveRaiseBlocker.TooFewTests => "too few tests finish to measure throughput",
        AdaptiveRaiseBlocker.ThroughputNotSteady => "throughput is still changing between measurements",
        AdaptiveRaiseBlocker.CpuBusy => "the CPUs have no headroom",
        AdaptiveRaiseBlocker.MemoryBusy => "memory has no headroom",
        AdaptiveRaiseBlocker.WaitingAfterFailedRaise => "waiting after a raise that did not help, or after memory pressure",
        AdaptiveRaiseBlocker.KeepingLowerLimit => "a lower limit cost no throughput and the CPUs have been saturated recently",
        AdaptiveRaiseBlocker.AtMaximum => "it is the highest limit allowed",
        AdaptiveRaiseBlocker.LimiterTrial => "the limit of a [ParallelLimiter] is being tried",
        _ => blocker.ToString(),
    };

    private static string Describe(AdaptiveLimitChange change) => change switch
    {
        AdaptiveLimitChange.Probe => "probing for more throughput",
        AdaptiveLimitChange.ProbeReverted => "the last raise did not improve throughput",
        AdaptiveLimitChange.ProbeAborted => "the last raise left the CPUs busy",
        AdaptiveLimitChange.Recovery => "pressure eased",
        AdaptiveLimitChange.MemoryPressure => "memory pressure",
        AdaptiveLimitChange.CpuSaturation => "CPUs saturated; checking that fewer tests cost no throughput",
        AdaptiveLimitChange.LowerReverted => "the lower limit cost throughput",
        AdaptiveLimitChange.TrialAbandoned => "this process's part of the shared parallel budget changed during the measurement",
        _ => change.ToString(),
    };

    // The share of memory in use that counts as memory pressure. Lowering for memory is the
    // one change made without a trial, so it takes strong evidence: below this, a machine or
    // container that merely runs full (a CI runner with many processes, for one) is left alone.
    internal const double HighMemoryUse = 0.95;

    /// <summary>
    /// The fallback when the operating system gives no memory reading: memory in use relative
    /// to the level at which the runtime considers the machine short of memory.
    /// </summary>
    // The runtime refreshes these numbers only at a garbage collection, and they are zero
    // before the first one, so memory taken by child processes can be seen late.
    internal static double ReadRuntimeMemoryLoad()
    {
        var info = GC.GetGCMemoryInfo();
        return info.HighMemoryLoadThresholdBytes <= 0
            ? 0
            : (double) info.MemoryLoadBytes / info.HighMemoryLoadThresholdBytes;
    }

    /// <summary>
    /// How long the latest probe work item waited for a pool thread. A probe still waiting
    /// reports its wait so far, so the delay keeps growing while the pool is stuck.
    /// </summary>
    // At most one probe is queued at a time: a new one is queued only after the last has
    // cleared _probeQueuedAt. That is what lets the two fields be written without a lock.
    private TimeSpan SampleQueueDelay(long timestamp)
    {
        var probeQueuedAt = Volatile.Read(ref _probeQueuedAt);
        if (probeQueuedAt != 0)
        {
            return Stopwatch.GetElapsedTime(probeQueuedAt, timestamp);
        }

        var delay = Stopwatch.GetElapsedTime(0, Volatile.Read(ref _lastProbeDelayTicks));

        // The global queue is where timer callbacks and new work wait for a thread.
        Volatile.Write(ref _probeQueuedAt, timestamp);
        ThreadPool.UnsafeQueueUserWorkItem(static controller =>
        {
            var queuedAt = Volatile.Read(ref controller._probeQueuedAt);
            Volatile.Write(ref controller._lastProbeDelayTicks, Stopwatch.GetTimestamp() - queuedAt);
            Volatile.Write(ref controller._probeQueuedAt, 0);
        }, this, preferLocal: false);

        return delay;
    }
#endif

    public void Dispose()
    {
#if NET
        _stopSignal.Set();

        // The thread wakes on the signal and a sample takes microseconds, so this returns at
        // once. The timeout only guards against a sample stuck in the operating system.
        _thread?.Join(TimeSpan.FromSeconds(1));

        if (_lockProvider is not null)
        {
            _lockProvider.AdaptiveLockCreated = null;
        }

        _limiterTrials?.Stop();

        // A fixed session-wide limit has nothing to report.
        if (!_limiter.Limits.IsAdaptive)
        {
            return;
        }

        string summary;

        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            // From here a sample that outlived the join can no longer change the limit.
            _stopped = true;

            AddTimeAtLimit(_limiter.CurrentLimit);
            summary = FormatSummary(_limiter.CurrentLimit, _lowestLimit, _highestLimit, _changes, _changesPutBack, _timeAtLimit, _totals.ToStatistics());

            if (_failed)
            {
                summary += ". It stopped adjusting early after an error; run with --log-level Debug for details";
            }
        }

        // Information, not Debug: a failure that depends on how many tests ran at once can
        // only be understood from a log that says how many did.
        _logger.LogInformation(summary);
#endif
    }
}

/// <summary>
/// Adds up what each sample measured. Not thread-safe.
/// </summary>
internal sealed class AdaptiveRunTotals
{
    private readonly TimeSpan[] _timeNotRaising = new TimeSpan[Enum.GetValues<AdaptiveRaiseBlocker>().Length];
    private TimeSpan _sampledTime;
    private double _machineCpuSeconds;
    private double _processCpuSeconds;
    private TimeSpan _heldForOutsideLoad;
    private TimeSpan _childProcessesMeasured;
    private double _childProcessCpuSeconds;

    /// <param name="elapsed">How long the sample covers.</param>
    /// <param name="machineCpuUtilization">Share of the machine's CPU capacity in use, 0 to 1.</param>
    /// <param name="processCpuUtilization">Share of the machine's CPU capacity that this process used, 0 to 1.</param>
    /// <param name="raiseBlocker">Why the limit was not being raised, if anything stood in the way.</param>
    /// <param name="heldForOutsideLoad">Whether saturated CPUs were left alone because other processes caused the load.</param>
    /// <param name="childProcessCpuUtilization">Share of the machine's CPU capacity that this process's child processes used, 0 to 1, or <c>null</c> when it was not read for this sample.</param>
    public void Add(TimeSpan elapsed, double machineCpuUtilization, double processCpuUtilization, AdaptiveRaiseBlocker raiseBlocker, bool heldForOutsideLoad, double? childProcessCpuUtilization = null)
    {
        if (childProcessCpuUtilization is { } childProcessCpu)
        {
            _childProcessesMeasured += elapsed;
            _childProcessCpuSeconds += childProcessCpu * elapsed.TotalSeconds;
        }

        _sampledTime += elapsed;
        _machineCpuSeconds += machineCpuUtilization * elapsed.TotalSeconds;
        _processCpuSeconds += processCpuUtilization * elapsed.TotalSeconds;
        _timeNotRaising[(int) raiseBlocker] += elapsed;

        if (heldForOutsideLoad)
        {
            _heldForOutsideLoad += elapsed;
        }
    }

    /// <summary>
    /// The averages and totals so far, or <c>null</c> before the first sample.
    /// </summary>
    public AdaptiveRunStatistics? ToStatistics()
    {
        if (_sampledTime <= TimeSpan.Zero)
        {
            return null;
        }

        // From 1: index 0 is the time when nothing stood in the way of a raise.
        var mostCommon = 0;
        for (var i = 1; i < _timeNotRaising.Length; i++)
        {
            if (_timeNotRaising[i] > (mostCommon == 0 ? TimeSpan.Zero : _timeNotRaising[mostCommon]))
            {
                mostCommon = i;
            }
        }

        return new AdaptiveRunStatistics(
            _machineCpuSeconds / _sampledTime.TotalSeconds,
            _processCpuSeconds / _sampledTime.TotalSeconds,
            _heldForOutsideLoad,
            (AdaptiveRaiseBlocker) mostCommon,
            _childProcessesMeasured,
            _childProcessesMeasured > TimeSpan.Zero ? _childProcessCpuSeconds / _childProcessesMeasured.TotalSeconds : 0);
    }
}

/// <summary>
/// What the controller measured over the whole run, for its summary line.
/// </summary>
/// <param name="MachineCpuUtilization">Average share of the machine's CPU capacity in use, 0 to 1.</param>
/// <param name="ProcessCpuUtilization">Average share of the machine's CPU capacity that this process used, 0 to 1, without its child processes.</param>
/// <param name="ChildProcessesMeasured">How long the CPU use of this process's child processes was read for. They are read only while the CPUs are nearly saturated and this process alone uses too little to be the cause.</param>
/// <param name="ChildProcessCpuUtilization">Average share of the machine's CPU capacity that the child processes used over that time, 0 to 1.</param>
/// <param name="HeldForOutsideLoad">How long the CPUs were saturated while this process and its child processes used too small a share of them to lower the limit.</param>
/// <param name="MostCommonRaiseBlocker">The reason that kept the limit from being raised for the longest.</param>
internal readonly record struct AdaptiveRunStatistics(
    double MachineCpuUtilization,
    double ProcessCpuUtilization,
    TimeSpan HeldForOutsideLoad,
    AdaptiveRaiseBlocker MostCommonRaiseBlocker,
    TimeSpan ChildProcessesMeasured = default,
    double ChildProcessCpuUtilization = 0);
