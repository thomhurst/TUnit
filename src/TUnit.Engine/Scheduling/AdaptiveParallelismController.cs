using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;
#if NET
using System.Diagnostics;
using System.Runtime.Versioning;
#endif

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Resizes the parallel test limit, and the limit of each [ParallelLimiter] that can change,
/// while tests run. It samples machine load and test progress on its own thread and applies
/// what an <see cref="AdaptiveParallelismPolicy"/> for each limit decides.
/// </summary>
/// <remarks>
/// One loop serves every limit, so each is decided from the same reading of the machine and
/// only one of them is on trial at a time. Before a limit changes, the loop finds out which
/// limit tests are waiting for: a limit that nothing waits for is left alone, and saturated
/// CPUs lower the limit that admits the tests which cause them.
/// </remarks>
internal sealed class AdaptiveParallelismController : IDisposable
{
#if NET
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    // Delay CPU and throughput measurements until after startup compilation. Only
    // adaptive sessions need a memory baseline before the first wave of tests.
    internal static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(2);

    // Once the CPU time of child processes has been wanted, it is read for this long after.
    // A lowering is judged by the CPU time this process and its child processes use, so the
    // figure must not come and go within the measurement.
    private static readonly TimeSpan ChildProcessSamplingHold = TimeSpan.FromSeconds(60);

    // The CPU time of child processes is read once CPUs reach this share (or earlier under
    // shared budgets) so short-lived and browser child processes are tracked before saturation.
    private const double ChildProcessSamplingCpuUtilization = 0.65;

    // And then once a second, not at every sample: a walk reads one file or makes one call
    // for each process on the machine, and a shared CI runner stays saturated for the whole run.
    private const int SamplesPerChildProcessSample = 4;

    // Never disposed: the sampling thread may still be waiting on it after Dispose returns.
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly MaxParallelismLimiter _limiter;
    private readonly ILogger _logger;
    private Thread? _thread;

    // The limits of [ParallelLimiter]s that can change, when the session has a place to find them.
    private readonly AdaptiveLimiterTrials? _limiterTrials;
    private readonly ParallelLimitLockProvider? _lockProvider;

    // One allowance for trials that are put back, whichever limit they were of.
    private readonly AdaptiveExplorationBudget _explorationBudget = new();

    // 1 once the thread has been started.
    private int _threadStarted;

    // Timestamp of the queued probe work item, or 0 once a pool thread has run it.
    private long _probeQueuedAt;
    private long _lastProbeDelayTicks;

    // Guards the fields below, so no limit change lands after Dispose has reported the summary.
    private readonly Lock _stateLock = new();
    private readonly int _startLimit;
    private int _trackedLimit;
    private int _lowestLimit;
    private int _highestLimit;
    private int _changes;
    private int _changesPutBack;
    private BelowStartCause _belowStartCause;
    private long? _decisionSlotChanges;
    private string? _lastCpuLowering;
    private double? _peakMemoryUsed;
    private double _peakGcPauseRatio;
    private TimeSpan _peakGcPauseWindowSpan;
    private string? _memoryAtLowering;

    // How many changes of each kind were made, for the summary's details.
    private readonly int[] _changesByKind = new int[Enum.GetValues<AdaptiveLimitChange>().Length];
    private bool _stopped;
    private bool _failed;

    // How long the run spent at each limit, for the summary.
    private readonly SortedDictionary<int, TimeSpan> _timeAtLimit = [];
    private long _limitSince = Stopwatch.GetTimestamp();
    private readonly long _startedAt = Stopwatch.GetTimestamp();

    // What the samples added up to, for the summary.
    private readonly AdaptiveRunTotals _totals = new();

    private AdaptiveParallelismController(MaxParallelismLimiter limiter, ILogger logger, ParallelLimitLockProvider? lockProvider)
    {
        _limiter = limiter;
        _logger = logger;
        _lockProvider = lockProvider;
        _limiterTrials = lockProvider is null ? null : new AdaptiveLimiterTrials(lockProvider, logger, explorationBudget: _explorationBudget, telemetry: _limiter.Telemetry);
        // The limit as it is now: this process's part, when it shares a budget.
        _startLimit = _trackedLimit = _lowestLimit = _highestLimit = limiter.CurrentLimit;
        _limiter.LimitChanged += OnLimiterLimitChanged;
    }

    // Tracks every limit change (including those made by a shared budget during WarmUp) so
    // lowest/highest and time-at-limit never contradict the headline's start or final limit.
    private void OnLimiterLimitChanged()
    {
        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            var current = _limiter.CurrentLimit;
            if (current == _trackedLimit)
            {
                return;
            }

            AddTimeAtLimit(_trackedLimit);
            _trackedLimit = current;
            _lowestLimit = Math.Min(_lowestLimit, current);
            _highestLimit = Math.Max(_highestLimit, current);
        }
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

