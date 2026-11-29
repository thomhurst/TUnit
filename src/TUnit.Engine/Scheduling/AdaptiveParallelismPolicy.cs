namespace TUnit.Engine.Scheduling;

/// <summary>
/// One observation of the machine and of test progress since the previous one.
/// </summary>
/// <param name="Elapsed">Time since the previous sample.</param>
/// <param name="CpuUtilization">Share of the machine's CPU capacity in use, 0 to 1.</param>
/// <param name="ProcessCpuUtilization">Share of the machine's CPU capacity that this process and its child processes use, 0 to 1.</param>
/// <param name="MemoryLoad">Memory in use relative to the level that counts as high. 1 or more means memory pressure.</param>
/// <param name="QueueDelay">How long work queued to the thread pool waited for a thread.</param>
/// <param name="CpuStalled">Whether the operating system reported tasks waiting for a CPU, or a CPU quota throttling the process.</param>
/// <param name="CompletedTests">Tests that finished since the previous sample.</param>
/// <param name="LimitReached">Whether every slot of the parallel limit was in use.</param>
/// <param name="TrialsBlocked">Whether the limit of a [ParallelLimiter] is on trial, so this limit must not start one or come back up: each would change the throughput the other is measured by.</param>
internal readonly record struct AdaptiveSample(
    TimeSpan Elapsed,
    double CpuUtilization,
    double ProcessCpuUtilization,
    double MemoryLoad,
    TimeSpan QueueDelay,
    long CompletedTests,
    bool LimitReached,
    bool CpuStalled = false,
    bool TrialsBlocked = false);

internal enum AdaptiveLimitChange
{
    None,

    /// <summary>Raised to find out whether more concurrent tests complete more tests per second.</summary>
    Probe,

    /// <summary>The last probe did not raise throughput enough, so its raise was undone.</summary>
    ProbeReverted,

    /// <summary>The last probe left the CPUs busy, so its raise was undone without waiting for a verdict.</summary>
    ProbeAborted,

    /// <summary>Raised back toward the starting limit after pressure eased.</summary>
    Recovery,

    /// <summary>Lowered because the machine or container is nearly out of memory.</summary>
    MemoryPressure,

    /// <summary>Lowered to find out whether fewer concurrent tests relieve saturated CPUs at no cost in throughput.</summary>
    CpuSaturation,

    /// <summary>The last lowering for CPU saturation cost throughput, so it was undone.</summary>
    LowerReverted,

    /// <summary>
    /// The number of tests the session runs at once changed for another reason while a trial
    /// was being measured (this process's part of a shared budget), so the trial was dropped.
    /// </summary>
    TrialAbandoned,
}

internal readonly record struct AdaptiveDecision(int Limit, AdaptiveLimitChange Change);

/// <summary>
/// Why the latest measurement window did not end in a raise.
/// </summary>
internal enum AdaptiveRaiseBlocker
{
    /// <summary>No window has ended yet, or the latest one ended in a change.</summary>
    None,

    /// <summary>Fewer tests were ready to run than the limit allows, so the limit is not what holds them back.</summary>
    LimitNotReached,

    /// <summary>Too few tests finished to measure throughput.</summary>
    TooFewTests,

    /// <summary>Throughput differed between the latest two windows, so a trial could not be judged.</summary>
    ThroughputNotSteady,

    CpuBusy,

    MemoryBusy,

    /// <summary>An earlier raise failed, or memory pressure is recent, and its wait has not passed.</summary>
    WaitingAfterFailedRaise,

    /// <summary>A lower limit cost no throughput and is being kept for now.</summary>
    KeepingLowerLimit,

    AtMaximum,

    /// <summary>The limit of a [ParallelLimiter] is being tried, and two trials at once cannot be told apart.</summary>
    LimiterTrial,
}