        if (!adjustsSessionLimit && lockProvider is null && limiter.Report is null)
        {
            return null;
        }

        // Attach the Windows Job Object eagerly before any static initializer or test spawns
        // child processes so early workers are included in aggregate child CPU accounting.
        AttachWindowsJobIfNeeded();

        var controller = new AdaptiveParallelismController(limiter, logger, lockProvider);

        if (adjustsSessionLimit || limiter.Report is not null)
        {
            limiter.Activity.IsObserved = adjustsSessionLimit;
            controller.StartThread();
        }
        else
        {
            // Most suites have no adaptive limiter, so the thread starts with the first one.
            lockProvider!.AdaptiveLockCreated = controller.StartThread;

            if (lockProvider.AdaptiveLocks.Length > 0)
            {
                controller.StartThread();
            }
        }

        return controller;
#else
        return null;
#endif
    }

#if NET
    private static void AttachWindowsJobIfNeeded()
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsProcessTreeReader.EnsureJobAttached();
        }
    }

    // A dedicated thread: sampling must continue while every pool thread is busy or blocked,
    // which is exactly when the limit needs lowering.
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private void StartThread()
    {
        if (Interlocked.Exchange(ref _threadStarted, 1) != 0)
        {
            return;
        }

        if (_limiter.Limits.IsAdaptive || _lockProvider is not null)
        {
            _limiter.Telemetry.IsObserved = true;
        }

        var thread = new Thread(Run)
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
    private void Run()
    {
        var limits = _limiter.Limits;

        try
        {
            var machine = limits.IsAdaptive ? MachineResourceSampler.Create() : null;
            // Some tests may already hold slots when this thread starts. Count the
            // entire first wave so their delayed allocations are included too.
            var projection = new TestMemoryProjection();
            projection.Observe(machine?.Sample().MemoryUsed, 0);

            // Woken at once when the run ends first, so Dispose never waits for the warm-up.
            if (_stopSignal.Wait(WarmUp))
            {
                return;
            }

            if (limits.IsAdaptive)
            {
                _logger.LogDebug($"Adaptive parallelism enabled: limit starts at {limits.Initial} and moves between {limits.Minimum} and {limits.Maximum}");
            }

            Sample(limits, machine, projection);
        }
        catch (Exception ex)
        {
            // An exception escaping a dedicated thread terminates the process. Fall back to the
            // limits a run without adaptive parallelism uses.
            _logger.LogDebug($"Adaptive parallelism stopped after an error; limits reset to where they started: {ex}");

            if (limits.IsAdaptive)
            {
                // Within this process's part of a shared budget, which is not a ceiling for
                // an adaptive limit: nothing else would keep it there from now on.
                TrySetLimit(_limiter.FallbackLimit, AdaptiveLimitChange.None, expectedSlotChanges: null, out _, out _);

                // Nothing moves the limit from here on, so it follows the part again.
                _limiter.FollowShare();
            }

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
    private void Sample(ParallelismLimits limits, MachineResourceSampler? machine, TestMemoryProjection projection)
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
        machine ??= MachineResourceSampler.Create();
        machine?.Sample();
        var childProcesses = new ChildProcessLoadTracker(ProcessTreeCpuSampler.Create(), SamplesPerChildProcessSample);
        var saidChildProcessesUnavailable = false;
        long childProcessesWantedUntil = 0;
        var ownCoresIncludeChildProcesses = false;

        var processorCount = Environment.ProcessorCount;

        // Null when only the limits of [ParallelLimiter]s can change.
        var policy = limits.IsAdaptive ? new AdaptiveParallelismPolicy(limits, processorCount, explorationBudget: _explorationBudget) : null;
        // One snapshot of the two, so the count this loop starts from belongs to the limit
        // the policy starts from.
        var (previousSlotChanges, knownLimit) = _limiter.ReadSlots();

        // The limit can have moved during the warm-up, when another process joined the
        // budget: the summary's range has to include where it is now.
        NoteLimitSetElsewhere(_startLimit, knownLimit);

        if (policy is not null && knownLimit != limits.Initial)
        {
            // A budget shared with other test processes has this one start at its part.
            policy.Rebase(TimeSpan.Zero, knownLimit);
        }
        var activity = _limiter.Activity;
        var previousCpuTime = getProcessCpuTime();
        var gcPauseWindow = new GcPauseWindow(GC.GetTotalPauseDuration());
        var previousTimestamp = Stopwatch.GetTimestamp();
        var previousReleasedSlots = _limiter.ReleasedSlots;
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
            var gcPause = GC.GetTotalPauseDuration();
            var timestamp = Stopwatch.GetTimestamp();
            var releasedSlots = _limiter.ReleasedSlots;
            var elapsed = Stopwatch.GetElapsedTime(previousTimestamp, timestamp);

            // Compute GC pause overhead over a rolling 10s window (requiring >= 5s of history)
            // so a single normal 200-300ms Gen2 STW pause never aliases to 80-99% on a 250ms tick.
            var gcPauseRatio = gcPauseWindow.Record(elapsed, gcPause);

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
            // With a shared budget they are read from the level at which the CPUs have no
            // headroom: from there the limit can leave its part on the strength of this
            // process's share alone, which must not leave out the browsers its tests drive.
            var childProcessSamplingFrom = _limiter.ShareMembers > 1
                ? AdaptiveParallelismPolicy.CpuHeadroomUtilization
                : ChildProcessSamplingCpuUtilization;

            if (GetProcessShare(processCores, ownCapacity, machineCpuCount, machineCpuUtilization, machineLoad.CpuThrottled) < AdaptiveParallelismPolicy.OwnSaturationShare
                && (machineLoad.CpuStalled || cpuUtilization >= childProcessSamplingFrom))
            {
                childProcessesWantedUntil = timestamp + (long) (ChildProcessSamplingHold.TotalSeconds * Stopwatch.Frequency);
            }

            var childProcessCores = childProcesses.Update(
                timestamp,
                wanted: timestamp < childProcessesWantedUntil);

            if (childProcesses.Unavailable && !saidChildProcessesUnavailable)
            {
                saidChildProcessesUnavailable = true;
                _logger.LogDebug("Adaptive parallelism: the CPU time of child processes cannot be read on this machine, so only the test process's own CPU time counts as its load");
            }

            var ownCores = processCores + childProcessCores;

            // Whether the figure covers child processes changes when their reading starts or
            // stops. Samples on either side of that cannot be compared.
            var ownCoresChangedBasis = childProcesses.HasReading != ownCoresIncludeChildProcesses;
            ownCoresIncludeChildProcesses = childProcesses.HasReading;
            var processShare = GetProcessShare(ownCores, ownCapacity, machineCpuCount, machineCpuUtilization, machineLoad.CpuThrottled);

            // Publish live metrics for SharedParallelBudget (collective CPU attribution) and
            // ThreadPoolStarvationMonitor (avoid adding threads during CPU saturation).
            _limiter.UpdateRuntimeMetrics(ownCores, cpuUtilization);

            // When pinned to a subset of cores or under a CPU quota, report process/child CPU
            // relative to allowed capacity rather than total host cores (#7915).
            var reportCapacity = ownCapacity < machineCpuCount ? ownCapacity : machineCpuCount;
            var capacityDenominator = reportCapacity > 0 ? reportCapacity : 1;
            var reportMachineCpu = ownCapacity < machineCpuCount
                ? cpuUtilization
                : (hasMachineCpuReading ? machineCpuUtilization : cpuUtilization);
            var processCpu = Math.Min(1, processCores / capacityDenominator);
            var childProcessCpu = Math.Min(1 - processCpu, childProcessCores / capacityDenominator);

            var measuredMemoryLoad = machineLoad.MemoryUsed is { } memoryUsed
                ? memoryUsed / HighMemoryUse
                : ReadRuntimeMemoryLoad();

            // Gate Linux PSI memory stalls on actual memory utilization (#8003): routine
            // page-cache reclaim from containers at 64% RAM should not halve concurrency.
            var memoryLoad = measuredMemoryLoad;
            memoryStalledSamples = machineLoad.MemoryStalled ? memoryStalledSamples + 1 : 0;
            var memoryPressureStall = IsMemoryPressureStall(machineLoad, memoryStalledSamples);
            if (memoryPressureStall)
            {
                memoryLoad = Math.Max(memoryLoad, 1);
            }

            var queueDelay = SampleQueueDelay(timestamp);
            var cpuStalled = IsCpuStalled(machineLoad, cpuUtilization);
            var telemetry = _limiter.Telemetry.DrainSample();
            var collectiveBudgetCpuShare = _limiter.CollectiveBudgetCpuShare;
            _explorationBudget.Advance(elapsed);

            // The reading every limit is decided from. Each policy adds its own test/failure/
            // contention/latency/hook-wait signals to it so session-wide signals from unrelated
            // tests never block or distort an individual [ParallelLimiter]'s policy.
            var reading = new AdaptiveSample(
                elapsed,
                cpuUtilization,
                processShare,
                memoryLoad,
                queueDelay,
                CompletedTests: 0,
                LimitReached: false,
                cpuStalled,
                OwnCores: ownCores,
                OwnCoresChangedBasis: ownCoresChangedBasis,
                GcPauseRatio: gcPauseRatio,
                LatencyRatio: 0,
                HookWaitShare: 0,
                ContentionFailedTests: 0,
                CollectiveBudgetCpuShare: collectiveBudgetCpuShare,
                // Both the session and [ParallelLimiter] policies need to know whether child
                // process CPU has been read, so neither mistakes its own unread load for external.
                ProcessShareCountsChildProcesses: childProcesses.HasReading || childProcesses.Unavailable);

            // Saturated CPUs lower the limit that admits the tests which cause them. While
            // most of the running tests are inside one [ParallelLimiter], that is its limit:
            // a lower session-wide limit would change nothing for tests that are already
            // held back further down.
            _limiter.Report?.Sample(elapsed, hasMachineCpuReading ? machineCpuUtilization : null, _limiter.AvailableSlots > 0);
            var pressureOwner = _limiterTrials?.FindPressureOwner(_limiter.HeldSlots, sessionLimitBusy: policy?.IsBusy ?? false);

            // Read once for the sample. The count this loop expects is the last one it read
            // plus the changes it made itself, so any other count means the number of slots
            // was changed from elsewhere: this process's part of a budget it shares with
            // other test processes. A count of the changes, not the number of slots: a part
            // that went down and came back between two samples still spoils the measurement.
            // A change that lands after this read is seen by the next sample, which is why
            // the count is never read again further down. The number of slots is read with
            // it, as one snapshot: a resize counts itself before it moves the slots, and a
            // new count paired with the old number would leave the policy at a limit that
            // is no longer applied, with no difference left for the next sample to see.
            var (slotChanges, limitNow, shareMembers) = _limiter.ReadSlotState();
            var slotsSetElsewhere = slotChanges != previousSlotChanges;
            var slotsSetHere = false;
            previousSlotChanges = slotChanges;

            if (policy is not null)
            {
                // Every slot in use is not enough: with fewer tests ready to run than the
                // limit allows, a higher limit would start nothing.
                var hasUnmetDemand = _limiter.HasUnmetDemand(_limiterTrials?.HasQueuedTestsWithFreePlaces() ?? false);

                var activeSlots = _limiter.HeldSlots;
                var memoryCeiling = projection.Observe(machineLoad.MemoryUsed, activeSlots);
                var wasPolicyBusy = policy.IsBusy;
                AdaptiveDecision decision;

                if (slotsSetElsewhere)
                {
                    // This sample was measured under more than one limit. Throughput measurements
                    // are discarded, while any failures/timeouts observed in this sample are still
                    // passed to Rebase so a failing raise trial pins its failure ceiling (and reverts
                    // if the rebased limit still exceeds it).
                    decision = policy.Rebase(elapsed, limitNow, telemetry.Failures, telemetry.ContentionFailures);
                    NoteLimitSetElsewhere(knownLimit, limitNow);

                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.LogDebug($"Adaptive parallelism: limit {knownLimit} -> {limitNow} (this process's part of the shared parallel budget changed)");
                    }

                    knownLimit = limitNow;
                }
                else
                {
                    decision = policy.OnSample(reading with
                    {
                        CompletedTests = releasedSlots - previousReleasedSlots,
                        CurrentEpochCompletions = telemetry.CurrentEpochCompletions,
                        FailedTests = telemetry.Failures,
                        ContentionFailedTests = telemetry.ContentionFailures,
                        LatencyRatio = telemetry.LatencyRatio,
                        LatencyRatioSamples = telemetry.LatencyRatioSamples,
                        RejectOnlyLatencyRatio = telemetry.RejectOnlyLatencyRatio,
                        RejectOnlyLatencyRatioSamples = telemetry.RejectOnlyLatencyRatioSamples,
                        HookWaitShare = telemetry.HookWaitShare,
                        SlotTicks = telemetry.SlotTicks,
                        HookTicks = telemetry.HookTicks,
                        LimitReached = hasUnmetDemand,
                        TrialsBlocked = _limiterTrials?.IsBusy ?? false,
                        PressureElsewhere = pressureOwner is not null,
                        OverLimit = activeSlots > _limiter.CurrentLimit,
                        BudgetMembers = shareMembers,
                        SharedCeiling = _limiter.AdaptiveSharedCeiling,
                        ActiveSlots = activeSlots,
                        MemoryCeiling = memoryCeiling,
                    });
                }

                // Freeze method latency baselines BEFORE publishing a probe raise so newly admitted
                // probe rows cannot train the pre-probe baseline, and keep frozen through rollback
                // until TrySetLimit has applied the restored limit and advanced the epoch (#7915).
                if (policy.IsProbing)
                {
                    _limiter.Telemetry.SetSessionLatencyBaselineFrozen(true);
                }

                if (decision.Change != AdaptiveLimitChange.None
                    && TrySetLimit(decision.Limit, decision.Change, previousSlotChanges, out var previousLimit, out var limit))
                {
                    // One change of the number of slots, and this loop's own: counted here,
                    // not read back, so a change from elsewhere in the meantime still shows
                    // as a difference to the next sample.
                    var pressureEvidence = RecordPressureDecision(decision.Change, policy.SaturationDuration, reading,
                        machineLoad.MemoryUsed, measuredMemoryLoad, memoryPressureStall, previousLimit);
                    previousSlotChanges++;
                    slotsSetHere = true;
                    knownLimit = limit;

                    if (decision.Change is AdaptiveLimitChange.MemoryPressure
                        or AdaptiveLimitChange.ProjectedMemoryCap
                        or AdaptiveLimitChange.GcContention
                        or AdaptiveLimitChange.ContentionFailureBackoff
                        or AdaptiveLimitChange.ProbeRevertedForFailures)
                    {
                        _limiter.CapStableMeasuredLimit(limit);
                    }

                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        // Both CPU figures: a busy machine with an idle test process means the load
                        // comes from elsewhere, such as other test processes.
                        _logger.LogDebug($"Adaptive parallelism: limit {previousLimit} -> {limit} ({AdaptiveParallelismSummary.Describe(decision.Change)}); CPU {cpuUtilization * 100:0}% in the latest sample ({processCpu * 100:0}% from this process, {childProcessCpu * 100:0}% from its child processes), memory load {memoryLoad * 100:0}%.{pressureEvidence}{AdaptiveParallelismSummary.DescribeMeasurement(decision.Change, policy)}");
                    }
                }

                if (!policy.IsProbing)
                {
                    _limiter.Telemetry.SetSessionLatencyBaselineFrozen(false);
                }

                // Record a stable measured limit for --adaptive-profile only under unshared
                // parallel execution outside unfinished trials or sequential phases.
                var hasParallelWork = !activity.InSequentialPhase
                    && (_limiter.HeldSlots > 0 || releasedSlots > previousReleasedSlots);
                if (!slotsSetElsewhere
                    && !policy.IsBusy
                    && shareMembers <= 1
                    && hasParallelWork)
                {
                    _limiter.RecordStableMeasuredLimit(knownLimit);
                }

                // What holds tests back right now, for the summary. The session-wide limit
                // first: when tests wait for it, it is the one this controller can move.
                ParallelLimitLock? bindingLimiter = null;

                var bottleneck = activity.InSequentialPhase ? ParallelismBottleneck.NotInParallel
                    : hasUnmetDemand ? ParallelismBottleneck.SessionLimit
                    : (bindingLimiter = _limiterTrials?.FindBindingLimiter()) is not null ? ParallelismBottleneck.Limiter
                    : activity.WaitingForKeys > 0 ? ParallelismBottleneck.NotInParallelKey
                    : ParallelismBottleneck.None;

                lock (_stateLock)
                {
                    if (machineLoad.MemoryUsed is { } used)
                    {
                        _peakMemoryUsed = Math.Max(_peakMemoryUsed ?? 0, used);
                    }

                    if (gcPauseRatio > _peakGcPauseRatio)
                    {
                        _peakGcPauseRatio = gcPauseRatio;
                        _peakGcPauseWindowSpan = gcPauseWindow.LastWindowSpan;
                    }

                    _totals.Add(
                        elapsed,
                        reportMachineCpu,
                        processCpu,
                        policy.RaiseBlocker,
                        policy.HeldForOutsideLoad,
                        childProcesses.HasReading ? childProcessCpu : null,
                        bottleneck,
                        bindingLimiter?.LimitType.Name,
                        // The figure the policy decides from, which is the higher one for a
                        // process bound to some of the processors or held to a CPU quota.
                        decisionCpuUtilization: cpuUtilization,
                        cpuBusy: cpuStalled
                            || cpuUtilization >= AdaptiveParallelismPolicy.CpuHeadroomUtilization
                            || queueDelay >= AdaptiveParallelismPolicy.QueueDelayLimit,
                        policyBusy: wasPolicyBusy);
                }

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
                        _logger.LogDebug($"Adaptive parallelism: not raising the limit of {decision.Limit}: {AdaptiveParallelismSummary.Describe(raiseBlocker)}");
                    }
                }
            }

            // The number of slots is what the limiters' tests compete for. It changes with
            // the policy's decisions, and with this process's part of a budget it shares
            // with other test processes.
            _limiterTrials?.Update(reading, policy?.IsBusy ?? false, sessionLimitChanged: slotsSetElsewhere || slotsSetHere, pressureOwner);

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
    /// Whether tasks waiting for a CPU count as the CPUs being short. A quota that throttles
    /// the process always does. Tasks that wait while the CPUs are mostly idle do not: on a
    /// machine with a few processors, tests that wake up together wait for one for a moment
    /// however little work there is, and a limit lowered for that ran half as many tests at
    /// half the CPU use (#7915).
    /// </summary>
    /// <param name="load">The reading of the machine.</param>
    /// <param name="cpuUtilization">Share of the CPU capacity in use, 0 to 1.</param>
    internal static bool IsCpuStalled(MachineLoad load, double cpuUtilization)
        => load.CpuThrottled
            || (load.CpuStalled && cpuUtilization >= AdaptiveParallelismPolicy.CpuHeadroomUtilization);

    // Linux PSI memory stalls can fire during routine clean page-cache reclaim even with
    // plenty of available RAM. Fast 2-sample halving requires >= 80% memory used; below 80%,
    // require sustained multi-second stalls at >= 70% memory used (#8003).
    internal const double MemoryStallFastTriggerUse = 0.80;
    internal const double MemoryStallSustainedUse = 0.70;
    internal const int SustainedMemoryStallSamples = 8;

    internal static bool IsMemoryPressureStall(MachineLoad load, int consecutiveStalledSamples)
    {
        if (consecutiveStalledSamples < 2)
        {
            return false;
        }

        if (load.MemoryUsed is not { } used)
        {
            return true;
        }

        if (used >= MemoryStallFastTriggerUse)
        {
            return true;
        }

        return used >= MemoryStallSustainedUse && consecutiveStalledSamples >= SustainedMemoryStallSamples;
    }

    /// <summary>
    /// Resizes the limiter unless the controller has stopped. Returns whether the limit changed.
    /// </summary>
    /// <param name="requestedLimit">The limit the policy decided.</param>
    /// <param name="change">Why it changes, or <see cref="AdaptiveLimitChange.None"/> when no policy decided it.</param>
    /// <param name="expectedSlotChanges">
    /// The count of slot changes the decision was made under, or <c>null</c> to resize
    /// whatever happened since. With another count the limit is left as it is: the sample
    /// after this one sees the difference and rebases the policy.
    /// </param>
    /// <param name="previousLimit">The limit before the call.</param>
    /// <param name="limit">The limit after it.</param>
    private bool TrySetLimit(int requestedLimit, AdaptiveLimitChange change, long? expectedSlotChanges, out int previousLimit, out int limit)
    {
        lock (_stateLock)
        {
            previousLimit = limit = _limiter.CurrentLimit;

            if (_stopped)
            {
                return false;
            }

            // Whether this call changed the slots is the limiter's to say: a change of this
            // process's part of a shared budget just before it must not be counted as this
            // controller's own, or the sample after it would not rebase the policy.
            limit = _limiter.SetLimit(requestedLimit, expectedSlotChanges, out previousLimit, out var changed);

            if (!changed)
            {
                return false;
            }

            if (_trackedLimit != limit)
            {
                AddTimeAtLimit(_trackedLimit);
                _trackedLimit = limit;
            }

            _lowestLimit = Math.Min(_lowestLimit, limit);
            _highestLimit = Math.Max(_highestLimit, limit);
            // A partial recovery can leave the run below its start. Keep the reason
            // for the pressure reduction until a shared-budget change supersedes it.
            _decisionSlotChanges = expectedSlotChanges + 1;
            _belowStartCause.Record(change, limit < _startLimit, limit > previousLimit);
            _changes++;
            _changesByKind[(int) change]++;

            if (AdaptiveParallelismSummary.IsPutBack(change))
            {
                _changesPutBack++;
            }

            return true;
        }
    }

    // The limit moved without a decision of this controller: counted for the summary's
    // range and its time at each limit, not as one of its changes.
    private void NoteLimitSetElsewhere(int previousLimit, int limit)
    {
        lock (_stateLock)
        {
            _belowStartCause = default;
            if (_stopped || limit == previousLimit)
            {
                return;
            }

            if (_trackedLimit != limit)
            {
                AddTimeAtLimit(_trackedLimit);
                _trackedLimit = limit;
            }

            _lowestLimit = Math.Min(_lowestLimit, limit);
            _highestLimit = Math.Max(_highestLimit, limit);
        }
    }

    internal struct BelowStartCause
    {
        public AdaptiveLimitChange Current { get; private set; }
        private AdaptiveLimitChange _beforeCpuTrial;

        public void Record(AdaptiveLimitChange change, bool belowStart, bool raised)
        {
            switch (change)
            {
                case AdaptiveLimitChange.CpuSaturation:
                case AdaptiveLimitChange.GcContention:
                    _beforeCpuTrial = Current;
                    if (belowStart) Current = change;
                    break;
                case AdaptiveLimitChange.MemoryPressure when belowStart:
                case AdaptiveLimitChange.ContentionFailureBackoff when belowStart:
                case AdaptiveLimitChange.ProjectedMemoryCap when belowStart:
                case AdaptiveLimitChange.SharedBudgetCap when belowStart:
                    Current = change;
                    break;
                case AdaptiveLimitChange.LowerReverted:
                case AdaptiveLimitChange.LowerRevertedForCpuTime:
                case AdaptiveLimitChange.LowerCpuMeasurementChanged:
                case AdaptiveLimitChange.LowerLostMeasurement:
                case AdaptiveLimitChange.LowerNotJudged:
                case AdaptiveLimitChange.TrialAbandoned when raised:
                    Current = _beforeCpuTrial;
                    break;
            }
        }
    }

    private string? RecordPressureDecision(AdaptiveLimitChange change, TimeSpan saturationDuration, AdaptiveSample sample,
        double? memoryUsed, double measuredMemoryLoad, bool memoryStalled, int previousLimit)
    {
        lock (_stateLock)
        {
            if (change == AdaptiveLimitChange.CpuSaturation)
            {
                var signal = sample.CpuStalled ? "OS reported CPU stalls"
                    : sample.QueueDelay >= AdaptiveParallelismPolicy.QueueDelayLimit ? "thread-pool work queued"
                    : previousLimit > _startLimit ? "above starting limit"
                    : "sustained own CPU oversubscription";
                return _lastCpuLowering = FormattableString.Invariant(
                    $" Last CPU lowering: {saturationDuration.TotalSeconds:0.##}s of saturation, CPUs {sample.CpuUtilization:0%} busy, test process and children {sample.ProcessCpuUtilization:0%} of capacity ({signal}).");
            }
            if (change == AdaptiveLimitChange.MemoryPressure)
            {
                var memory = memoryUsed is { } fraction ? FormattableString.Invariant($"{fraction:0%} memory in use")
                    : FormattableString.Invariant($"{measuredMemoryLoad:0%} of the runtime pressure threshold");
                return _memoryAtLowering = $" Last memory lowering: {memory}" + (memoryStalled ? ", with memory reclaim stalls." : ".");
            }
            return null;
        }
    }

    // Called with _stateLock held.
    private void AddTimeAtLimit(int limit)
    {
        var now = Stopwatch.GetTimestamp();
        _timeAtLimit[limit] = _timeAtLimit.GetValueOrDefault(limit) + Stopwatch.GetElapsedTime(_limitSince, now);
        _limitSince = now;
    }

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

        // The thread wakes on the signal, in its warm-up as much as between samples, and a
        // sample takes microseconds, so this returns at once. The timeout only guards against
        // a sample stuck in the operating system.
        _thread?.Join(TimeSpan.FromSeconds(1));

        _limiter.LimitChanged -= OnLimiterLimitChanged;

        if (_lockProvider is not null)
        {
            _lockProvider.AdaptiveLockCreated = null;
        }

        _limiterTrials?.Stop();
        _limiter.Telemetry.SetSessionLatencyBaselineFrozen(false);

        // A fixed session-wide limit has nothing to report.
        if (!_limiter.Limits.IsAdaptive)
        {
            return;
        }

        string summary;
        string details;
        bool moved;

        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            // From here a sample that outlived the join can no longer change the limit.
            _stopped = true;

            var (slotChanges, finalLimit) = _limiter.ReadSlots();
            if (_trackedLimit != finalLimit)
            {
                AddTimeAtLimit(_trackedLimit);
                _trackedLimit = finalLimit;
            }

            _lowestLimit = Math.Min(_lowestLimit, finalLimit);
            _highestLimit = Math.Max(_highestLimit, finalLimit);
            AddTimeAtLimit(finalLimit);

            // Against the whole run, warm-up included: that is the duration the reader
            // sees next to this line.
            var (hookWaitShare, hookWaitTime, topHookClass) = _limiter.Telemetry.GetHookWaitSummary();
            var modalLimit = ComputeModalLimit(_timeAtLimit, finalLimit);
            var statistics = _totals.ToStatistics() is { } totals
                ? totals with
                {
                    RunTime = Stopwatch.GetElapsedTime(_startedAt),
                    MostWaitedKey = _limiter.Activity.MostWaitedKey?.Key,
                    KeysWaitedFor = _limiter.Activity.KeysWaitedFor,
                    HookWaitShare = hookWaitShare,
                    HookWaitTime = hookWaitTime,
                    TopHookClass = topHookClass,
                    PeakGcPauseRatio = _peakGcPauseRatio,
                    PeakGcPauseWindow = _peakGcPauseWindowSpan,
                    ModalLimit = modalLimit,
                    ProbeReverts = _changesByKind[(int) AdaptiveLimitChange.ProbeReverted],
                }
                : (AdaptiveRunStatistics?) null;

            moved = _changes > 0;
            var cause = slotChanges == _decisionSlotChanges ? _belowStartCause.Current : AdaptiveLimitChange.None;
            summary = AdaptiveParallelismSummary.Format(_startLimit, finalLimit, _lowestLimit, _highestLimit, _changes, _changesPutBack, statistics, TestProcessName.Current, cause);
            details = AdaptiveParallelismSummary.FormatDetails(_timeAtLimit, statistics, _changesByKind, finalLimit, TestProcessName.Current);

            if (_peakMemoryUsed is { } peak)
            {
                details += FormattableString.Invariant($" Peak sampled memory use: {peak:0%}.");
            }
            if (_peakGcPauseRatio >= AdaptiveParallelismPolicy.GcHeadroomPauseRatio)
            {
                details += FormattableString.Invariant($" Peak GC pause overhead: {_peakGcPauseRatio:0%}.");
            }
            details += _memoryAtLowering + _lastCpuLowering;

            if (_failed)
            {
                summary += " It stopped adjusting early after an error; run with --log-level Debug for details.";
            }
        }

        // Information, not Debug: a failure that depends on how many tests ran at once can
        // only be understood from a log that says how many did.
        _logger.LogSessionMessage(summary);

        // The figures behind it matter when the limit moved. For a limit that stayed where a
        // fixed one would be, they are there for whoever asks for them.
        if (moved)
        {
            _logger.LogSessionMessage(details);
        }
        else
        {
            _logger.LogDebug(details);
        }