/// <summary>
/// Decides the parallel test limit from a stream of <see cref="AdaptiveSample"/>s. It holds no
/// clock and does no I/O, so the same samples always produce the same decisions.
/// </summary>
/// <remarks>
/// <para>
/// The run starts at the limit a run without adaptive parallelism uses, and a move away from it
/// has to pay for itself in completed tests per second. Machine metrics alone cannot justify
/// one. Idle CPUs do not mean more tests would help: tests that wait on a database pool, a
/// container or a lock leave the CPU idle, and running more of them only makes each one wait
/// longer inside its body, toward [Timeout]. Saturated CPUs do not mean fewer tests would help
/// either: when the tests mostly wait on I/O, a lower limit only gives throughput away.
/// </para>
/// <para>
/// Saturation that other processes cause is no reason to lower at all. A process that uses a
/// small share of the CPUs cannot relieve them by running fewer tests, so the next sample is
/// as saturated as the last, and its throughput moves with the other processes' load, which
/// makes any verdict on a lowering noise. The limit is lowered for saturated CPUs only while
/// this process and the processes it started use at least <see cref="OwnSaturationShare"/> of
/// them, and is held otherwise.
/// </para>
/// <para>
/// So every change is a trial. The policy measures throughput, changes the limit, measures
/// again, and keeps a raise only when throughput rose by a fair share of the raise, and a
/// lowering only when throughput fell by less than a fair share of it. A failed trial puts the
/// limit back and makes the next one wait longer.
/// </para>
/// <para>
/// A trial compares two windows, so it means something only while the tests themselves are not
/// changing. Tests that all wait on one shared fixture and then finish together look like a
/// gain to whichever trial is running. So a trial starts only after two windows in a row agree
/// on throughput, and a raise above the starting limit is also held to what it does to the
/// CPUs: it is undone as soon as they are busy, without waiting for the verdict.
/// </para>
/// <para>
/// There are two exceptions. Memory pressure lowers the limit at once, because swapping or an
/// out-of-memory kill costs far more than a trial. And the starting limit needs no proof: the
/// policy returns to it once the machine has headroom again.
/// </para>
/// </remarks>
internal sealed class AdaptiveParallelismPolicy
{
    // At or above this, with work also queuing for a thread, more runnable work exists than CPUs.
    internal const double SaturatedCpuUtilization = 0.95;

    // Saturated CPUs count against this process only while it and its child processes use at
    // least this share of the machine's CPU capacity: more than everything else together. Below
    // it, most of the load is not this process's to remove. Three test processes that share
    // a CI runner each use about a third, and a lowering by a quarter would free a twelfth.
    internal const double OwnSaturationShare = 0.5;

    // A probe needs room to show a gain. Above these the machine is already close to a limit.
    internal const double CpuHeadroomUtilization = 0.8;
    internal const double MemoryHeadroomLoad = 0.85;

    // A raise above the starting limit started with headroom. CPUs this busy mean the extra
    // tests used it up, and from here they only take CPU time from each other.
    internal const double ProbeCpuCeiling = 0.9;

    internal const double MemoryPressureLoad = 1.0;

    // Longer than OS scheduling jitter, shorter than a delay a timing-sensitive test would notice.
    internal static readonly TimeSpan QueueDelayLimit = TimeSpan.FromMilliseconds(100);

    // One saturated sample can be a burst (a JIT spike, a GC). Two in a row is sustained.
    internal const int SaturatedSamplesBeforeDecrease = 2;

    // Memory pressure risks swapping or an out-of-memory kill, so it halves the limit at once.
    // CPU saturation only slows tests down, so it takes a quarter, on trial.
    internal const double MemoryDecreaseFactor = 0.5;
    internal const double CpuDecreaseFactor = 0.75;

    // Large enough that its effect on throughput stands out from window-to-window noise.
    internal const double IncreaseFactor = 1.5;

    // A raise is kept when throughput rose by at least this share of it: a 50% raise must
    // bring 15% more completed tests per second. A lowering is kept when throughput fell by
    // less than this share of it: a 25% lowering may cost at most 7.5%. Measurement noise then
    // sends an undecided trial back to the limit it started from.
    internal const double MinimumGainShare = 0.3;

    // A lowering is kept only when this many windows in a row cost no throughput. One window
    // can hide a loss behind a burst of quick tests or a dip in other processes' load, and a
    // lowering that is kept by mistake stays for at least InitialRecoveryHold.
    internal const int WindowsBeforeKeepingLowering = 2;

    // Two windows in a row at one limit must agree this closely before a trial starts: the
    // gain a raise has to show. Windows further apart mean the tests are changing (a shared
    // fixture starting, a different kind of test coming up), and a verdict would be noise.
    internal const double SteadyThroughputTolerance = (IncreaseFactor - 1) * MinimumGainShare;

    internal static readonly TimeSpan MinimumWindow = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaximumWindow = TimeSpan.FromSeconds(30);

    // Fewer completed tests than this in a whole window is too few to compare throughput.
    internal const int MinimumWindowCompletions = 8;

    // A lower limit takes effect only as running tests finish, so wait before lowering again.
    internal static readonly TimeSpan PressureCooldown = TimeSpan.FromSeconds(3);

    // After a failed trial or memory pressure, how long before the next trial. Doubles each time.
    // A raise that fails is undone within a sample or two when it overloads the CPUs, so
    // another may follow soon. A lowering that fails costs throughput until its verdict, and
    // memory pressure risks the run, so those wait longer.
    internal static readonly TimeSpan InitialRaiseHold = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan InitialLowerHold = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan MemoryPressureHold = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan MaximumHold = TimeSpan.FromMinutes(2);

    // Failed raises stop doubling here, so a long run still notices within half a minute when
    // later tests can use more concurrency than earlier ones could.
    internal static readonly TimeSpan MaximumRaiseHold = TimeSpan.FromSeconds(30);

    // A lowering that was kept cost no throughput, so one idle window is no reason to undo it.
    // Suites that alternate between CPU-bound work and waiting would otherwise go down on
    // every busy window and back up on every idle one (#7889). The limit returns only after
    // the CPUs have gone this long without being saturated, and a trial of the way back
    // waits as long. The wait doubles, up to MaximumHold, each time the way back fails: a
    // return followed by another lowering, or a trial that is put back.
    internal static readonly TimeSpan InitialRecoveryHold = TimeSpan.FromSeconds(15);

    // After a change, tests admitted under the old limit are still running. Throughput reflects
    // the new limit only once about one test duration has passed.
    internal static readonly TimeSpan MaximumSettle = TimeSpan.FromSeconds(15);

    private readonly ParallelismLimits _limits;

    // Lowering for CPU saturation stops here. With no more tests running than there are
    // processors, this process is not what oversubscribes them, and going lower would only
    // leave processors unused or hand them to other processes.
    private readonly int _cpuSaturationFloor;

    private int _limit;
    private TimeSpan _clock;

    private bool _settling;
    private TimeSpan _settleRemaining;

    // Set while a raise or a lowering is waiting for its verdict.
    private AdaptiveLimitChange _trial;
    private int _limitBeforeTrial;
    private double _throughputBeforeTrial;

    // Throughput of the latest window, and the limit it was measured at: 0 when that window
    // could not be compared with another.
    private double _lastThroughput;
    private int _lastLimit;

    // The mean of the latest two windows when they agree, and the limit both were measured
    // at: 0 when they do not. A trial starts only from a steady measurement at the current limit.
    private double _steadyThroughput;
    private int _steadyLimit;

    // Samples in a row that a raise above the starting limit has left the CPUs busy.
    private int _probeBusySamples;

    // Windows in a row that the lowering on trial has cost no throughput.
    private int _loweringWindowsPassed;