#endif
    }

#if NET
    /// <summary>
    /// Returns the limit where the run spent the most time when it strictly exceeds the
    /// <paramref name="finalLimit"/> duration (no tie) and accounts for at least 40% of a run of 1s or more.
    /// </summary>
    internal static int? ComputeModalLimit(IReadOnlyDictionary<int, TimeSpan> timeAtLimit, int finalLimit)
    {
        var total = TimeSpan.Zero;
        var bestLimit = finalLimit;
        var bestDuration = timeAtLimit.TryGetValue(finalLimit, out var finalDuration) ? finalDuration : TimeSpan.Zero;
        var tiedWithNonFinal = false;

        foreach (var entry in timeAtLimit)
        {
            total += entry.Value;
            if (entry.Key == finalLimit)
            {
                continue;
            }

            if (entry.Value > bestDuration)
            {
                bestDuration = entry.Value;
                bestLimit = entry.Key;
                tiedWithNonFinal = false;
            }
            else if (entry.Value == bestDuration && bestLimit != finalLimit)
            {
                tiedWithNonFinal = true;
            }
        }

        if (bestLimit != finalLimit
            && !tiedWithNonFinal
            && bestDuration > finalDuration
            && total >= TimeSpan.FromSeconds(1)
            && bestDuration.Ticks * 10 >= total.Ticks * 4)
        {
            return bestLimit;
        }

        return null;
    }