    // Throughput before the first of a run of lowerings, and the limit it was measured at.
    // Every lowering is judged against it for as long as the limit stays below that one, so
    // neither several steps down nor a retry after a rejected step can each give a little
    // throughput away. It lapses once the limit is back where the run began.
    private double _throughputBeforeLowering;
    private int _limitBeforeLowering;

    // The limit divided by throughput: the average time a test holds a slot.
    private TimeSpan _averageSlotTime = MinimumWindow;

    // Raises and lowerings wait separately: a failed raise says nothing against lowering.
    private TimeSpan _raiseHold = InitialRaiseHold;
    private TimeSpan _raiseHoldUntil;
    private TimeSpan _lowerHold = InitialLowerHold;

    // Memory pressure has its own wait, so failed raises neither lengthen nor shorten it.
    private TimeSpan _memoryHold = MemoryPressureHold;
    private TimeSpan _lowerHoldUntil;

    // How long the CPUs must stay unsaturated before a kept lowering is undone, and how long
    // a trial of the way back waits.
    private TimeSpan _recoveryHold = InitialRecoveryHold;
    private TimeSpan _recoveryHoldUntil;
    private TimeSpan _lastSaturatedAt;

    // Whether a kept lowering is in effect, and whether the limit came back up from one.
    private bool _keepingLowering;
    private bool _recoveredFromKeptLowering;

    // While pressure is recent, the limit stays below the one that caused it.
    private int _pressureCap = int.MaxValue;
    private TimeSpan _pressureCapUntil;
    private TimeSpan _pressureCooldownUntil;
    private int _saturatedSamples;

    private TimeSpan _windowElapsed;
    private long _windowCompleted;
    private double _windowCpuSeconds;
    private double _windowMaxMemoryLoad;
    private TimeSpan _windowMaxQueueDelay;
    private int _windowSamples;
    private int _windowLimitReachedSamples;
    private int _windowCpuStalledSamples;

    public AdaptiveParallelismPolicy(ParallelismLimits limits, int processorCount)
    {
        _limits = limits;
        _limit = limits.Initial;
        _cpuSaturationFloor = Math.Max(limits.Minimum, Math.Min(processorCount, limits.Initial));
    }

    public int Limit => _limit;

    /// <summary>
    /// Whether a change is being measured, so no other limit should change meanwhile.
    /// </summary>
    public bool IsBusy => _trial != AdaptiveLimitChange.None || _settling;

    /// <summary>
    /// Why the latest measurement window did not end in a raise.
    /// </summary>
    public AdaptiveRaiseBlocker RaiseBlocker { get; private set; }

    /// <summary>
    /// Whether the latest sample found the CPUs saturated and held the limit all the same,
    /// because this process uses too small a share of them to be the cause.
    /// </summary>
    public bool HeldForOutsideLoad { get; private set; }

    public AdaptiveDecision OnSample(AdaptiveSample sample)
    {
        _clock += sample.Elapsed;

        if (TryRelievePressure(sample) is { } relieved)
        {
            return relieved;
        }

        // Before the settling check on purpose: the samples right after a raise, while the
        // extra tests start, are the ones that show what it does to the CPUs.
        if (TryAbortProbe(sample) is { } aborted)
        {
            return aborted;
        }

        if (_settling)
        {
            _settleRemaining -= sample.Elapsed;
            if (_settleRemaining <= TimeSpan.Zero)
            {
                _settling = false;
                ResetWindow();
            }

            return NoChange();
        }

        Accumulate(sample);

        if (!IsWindowComplete())
        {
            return NoChange();
        }

        var throughput = _windowCompleted / _windowElapsed.TotalSeconds;

        // Throughput is comparable between windows only when the limit, not a shortage of
        // tests ready to run, decided how many ran.
        var limitReached = _windowLimitReachedSamples * 2 >= _windowSamples;
        var measurable = _windowCompleted >= MinimumWindowCompletions && limitReached;

        var cpuUtilization = _windowCpuSeconds / _windowElapsed.TotalSeconds;
        var cpuStalled = _windowCpuStalledSamples * 4 >= _windowSamples;

        var hasMemoryHeadroom = _windowMaxMemoryLoad < MemoryHeadroomLoad;
        var hasCpuHeadroom = cpuUtilization < CpuHeadroomUtilization
            && _windowMaxQueueDelay < QueueDelayLimit
            && !cpuStalled;

        ResetWindow();

        if (measurable)
        {
            _averageSlotTime = TimeSpan.FromSeconds(_limit / throughput);
        }

        var lowerPending = false;

        if (_trial != AdaptiveLimitChange.None)
        {
            var raised = _limit > _limitBeforeTrial;

            // Negative for a lowering, so the same formula allows it a small loss.
            var change = (double) _limit / _limitBeforeTrial - 1;
            var requiredThroughput = raised
                ? _throughputBeforeTrial * (1 + change * MinimumGainShare)
                : _throughputBeforeLowering * (1 - (1 - CpuDecreaseFactor) * MinimumGainShare);

            // More completed tests do not justify a raise above the starting limit that
            // leaves the CPUs busy: the tests may have changed between the two windows, and
            // the busy CPUs are the cost that is certain.
            var overloaded = raised
                && _limit > _limits.Initial
                && (cpuUtilization >= ProbeCpuCeiling || cpuStalled);

            var failed = !measurable || throughput < requiredThroughput || overloaded;

            // The trial goes on until enough windows agree. A window that shows a loss ends it.
            lowerPending = !raised && !failed && ++_loweringWindowsPassed < WindowsBeforeKeepingLowering;

            if (!lowerPending)
            {
                _trial = AdaptiveLimitChange.None;
            }

            if (failed)
            {
                if (raised)
                {
                    HoldRaises();

                    if (_keepingLowering && _limitBeforeTrial < _limits.Initial)
                    {
                        // More tests did no better than the lower limit that is being kept.
                        _recoveryHold = Double(_recoveryHold);
                        _recoveryHoldUntil = _clock + _recoveryHold;
                    }

                    return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeReverted);
                }

                _lowerHoldUntil = _clock + _lowerHold;
                _lowerHold = Double(_lowerHold);
                _recoveryHold = InitialRecoveryHold;
                EndLoweringRunAt(_limitBeforeTrial);
                return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.LowerReverted);
            }