#endif
}

#if NET
/// <summary>
/// Computes GC stop-the-world pause overhead over a rolling 10-second window (requiring at
/// least 5 seconds of elapsed wall time before reporting a non-zero ratio). Prevents a single
/// normal 200-300ms Gen2 GC pause from aliasing to 80-99% on a 250ms sampling interval (#7915).
/// </summary>
internal sealed class GcPauseWindow
{
    internal static readonly TimeSpan MinimumWindow = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan WindowDuration = TimeSpan.FromSeconds(10);

    private const int Capacity = 64;
    private readonly (TimeSpan Clock, TimeSpan TotalPause)[] _ring = new (TimeSpan, TimeSpan)[Capacity];
    private int _head;
    private int _count;
    private TimeSpan _clock;

    public GcPauseWindow(TimeSpan initialTotalPause)
    {
        _ring[0] = (TimeSpan.Zero, initialTotalPause);
        _head = 0;
        _count = 1;
    }

    public TimeSpan LastWindowSpan { get; private set; }

    public double Record(TimeSpan elapsed, TimeSpan totalPause)
    {
        if (elapsed <= TimeSpan.Zero)
        {
            return 0;
        }

        _clock += elapsed;

        if (_count == Capacity)
        {
            _head = (_head + 1) % Capacity;
            _count--;
        }

        var tail = (_head + _count) % Capacity;
        _ring[tail] = (_clock, totalPause);
        _count++;

        // Evict oldest samples while keeping the window spanning at least WindowDuration.
        while (_count >= 3)
        {
            var nextHead = (_head + 1) % Capacity;
            if (_clock - _ring[nextHead].Clock < WindowDuration)
            {
                break;
            }

            _head = nextHead;
            _count--;
        }

        var oldest = _ring[_head];
        var span = _clock - oldest.Clock;
        if (span < MinimumWindow)
        {
            LastWindowSpan = TimeSpan.Zero;
            return 0;
        }

        LastWindowSpan = span;
        var pauseDelta = totalPause - oldest.TotalPause;
        if (pauseDelta <= TimeSpan.Zero)
        {
            return 0;
        }

        return Math.Clamp(pauseDelta.TotalSeconds / span.TotalSeconds, 0, 1);
    }
}
#endif