            if (lowerPending)
            {
                // Nothing is decided yet: the verdict waits for the next window.
            }
            else if (raised)
            {
                _raiseHold = InitialRaiseHold;
                _memoryHold = MemoryPressureHold;
                _recoveryHold = InitialRecoveryHold;
                EndLoweringRunAt(_limit);
            }
            else if (_limitBeforeTrial > _limits.Initial)
            {
                // Fewer tests did as well above the starting limit, so the raise that led
                // there was a mistake, and the next one waits like any failed raise.
                _lowerHold = InitialLowerHold;
                HoldRaises();
            }
            else
            {
                // Fewer tests did as well, so trying more again straight away would only
                // undo it. The wait does not grow: nothing failed.
                _lowerHold = InitialLowerHold;
                HoldRaisesUntil(_clock + _raiseHold);
                KeepLowering();
            }
        }

        var steady = measurable
            && _lastLimit == _limit
            && Math.Abs(throughput - _lastThroughput) <= Math.Max(throughput, _lastThroughput) * SteadyThroughputTolerance;

        _steadyThroughput = steady ? (throughput + _lastThroughput) / 2 : 0;
        _steadyLimit = steady ? _limit : 0;
        _lastThroughput = throughput;
        _lastLimit = measurable ? _limit : 0;

        if (lowerPending)
        {
            return NoChange();
        }

        if (sample.TrialsBlocked)
        {
            return NoRaise(AdaptiveRaiseBlocker.LimiterTrial);
        }

        if (!hasMemoryHeadroom)
        {
            return NoRaise(AdaptiveRaiseBlocker.MemoryBusy);
        }

        var ceiling = _clock < _pressureCapUntil
            ? Math.Min(_limits.Maximum, _pressureCap)
            : _limits.Maximum;

        if (_limit >= ceiling)
        {
            return NoRaise(_limit >= _limits.Maximum ? AdaptiveRaiseBlocker.AtMaximum : AdaptiveRaiseBlocker.WaitingAfterFailedRaise);
        }

        var higher = Math.Min(ceiling, Math.Max(_limit + 1, (int) Math.Ceiling(_limit * IncreaseFactor)));

        if (_limit < _limits.Initial)
        {
            // The lowering has already shown what fewer tests cost. Headroom undoes it only
            // once the CPUs have stayed unsaturated for a while, and a trial only after as long.
            if (_keepingLowering
                && (hasCpuHeadroom ? _clock - _lastSaturatedAt < _recoveryHold : _clock < _recoveryHoldUntil))
            {
                return NoRaise(AdaptiveRaiseBlocker.KeepingLowerLimit);
            }

            higher = Math.Min(higher, _limits.Initial);

            if (hasCpuHeadroom)
            {
                _recoveredFromKeptLowering |= _keepingLowering;
                EndLoweringRunAt(higher);
                return ChangeLimit(higher, AdaptiveLimitChange.Recovery);
            }

            // Busy CPUs are no reason to stay below the starting limit when the tests have
            // changed, or other processes are what keeps the CPUs busy. Without headroom the
            // way back is a trial like any other.
        }
        else if (!hasCpuHeadroom)
        {
            return NoRaise(AdaptiveRaiseBlocker.CpuBusy);
        }

        if (_steadyLimit != _limit)
        {
            return NoRaise(measurable
                ? AdaptiveRaiseBlocker.ThroughputNotSteady
                : limitReached ? AdaptiveRaiseBlocker.TooFewTests : AdaptiveRaiseBlocker.LimitNotReached);
        }

        if (_clock < _raiseHoldUntil)
        {
            return NoRaise(AdaptiveRaiseBlocker.WaitingAfterFailedRaise);
        }

        return StartTrial(higher, AdaptiveLimitChange.Probe, _steadyThroughput);
    }

    /// <summary>
    /// Drops the measurements in progress because the number of tests the session runs at
    /// once changed for a reason other than this policy's own decision: this process's part
    /// of a budget it shares with other test processes. Throughput before and after was
    /// measured under two different limits, so a trial's limit goes back. Nothing was learned,
    /// so the next trial does not wait longer.
    /// </summary>
    /// <param name="elapsed">Time since the previous sample, which this call stands in for.</param>
    public AdaptiveDecision Abandon(TimeSpan elapsed)
    {
        _clock += elapsed;

        ResetWindow();
        _lastThroughput = 0;
        _lastLimit = 0;
        _steadyThroughput = 0;
        _steadyLimit = 0;
        _saturatedSamples = 0;
        _probeBusySamples = 0;
        _loweringWindowsPassed = 0;

        // The next lowering is judged against a fresh measurement.
        _throughputBeforeLowering = 0;

        if (_trial == AdaptiveLimitChange.None)
        {
            return NoChange();
        }

        _trial = AdaptiveLimitChange.None;
        return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.TrialAbandoned);
    }

    // The wait doubles when the last kept lowering was followed by a return to a higher
    // limit: the suite is going back and forth.
    private void KeepLowering()
    {
        if (_recoveredFromKeptLowering)
        {
            _recoveryHold = Double(_recoveryHold);
        }

        _recoveredFromKeptLowering = false;
        _keepingLowering = true;
        _recoveryHoldUntil = _clock + _recoveryHold;
    }

    private AdaptiveDecision NoRaise(AdaptiveRaiseBlocker blocker)
    {
        RaiseBlocker = blocker;
        return NoChange();
    }

    private AdaptiveDecision StartTrial(int limit, AdaptiveLimitChange change, double throughput)
    {
        // A raise on trial leaves the run of lowerings open: if it is put back, the limit is
        // still below where the run began.
        if (limit < _limit && _throughputBeforeLowering <= 0)
        {
            _throughputBeforeLowering = throughput;
            _limitBeforeLowering = _limit;
        }

        _trial = change;
        _probeBusySamples = 0;
        _loweringWindowsPassed = 0;
        _limitBeforeTrial = _limit;
        _throughputBeforeTrial = throughput;
        return ChangeLimit(limit, change);
    }

    private AdaptiveDecision? TryRelievePressure(AdaptiveSample sample)
    {
        // Either the CPUs are all busy while work queues for a thread, or the operating
        // system says outright that tasks are waiting for a CPU. Above the starting limit busy
        // CPUs are enough: the limit is there on the strength of one trial, the thread pool
        // grows to keep its queue short, and only Linux reports waiting tasks.
        var saturated = sample.CpuStalled
            || (sample.CpuUtilization >= SaturatedCpuUtilization
                && (sample.QueueDelay >= QueueDelayLimit || _limit > _limits.Initial));

        // Other processes' load is no reason to go below the starting limit. Above it the
        // limit has to prove itself, so saturation from any source still sends it back.
        HeldForOutsideLoad = saturated
            && _limit <= _limits.Initial
            && sample.ProcessCpuUtilization < OwnSaturationShare;
        saturated &= !HeldForOutsideLoad;

        _saturatedSamples = saturated ? _saturatedSamples + 1 : 0;

        if (saturated)
        {
            _lastSaturatedAt = _clock;
        }

        if (_limit <= _limits.Minimum || _clock < _pressureCooldownUntil)
        {
            return null;
        }

        if (sample.MemoryLoad >= MemoryPressureLoad)
        {
            return LowerForMemoryPressure();
        }

        // A lowering for CPU saturation is a trial, so it needs a steady throughput
        // measurement at this limit to be judged against, and no other trial in progress.
        if (_saturatedSamples >= SaturatedSamplesBeforeDecrease
            && _limit > _cpuSaturationFloor
            && _trial == AdaptiveLimitChange.None
            && !_settling
            && !sample.TrialsBlocked
            && _steadyLimit == _limit
            && _clock >= _lowerHoldUntil)
        {
            _saturatedSamples = 0;

            // From above the starting limit, one step goes no further down than back to it.
            var floor = _limit > _limits.Initial ? Math.Max(_cpuSaturationFloor, _limits.Initial) : _cpuSaturationFloor;
            return StartTrial(Math.Max(floor, LowerBy(CpuDecreaseFactor)), AdaptiveLimitChange.CpuSaturation, _steadyThroughput);
        }

        return null;
    }

    /// <summary>
    /// Undoes a raise above the starting limit once the CPUs have been busy for two samples in
    /// a row. Its verdict is a test duration and a window away, and until then every running
    /// test pays for the extra ones.
    /// </summary>
    private AdaptiveDecision? TryAbortProbe(AdaptiveSample sample)
    {
        // A raise from below the starting limit stops at it, so a limit above it here was
        // raised from the starting limit or higher, and undoing it never goes below.
        if (_trial != AdaptiveLimitChange.Probe || _limit <= _limits.Initial)
        {
            return null;
        }

        var busy = sample.CpuStalled || sample.CpuUtilization >= ProbeCpuCeiling;
        _probeBusySamples = busy ? _probeBusySamples + 1 : 0;

        if (_probeBusySamples < SaturatedSamplesBeforeDecrease)
        {
            return null;
        }

        _trial = AdaptiveLimitChange.None;
        HoldRaises();
        return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeAborted);
    }

    private int LowerBy(double factor) => Math.Max(_limits.Minimum, Math.Min(_limit - 1, (int) (_limit * factor)));

    private AdaptiveDecision LowerForMemoryPressure()
    {
        var lowered = LowerBy(MemoryDecreaseFactor);

        // Halfway back is the highest the limit may return to while the pressure is recent, so
        // repeated pressure closes in on a limit the machine can hold.
        _pressureCap = Math.Max(lowered, (_limit + lowered) / 2);
        _pressureCapUntil = _clock + _memoryHold;
        _pressureCooldownUntil = _clock + PressureCooldown;
        _saturatedSamples = 0;
        _trial = AdaptiveLimitChange.None;
        _throughputBeforeLowering = 0;
        _keepingLowering = false;
        HoldRaisesUntil(_pressureCapUntil);
        _memoryHold = Double(_memoryHold);

        return ChangeLimit(lowered, AdaptiveLimitChange.MemoryPressure);
    }

    // The run of lowerings is over once the limit is back at, or above, where it began.
    private void EndLoweringRunAt(int limit)
    {
        if (limit >= _limitBeforeLowering)
        {
            _throughputBeforeLowering = 0;
        }
    }

    // Failed raises, kept lowerings and memory pressure each make raises wait. A shorter wait
    // never cuts a longer one short.
    private void HoldRaisesUntil(TimeSpan until) => _raiseHoldUntil = until > _raiseHoldUntil ? until : _raiseHoldUntil;

    private void HoldRaises()
    {
        HoldRaisesUntil(_clock + _raiseHold);
        _raiseHold = TimeSpan.FromTicks(Math.Min(_raiseHold.Ticks * 2, MaximumRaiseHold.Ticks));
    }

    private static TimeSpan Double(TimeSpan hold) => TimeSpan.FromTicks(Math.Min(hold.Ticks * 2, MaximumHold.Ticks));

    private AdaptiveDecision ChangeLimit(int limit, AdaptiveLimitChange change)
    {
        _limit = limit;
        RaiseBlocker = AdaptiveRaiseBlocker.None;
        _lastLimit = 0;
        _steadyLimit = 0;
        _settling = true;
        _settleRemaining = TimeSpan.FromTicks(Math.Min(Math.Max(_averageSlotTime.Ticks, MinimumWindow.Ticks), MaximumSettle.Ticks));
        return new AdaptiveDecision(limit, change);
    }

    private AdaptiveDecision NoChange() => new(_limit, AdaptiveLimitChange.None);

    private void Accumulate(AdaptiveSample sample)
    {
        _windowElapsed += sample.Elapsed;
        _windowCompleted += sample.CompletedTests;
        _windowCpuSeconds += sample.CpuUtilization * sample.Elapsed.TotalSeconds;
        _windowMaxMemoryLoad = Math.Max(_windowMaxMemoryLoad, sample.MemoryLoad);
        _windowMaxQueueDelay = sample.QueueDelay > _windowMaxQueueDelay ? sample.QueueDelay : _windowMaxQueueDelay;
        _windowSamples++;

        if (sample.LimitReached)
        {
            _windowLimitReachedSamples++;
        }

        if (sample.CpuStalled)
        {
            _windowCpuStalledSamples++;
        }
    }

    // Long enough to average over at least two tests per slot, so a mix of short and long
    // tests does not read as a change in throughput. Tests too long for that close the window
    // at the maximum instead.
    private bool IsWindowComplete()
        => _windowElapsed >= MaximumWindow
           || (_windowElapsed >= MinimumWindow && _windowCompleted >= Math.Max(MinimumWindowCompletions, _limit * 2L));

    private void ResetWindow()
    {
        _windowElapsed = TimeSpan.Zero;
        _windowCompleted = 0;
        _windowCpuSeconds = 0;
        _windowMaxMemoryLoad = 0;
        _windowMaxQueueDelay = TimeSpan.Zero;
        _windowSamples = 0;
        _windowLimitReachedSamples = 0;
        _windowCpuStalledSamples = 0;
    }
}
