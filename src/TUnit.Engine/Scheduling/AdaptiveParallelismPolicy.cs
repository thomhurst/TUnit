using System.Diagnostics;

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
/// <param name="LimitReached">Whether every slot of the limit was in use while more tests could have started: the limit, and nothing else, held them back.</param>
/// <param name="TrialsBlocked">Whether another limit is on trial, so this limit must not start one or come back up: each would change the throughput the other is measured by.</param>
/// <param name="FailedTests">How many of <paramref name="CompletedTests"/> failed, when the limit counts them.</param>
/// <param name="OwnCores">How many processors' worth of CPU time this process and its child processes used.</param>
/// <param name="PressureElsewhere">Whether saturated CPUs are another limit's to relieve, because most of the running tests are inside it.</param>
/// <param name="OwnCoresChangedBasis">Whether <paramref name="OwnCores"/> started or stopped including child processes with this sample, so it cannot be compared with the samples before it.</param>
/// <param name="OverLimit">Whether more tests are running than the limit admits: a lowered limit takes effect only as the tests that were already running finish.</param>
/// <param name="BudgetMembers">How many test processes share the budget that this limit's start is a part of, this one included. 0 or 1 when it shares none.</param>
/// <param name="ProcessShareCountsChildProcesses">Whether <paramref name="ProcessCpuUtilization"/> includes the child processes, or they cannot be read on this machine at all. False while they have not been read yet, when the figure may leave out most of this process's load.</param>
/// <param name="ActiveSlots">How many tests currently hold a slot of this limit, or 0 when not reported.</param>
/// <param name="GcPauseRatio">Share of elapsed time spent paused in garbage collection, 0 to 1.</param>
/// <param name="LatencyRatio">Normalized per-method slot latency relative to baseline (1.0 = steady, >1.35 = queueing), or 0 when unmeasured.</param>
/// <param name="HookWaitShare">Share of completed test slot time spent waiting inside [Before(Test)] hooks, 0 to 1.</param>
/// <param name="ContentionFailedTests">How many of <paramref name="FailedTests"/> look like timeouts or transient resource-contention failures.</param>
/// <param name="CollectiveBudgetCpuShare">Share of CPU capacity used collectively by all sibling test processes sharing a parallel budget, 0 to 1.</param>
/// <param name="LatencyRatioSamples">Number of completed tests contributing to <paramref name="LatencyRatio"/>, or 0 to treat a non-zero ratio as weight 1.</param>
/// <param name="RejectOnlyLatencyRatio">Latency relative to baseline measured only in part (a shared [Before(Test)] hook, or a calibrated saved-profile duration), or 0 when unmeasured. It can show that a raise inflated latency but never confirms that a raise scaled.</param>
/// <param name="RejectOnlyLatencyRatioSamples">Number of completed tests contributing to <paramref name="RejectOnlyLatencyRatio"/>, or 0 to treat a non-zero ratio as weight 1.</param>
internal readonly record struct AdaptiveSample(
    TimeSpan Elapsed,
    double CpuUtilization,
    double ProcessCpuUtilization,
    double MemoryLoad,
    TimeSpan QueueDelay,
    long CompletedTests,
    bool LimitReached,
    bool CpuStalled = false,
    bool TrialsBlocked = false,
    long FailedTests = 0,
    double OwnCores = 0,
    bool PressureElsewhere = false,
    bool OverLimit = false,
    bool OwnCoresChangedBasis = false,
    int BudgetMembers = 0,
    bool ProcessShareCountsChildProcesses = true,
    int ActiveSlots = 0,
    double GcPauseRatio = 0,
    double LatencyRatio = 0,
    double HookWaitShare = 0,
    long ContentionFailedTests = 0,
    double CollectiveBudgetCpuShare = 0,
    long SlotTicks = 0,
    long HookTicks = 0,
    long CurrentEpochCompletions = -1,
    int SharedCeiling = int.MaxValue,
    int LatencyRatioSamples = 0,
    double RejectOnlyLatencyRatio = 0,
    int RejectOnlyLatencyRatioSamples = 0,
    int MemoryCeiling = int.MaxValue);

// Values count up from 0 with no gaps: they index arrays that count changes by kind.
internal enum AdaptiveLimitChange
{
    None,

    /// <summary>Raised to find out whether more concurrent tests complete more tests per second.</summary>
    Probe,

    /// <summary>Raised on a pooled baseline while throughput varied and CPUs had spare capacity.</summary>
    NoisyProbe,

    /// <summary>The last probe did not raise throughput enough, so its raise was undone.</summary>
    ProbeReverted,

    /// <summary>The last probe left the CPUs busy, so its raise was undone without waiting for a verdict.</summary>
    ProbeAborted,

    /// <summary>Tests started failing after the last probe, so its raise was undone, and the limit stays at or below this.</summary>
    ProbeRevertedForFailures,

    /// <summary>Raised back toward the starting limit after pressure eased.</summary>
    Recovery,

    /// <summary>Lowered because the machine or container is nearly out of memory.</summary>
    MemoryPressure,

    /// <summary>Lowered to find out whether fewer concurrent tests relieve saturated CPUs at no cost in throughput.</summary>
    CpuSaturation,

    /// <summary>The last lowering for CPU saturation cost throughput, so it was undone.</summary>
    LowerReverted,

    /// <summary>The lower limit left CPU capacity unused during a trial of slow tests.</summary>
    LowerRevertedForCpuTime,

    /// <summary>The throughput trial lost its queued demand or comparable completion window.</summary>
    LowerLostMeasurement,

    /// <summary>The sparse-work CPU baseline no longer describes the measured tests or processes.</summary>
    LowerCpuMeasurementChanged,

    /// <summary>
    /// The tests that were running outlasted the measurement of the last lowering, so nothing
    /// was learned and it was undone.
    /// </summary>
    LowerNotJudged,

    /// <summary>
    /// The number of tests the session runs at once changed for another reason while a trial
    /// was being measured (this process's part of a shared budget), so the trial was dropped.
    /// </summary>
    TrialAbandoned,

    /// <summary>
    /// Raised from this process's part of a shared budget toward the starting limit: tests
    /// waited for the limit, and the busy CPUs were not the doing of the budget's members.
    /// </summary>
    PartOutgrown,

    /// <summary>Raised from observed CPU/memory headroom and low per-slot CPU utilization without waiting for steady throughput windows.</summary>
    PhysicsProbe,

    /// <summary>Lowered because GC pause overhead indicated allocation/heap contention while CPUs were busy.</summary>
    GcContention,

    /// <summary>Lowered after timeout or transient resource-contention failures.</summary>
    ContentionFailureBackoff,

    /// <summary>Raised back promptly from a kept CPU lowering because CPUs went idle while tests waited for slots.</summary>
    IdleRecovery,

    /// <summary>Capped smoothly to this process's share of a collectively CPU-saturated runner.</summary>
    SharedBudgetCap,

    /// <summary>Too little memory left to fill the unused slots.</summary>
    ProjectedMemoryCap,

    /// <summary>The last probe drove machine or container CPUs into sustained saturation, so its raise was undone.</summary>
    ProbeAbortedForExternalCpu,
}

internal readonly record struct AdaptiveDecision(int Limit, AdaptiveLimitChange Change);

/// <summary>
/// How much of a run trials that were put back have taken up, counted across every limit of
/// the run: the session-wide one and each [ParallelLimiter]. Only one limit is on trial at a
/// time, but trials of different limits add up, so they are held to one allowance together.
/// </summary>
/// <remarks>
/// It decides whether a raise may be tried, and no more than that. A trial in progress runs
/// to its verdict, a lowering for saturated CPUs is never held back by it, and the first
/// raise of a run is always allowed, so a short run can spend
/// a larger share than <see cref="AdaptiveParallelismPolicy.ExplorationShare"/> on it.
/// Not thread-safe: every policy of a run is driven from one thread.
/// </remarks>
internal sealed class AdaptiveExplorationBudget
{
    private TimeSpan _elapsed;
    private TimeSpan _putBack;

    /// <param name="elapsed">Time since the previous sample of the run.</param>
    public void Advance(TimeSpan elapsed) => _elapsed += elapsed;

    /// <param name="trial">How long a trial that was put back lasted.</param>
    public void AddPutBack(TimeSpan trial) => _putBack += trial;

    /// <param name="trial">How long a trial that was put back lasted.</param>
    /// <param name="weight">Cost weight in [0, 1] reflecting how much throughput or risk the reverted trial incurred.</param>
    public void AddPutBack(TimeSpan trial, double weight)
        => _putBack += TimeSpan.FromTicks((long) (trial.Ticks * Math.Clamp(weight, 0, 1)));

    /// <summary>
    /// Whether trials that were put back have taken more than their share of the run so far,
    /// so no new trial should start.
    /// </summary>
    public bool IsSpent => _putBack.Ticks > _elapsed.Ticks * AdaptiveParallelismPolicy.ExplorationShare;
}

/// <summary>
/// Why the latest measurement window did not end in a raise.
/// </summary>
// Values count up from 0 with no gaps: they index arrays that add up time by reason.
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

    /// <summary>Another limit is being tried, and two trials at once cannot be told apart.</summary>
    LimiterTrial,

    /// <summary>Tests failed after an earlier raise, so the limit stays at or below where it was before it.</summary>
    PinnedAfterFailures,

    /// <summary>Trials that were put back, raises or lowerings of any limit, have used up their share of the run so far.</summary>
    ExplorationBudget,

    /// <summary>Tests spent a large share of slot time waiting inside [Before(Test)] hooks.</summary>
    HookWait,

    /// <summary>Raising the limit inflated per-test latency, indicating queueing on a downstream resource.</summary>
    LatencyInflation,

    /// <summary>Garbage collection pause overhead was high.</summary>
    GcPressure,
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
/// gain to whichever trial is running. So a raise normally starts after two windows in a row agree
/// on throughput, and a raise above the starting limit is also held to what it does to the
/// CPUs: it is undone as soon as they are busy, without waiting for the verdict. At the
/// starting session limit, persistent idle capacity and queued work can earn one trial
/// against pooled throughput when individual windows disagree.
/// </para>
/// <para>
/// There are two exceptions. Memory pressure lowers the limit at once, because swapping or an
/// out-of-memory kill costs far more than a trial. And the starting limit needs no proof: the
/// policy returns to it once the machine has headroom again.
/// </para>
/// <para>
/// One policy decides one limit: the session-wide one, or that of a [ParallelLimiter]. The
/// rules are the same for both, so both behave alike. A limit is never lowered below where it
/// started without a reason to: saturated CPUs that are its own tests' doing, or memory
/// pressure. Throughput alone never takes it down, because a suite with a mix of quick and
/// slow tests can look as fast with fewer of them for a few seconds and be a third slower over
/// the run (#7915).
/// </para>
/// <para>
/// Tests that take many seconds finish too rarely for throughput to be compared. A lowering
/// for saturated CPUs is then judged by the CPU time this process and its child processes
/// use: when that does not fall, no capacity was left idle, so nothing was lost by running
/// fewer tests. A raise always needs a measured gain in throughput.
/// </para>
/// <para>
/// Trials that are put back cost time at a limit that did not help. While they add up to more
/// than <see cref="ExplorationShare"/> of the run so far, no raise is tried, which keeps a
/// run of failed trials from costing much against a fixed limit. A lowering for saturated
/// CPUs still starts: it has its own wait after one that was put back.
/// </para>
/// <para>
/// A limit that starts below the starting one, at this process's part of a budget it shares
/// with other test processes, is there to keep the members from oversubscribing the CPUs
/// between them. It returns to the starting limit without a trial when the CPUs have
/// headroom, and also when they are busy with load that is not the members' own: the same
/// reasoning that holds a limit under other processes' load.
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

    // CPUs less busy than this are idle: there is room for more tests that use them.
    internal const double IdleCpuUtilization = 0.5;

    // A kept lowering is undone after this share of its wait when it has started to cost
    // throughput while the CPUs are idle and tests wait for the limit. The lowering was to
    // relieve saturated CPUs, and now they are unused with tests held back: slow tests that
    // mostly wait fill the few slots, and every second at the lower limit is lost (#7915).
    // A share of the wait, so a suite that goes back and forth still waits longer each time.
    internal const double IdleRecoveryHoldShare = 0.25;

    internal const double MemoryPressureLoad = 1.0;

    // Longer than OS scheduling jitter, shorter than a delay a timing-sensitive test would notice.
    internal static readonly TimeSpan QueueDelayLimit = TimeSpan.FromMilliseconds(100);

    // A delayed sample can span the whole window. Require a second reading as well.
    private const int MinimumPressureSamples = 2;
    private const int PhysicsProbeAbortSamples = 4;
    private const int ExternalProbeAbortSamples = 8;
    private const int MinimumBaselineCompletions = 4;
    private const int WindowsBeforeLiftingKnee = 3;

    // A reverted probe counts at half cost only when its throughput stayed this close to the
    // pre-probe baseline (#8003).
    private const double BenignRevertThroughputShare = 0.95;
    private static readonly TimeSpan MinimumCpuSaturationDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MinimumGcContentionDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PhysicsProbeHold = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PhysicsProbeMinBaselineWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PhysicsProbeVerifyWindow = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PhysicsProbeSmoothThroughputWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PhysicsProbeThroughputWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaximumPhysicsProbeWait = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan IdleEscapeDuration = TimeSpan.FromMilliseconds(1500);

    // Physics guardrails: GC pause overhead, hook wait domination, and latency inflation.
    // Calibrated against 1.91.2 field measurements (#7915): normal background GC on allocating
    // suites reaches 8-13% over 10s, so headroom holds at 15% and contention lowers at 20%.
    internal const double GcContentionPauseRatio = 0.20;
    internal const double GcHeadroomPauseRatio = 0.15;
    internal const double HookWaitBlockerShare = 0.45;
    internal const double PhysicsHeadroomCpuUtilization = 0.72;
    internal const double ExternalProbeCpuJump = 0.15;
    internal const double ExternalProbingOwnShareCeiling = 0.25;
    internal const double ExternalProbingMachineCpuCeiling = 0.88;
    internal const double MultiCorePerSlotThreshold = 1.15;
    internal const double OwnOversubscriptionShare = 0.80;
    internal const double PhysicsProbeStepFactor = 0.25;
    internal const double PhysicsProbeStrongStepFactor = 0.50;
    internal const double ContentionFailureBackoffFactor = 0.7;

    // Memory pressure risks swapping or an out-of-memory kill, so it halves the limit at once.
    // CPU saturation only slows tests down, so it takes a quarter, on trial.
    internal const double MemoryDecreaseFactor = 0.5;
    internal const double CpuDecreaseFactor = 0.75;

    // Large enough that its effect on throughput stands out from window-to-window noise.
    internal const double IncreaseFactor = 1.5;

    // After a raise that brought at least StrongGainShare of itself, the next one doubles:
    // tests that scale this well are far from the limit that suits them, and reaching it in
    // steps of a half takes a long run (#7915).
    internal const double StrongIncreaseFactor = 2;
    internal const double StrongGainShare = 0.7;

    // No raise is tried while trials that were put back add up to more than this share of
    // the run so far. A lowering for saturated CPUs is not held back by it. A trial holds the limit where it did not help for its whole length,
    // and a lowering that is put back ran a quarter fewer tests meanwhile. Short trials stay
    // under the share through their waits alone. It is what holds back a suite of slow
    // tests, where one trial takes most of a minute.
    // A threshold for starting a trial, not a cap on the time spent: a trial in progress
    // runs to its verdict, and the first trial of a run is always allowed.
    internal const double ExplorationShare = 0.1;

    // A raise is kept when throughput rose by at least this share of it: a 50% raise must
    // bring 15% more completed tests per second. A lowering is kept when throughput fell by
    // less than this share of it: a 25% lowering may cost at most 7.5%. Measurement noise then
    // sends an undecided trial back to the limit it started from.
    internal const double MinimumGainShare = 0.3;

    // A CPU-time trial needs this many windows in a row with enough CPU use. One window
    // can hide a loss behind a burst of quick tests or a dip in other processes' load, and a
    // lowering that is kept by mistake stays for at least InitialRecoveryHold.
    internal const int WindowsBeforeKeepingLowering = 2;

    // A single pair of fast or slow windows can recur in an unchanged bursty workload.
    private const int WindowsBeforeRetryingReduction = 3;

    // Two windows in a row at one limit must agree this closely before a trial starts: the
    // gain a raise has to show. Windows further apart mean the tests are changing (a shared
    // fixture starting, a different kind of test coming up), and a verdict would be noise.
    internal const double SteadyThroughputTolerance = (IncreaseFactor - 1) * MinimumGainShare;

    private static readonly TimeSpan NoisyBaselineMinimum = TimeSpan.FromSeconds(6);
    internal static readonly TimeSpan MinimumWindow = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaximumWindow = TimeSpan.FromSeconds(30);

    // Fewer completed tests than this in a whole window is too few to compare throughput.
    internal const int MinimumWindowCompletions = 8;

    // How long the CPU time of this process and its child processes is averaged over when a
    // lowering has to be judged by it. Long enough to cover a few garbage collections and
    // the start of a child process, short enough to act within a group of slow tests.
    internal static readonly TimeSpan WorkWindow = TimeSpan.FromSeconds(5);

    // No lowering for saturated CPUs this early in the run: while the first tests start, the
    // runtime compiles them and fixtures come up, which saturates the CPUs whatever the limit.
    // Memory pressure is not held back.
    internal static readonly TimeSpan StartupLowerHold = TimeSpan.FromSeconds(10);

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
    private readonly int _processorCount;
    private readonly bool _relievesMemoryPressure;
    private readonly bool _judgesLoweringByCpuTime;
    private readonly bool _oneTestPerProcessorIsEnough;

    // Lowering for CPU saturation stops here for single-threaded tests. Multi-core tests
    // (each burning > 1.15 cores) or GC-contended suites can still run a verified trial lower.
    private readonly int _cpuSaturationFloor;

    private int _limit;
    private TimeSpan _clock;

    private bool _settling;
    private TimeSpan _settleRemaining;

    // Set while a raise or a lowering is waiting for its verdict.
    private AdaptiveLimitChange _trial;
    private int _limitBeforeTrial;
    private double _baselineBeforeTrial;

    // Throughput of the latest window, and the limit it was measured at: 0 when that window
    // could not be compared with another.
    private double _lastThroughput;
    private int _lastLimit;
    private long _lastWindowCompleted;
    private TimeSpan _lastWindowDuration;
    private TimeSpan _pooledDuration;
    private double _pooledThroughput;

    // After a measured loss, try removing just one slot. A second loss holds the restored
    // limit until sustained relief or a different workload makes the verdict obsolete.
    private TimeSpan _retryRelief;
    private int _retryFloor;
    private int _rejectedFrom;
    private double _rejectedBaseline;
    private bool _rejectedByWork;

    // Signed count of consecutive completed windows on the same side of the rejected baseline.
    private int _shiftedWindows;
    private int _denseThroughputWindows;

    internal (double Baseline, TimeSpan BaselineDuration, double Observed, TimeSpan Duration) LastRejectedMeasurement { get; private set; }

    // The mean of the latest two windows when they agree, and the limit both were measured
    // at: 0 when they do not. The one noisy I/O trial uses its own pooled baseline.
    private double _steadyThroughput;
    private int _steadyLimit;

    // Samples in a row that a raise above the starting limit has left the CPUs busy.
    private int _probeBusySamples;
    private int _probeExternalBusySamples;
    private double _preProbeCpu;

    // CPU-time windows that retained enough work at the lower limit.
    private int _cpuWindowsPassed;

    // Throughput before the first of a run of lowerings, and the limit it was measured at.
    // Every lowering is judged against it for as long as the limit stays below that one, so
    // neither several steps down nor a retry after a rejected step can each give a little
    // throughput away. It lapses once the limit is back where the run began.
    private double _throughputBeforeLowering;
    private TimeSpan _throughputBaselineDuration;
    private int _limitBeforeLowering;
    private bool _inLoweringRun;

    // The limit divided by throughput: the average time a test holds a slot.
    private TimeSpan _averageSlotTime = MinimumWindow;

    // Raises and lowerings wait separately: a failed raise says nothing against lowering.
    private TimeSpan _raiseHold = InitialRaiseHold;
    private TimeSpan _raiseHoldUntil;
    private TimeSpan _lowerHold = InitialLowerHold;

    // Memory pressure has its own wait, so failed raises neither lengthen nor shorten it.
    private TimeSpan _memoryHold = MemoryPressureHold;
    private TimeSpan _lowerHoldUntil;

    // Whether tests failed in the windows a raise is compared with, and how many have failed
    // since it began. A raise followed by failures, where there were none, is put back.
    private bool _lastWindowHadFailures;
    private bool _steadyHadFailures;
    private bool _failuresBeforeTrial;
    private long _failuresDuringTrial;

    // The highest limit a raise may reach after one was followed by failing tests.
    private int _failureCeiling = int.MaxValue;
    private int _memoryCeiling = int.MaxValue;

    // Whether the last raise that was kept brought most of itself in throughput.
    private bool _strongGain;

    // When the trial in progress began, and what trials that were put back have taken of
    // the run, across every limit of it.
    private TimeSpan _trialStartedAt;
    private readonly AdaptiveExplorationBudget _explorationBudget;
    private readonly bool _ownsExplorationBudget;

    // CPU time this process and its child processes used, as processors' worth, over the
    // latest whole WorkWindow, and the limit it was measured at: 0 when there is none.
    private double _workCores;
    private int _workLimit;
    private TimeSpan _workElapsed;
    private bool _workWindowHadCompetingTrial;
    private double _workCoreSeconds;
    private long _workCompleted;
    private bool _sparseWorkWindow;
    private TimeSpan _lastWorkDuration;

    // Whether the lowering on trial is judged by CPU time instead of throughput, and the
    // CPU time before the first of a run of such lowerings.
    private bool _trialJudgedByWork;
    private double _workBeforeLowering;
    private TimeSpan _workBaselineDuration;

    // How long the CPUs must stay unsaturated before a kept lowering is undone, and how long
    // a trial of the way back waits.
    private TimeSpan _recoveryHold = InitialRecoveryHold;
    private TimeSpan _recoveryHoldUntil;
    private TimeSpan _lastSaturatedAt;

    // Whether a kept lowering is in effect, and whether the limit came back up from one.
    private bool _keepingLowering;
    private bool _recoveredFromKeptLowering;

    // Whether the limit is below the starting one because this process's part of a shared
    // budget put it there, and not because of anything this policy measured.
    private bool _belowStartForPart;

    // While pressure is recent, the limit stays below the one that caused it.
    private int _pressureCap = int.MaxValue;
    private TimeSpan _pressureCapUntil;
    private TimeSpan _pressureCooldownUntil;
    private int _saturatedSamples;
    private TimeSpan _idleDemandTime;
    private long _idleDemandCompletions;
    private int _idleDemandWindows;
    private TimeSpan _noisyTrialWindow;
    private bool _triedNoisyRaise;

    // Physics-based sizing & guardrails state.
    private bool _physicsTrial;
    private long _totalCompletions;
    private int _physicsProbeRequiredCompletions;
    private TimeSpan _observedTestDuration;
    private double _coresPerSlotEwma;
    private double _cpuEwma;
    private bool _hasCpuEwma;
    private double _workBeforeTrial;
    private TimeSpan _physicsHeadroomTime;
    private TimeSpan _idleEscapeTime;
    private int _idleEscapeBounces;
    private int _kneeLimit;
    private int _kneeReverts;
    private double _kneeThroughput;
    private int _kneeShiftedWindows;
    private TimeSpan _gcContentionDuration;
    private double _windowOwnCoreSeconds;
    private double _windowGcPauseSeconds;
    private double _windowLatencyRatioSum;
    private int _windowLatencyRatioSamples;
    private double _windowRejectOnlyLatencyRatioSum;
    private int _windowRejectOnlyLatencyRatioSamples;
    private double _windowHookWaitSum;
    private int _windowHookWaitSamples;
    private long _windowSlotTicks;
    private long _windowHookTicks;
    private int _windowActiveSlotSamples;
    private double _windowCollectiveCpuSeconds;

    private TimeSpan _windowElapsed;
    private long _windowCompleted;
    private long _windowEpochCompleted;
    private long _windowMaxSampleCompletions;
    private long _windowMaxEpochSampleCompletions;
    private int _windowCompletionSamples;
    private int _windowEpochCompletionSamples;
    private double _windowCpuSeconds;
    // Over the samples since the figure last started or stopped including child processes,
    // which can be fewer than the window's.
    private double _windowProcessCpuSeconds;
    private TimeSpan _windowProcessElapsed;

    // Whether any of those samples left the child processes out because they were not read.
    private bool _windowProcessShareIncomplete;
    private double _windowMaxMemoryLoad;
    private int _windowSamples;
    private int _windowLimitReachedSamples;
    private int _windowCpuStalledSamples;
    private int _windowQueueDelayedSamples;
    private bool _windowHadCompetingTrial;
    private long _windowFailed;

    /// <param name="limits">The limits to move between, and where to start.</param>
    /// <param name="processorCount">The number of processors this process may use.</param>
    /// <param name="relievesMemoryPressure">
    /// Whether this limit comes down at once under memory pressure. Only the session-wide
    /// limit does: it covers every test, so it is the one that frees memory.
    /// </param>
    /// <param name="startupLowerHold">How long no lowering for saturated CPUs starts. <see cref="StartupLowerHold"/> unless given.</param>
    /// <param name="explorationBudget">
    /// The allowance for trials that are put back, shared by every limit of the run. Whoever
    /// shares it advances it once per sample. A policy without one keeps its own.
    /// </param>
    /// <param name="judgesLoweringByCpuTime">
    /// Whether a lowering may be judged by the CPU time of the process when too few tests
    /// finish to compare throughput. True for the session-wide limit, which admits every
    /// test, so the process's CPU time is its tests'. False for a [ParallelLimiter]: the
    /// slots its lowering frees go to tests outside it, the process uses as much CPU time as
    /// before, and the lowering would be kept every time while relieving nothing.
    /// </param>
    /// <param name="oneTestPerProcessorIsEnough">
    /// Whether lowering for saturated CPUs stops at one test per processor. True for the
    /// session-wide limit: with no more tests than processors, this process is not what
    /// oversubscribes them. False for a [ParallelLimiter]: its tests are few and can each
    /// use several processors (a browser, a compiler), so four of them saturate eight, and
    /// a floor of one per processor would mean the limit is never lowered at all (#7915).
    /// </param>
    public AdaptiveParallelismPolicy(
        ParallelismLimits limits,
        int processorCount,
        bool relievesMemoryPressure = true,
        TimeSpan? startupLowerHold = null,
        AdaptiveExplorationBudget? explorationBudget = null,
        bool oneTestPerProcessorIsEnough = true,
        bool judgesLoweringByCpuTime = true)
    {
        _judgesLoweringByCpuTime = judgesLoweringByCpuTime;
        _oneTestPerProcessorIsEnough = oneTestPerProcessorIsEnough;
        _explorationBudget = explorationBudget ?? new AdaptiveExplorationBudget();
        _ownsExplorationBudget = explorationBudget is null;
        _limits = limits;
        _processorCount = Math.Max(1, processorCount);
        _relievesMemoryPressure = relievesMemoryPressure;
        _lowerHoldUntil = startupLowerHold ?? StartupLowerHold;
        _limit = limits.Initial;
        _cpuSaturationFloor = oneTestPerProcessorIsEnough
            ? Math.Max(limits.Minimum, Math.Min(processorCount, limits.Initial))
            : limits.Minimum;
    }

    public int Limit => _limit;
    public TimeSpan SaturationDuration { get; private set; }

    /// <summary>
    /// Whether saturated CPUs could take this limit lower. False at the lowest the limit
    /// goes for them: its minimum, or one test per processor for single-threaded session tests.
    /// </summary>
    public bool CanLowerForCpu => _limit > GetEffectiveCpuSaturationFloor();

    private int GetEffectiveCpuSaturationFloor()
    {
        if (!_oneTestPerProcessorIsEnough)
        {
            return _limits.Minimum;
        }

        // When each test itself burns > 1.15 cores (browsers, build tools, multi-threaded
        // compilations), allow a verified trial below ProcessorCount instead of hard-flooring
        // there (#8003). Single-threaded tests remain floored at ProcessorCount.
        if (_limit <= _processorCount && _coresPerSlotEwma >= MultiCorePerSlotThreshold)
        {
            var multiCoreFloor = (int) Math.Floor(_processorCount / _coresPerSlotEwma);
            return Math.Max(_limits.Minimum, multiCoreFloor);
        }

        return _cpuSaturationFloor;
    }

    /// <summary>
    /// Whether a lowering for saturated CPUs could start with the next saturated samples:
    /// the limit can go lower, there is a measurement to judge it against, and no wait or
    /// spent allowance stands in the way. What <see cref="CanLowerForCpu"/> leaves out is
    /// everything that makes a policy decline for now, and a limit that declines must not
    /// be the one the pressure is left to.
    /// </summary>
    public bool IsReadyToLowerForCpu
        => CanLowerForCpu
            && _trial == AdaptiveLimitChange.None
            && !_settling
            && _limit > _retryFloor
            && (_pooledThroughput > 0 || CanJudgeSparseWork)
            && _clock >= _lowerHoldUntil;

    /// <summary>
    /// Whether a lowering for saturated CPUs is being measured.
    /// </summary>
    public bool IsLoweringForCpu => _trial == AdaptiveLimitChange.CpuSaturation;

    /// <summary>
    /// Whether a change is being measured, so no other limit should change meanwhile.
    /// </summary>
    public bool IsBusy => _trial != AdaptiveLimitChange.None || _settling;

    /// <summary>
    /// Whether an upward raise probe (including its settling period) is currently active.
    /// Used to freeze method latency baselines until the probe verdict completes (#7915).
    /// </summary>
    public bool IsProbing => _trial == AdaptiveLimitChange.Probe;

    /// <summary>
    /// Why the latest measurement window did not end in a raise.
    /// </summary>
    public AdaptiveRaiseBlocker RaiseBlocker { get; private set; }

    /// <summary>
    /// Whether the latest sample found the CPUs saturated and held the limit all the same,
    /// because this process uses too small a share of them to be the cause.
    /// </summary>
    public bool HeldForOutsideLoad { get; private set; }

    private bool CanJudgeSparseWork => _judgesLoweringByCpuTime && _workLimit == _limit && _workCores > 0
        && _sparseWorkWindow && _windowCompleted < MinimumWindowCompletions && _lastLimit != _limit;

    private bool HasBaselineCompletions => _totalCompletions >= Math.Min(MinimumBaselineCompletions, Math.Max(1, _limit));

    public AdaptiveDecision OnSample(AdaptiveSample sample)
    {
        Advance(sample.Elapsed);
        _memoryCeiling = Math.Max(_limits.Minimum, sample.MemoryCeiling);

        var cpuAlpha = Math.Clamp(sample.Elapsed.TotalSeconds / 1.5, 0.05, 1.0);
        _cpuEwma = _hasCpuEwma
            ? _cpuEwma * (1 - cpuAlpha) + sample.CpuUtilization * cpuAlpha
            : sample.CpuUtilization;
        _hasCpuEwma = true;

        ObserveCpuSaturation(sample);

        var epochCompletions = sample.CurrentEpochCompletions >= 0 ? sample.CurrentEpochCompletions : sample.CompletedTests;
        var observedCompletions = Math.Max(sample.CompletedTests, epochCompletions);
        if (observedCompletions > 0)
        {
            _totalCompletions += observedCompletions;

            // Track observed per-test duration right from the first completion so the first
            // physics probe of a slow suite (e.g. 60s E2E tests) sizes its deadline properly
            // before an 8-completion measurable window has ever updated _averageSlotTime.
            if (sample.SlotTicks > 0)
            {
                var meanSeconds = (double) sample.SlotTicks / Stopwatch.Frequency / observedCompletions;
                var observed = TimeSpan.FromSeconds(Math.Clamp(meanSeconds, 0.001, MaximumPhysicsProbeWait.TotalSeconds));
                _observedTestDuration = _observedTestDuration <= TimeSpan.Zero
                    ? observed
                    : TimeSpan.FromTicks((long) (_observedTestDuration.Ticks * 0.7 + observed.Ticks * 0.3));
            }
        }

        if (sample.ActiveSlots > 0 && sample.OwnCores > 0)
        {
            var instantCoresPerSlot = sample.OwnCores / sample.ActiveSlots;
            _coresPerSlotEwma = _coresPerSlotEwma <= 0
                ? instantCoresPerSlot
                : _coresPerSlotEwma * 0.75 + instantCoresPerSlot * 0.25;
        }

        // Child processes are read only from the moment the CPUs are nearly saturated, which
        // is also when a lowering can start. CPU time from before is this process alone,
        // and from then on it includes the child processes: compared, every lowering would
        // be kept on CPU time that was there all along but not counted. So what was
        // measured before is dropped, and a lowering that is being judged by it is given up.
        if (sample.OwnCoresChangedBasis)
        {
            ResetWork();
            _workBeforeLowering = 0;
            if (_rejectedByWork)
            {
                // The next CPU window establishes the reference on this CPU basis.
                _rejectedBaseline = 0;
                _shiftedWindows = 0;
            }

            // The share of the CPUs is the same figure, so its average starts over too: a
            // window of two seconds without the child processes and one with them would
            // read as a third of what they use.
            _windowProcessCpuSeconds = 0;
            _windowProcessElapsed = TimeSpan.Zero;
            _windowProcessShareIncomplete = false;

            if (_trial == AdaptiveLimitChange.CpuSaturation && _trialJudgedByWork)
            {
                return GiveUpLowering(AdaptiveLimitChange.LowerCpuMeasurementChanged);
            }
        }

        // Not held until the verdict: every test that fails meanwhile is a test the raise broke.
        if (TryRevertForFailures(sample.FailedTests, sample.ContentionFailedTests) is { } failedRaise)
        {
            return failedRaise;
        }

        if (TryRelievePressure(sample) is { } relieved)
        {
            return relieved;
        }

        // A partially occupied limit may already have more free slots than fit.
        var capped = Math.Max(_limits.Minimum, Math.Min(sample.SharedCeiling, _memoryCeiling));
        if (capped < _limit)
        {
            // A clipped raise was never measured at the limit it is clipped to, and dropping the
            // trial drops the check for failing tests with it, so none of the raise is kept.
            if (_trial == AdaptiveLimitChange.Probe)
            {
                capped = Math.Min(capped, _limitBeforeTrial);
            }

            _trial = AdaptiveLimitChange.None;
            _physicsTrial = false;
            EndLoweringRun();
            var capDecision = ChangeLimit(capped, _memoryCeiling < sample.SharedCeiling
                ? AdaptiveLimitChange.ProjectedMemoryCap
                : AdaptiveLimitChange.SharedBudgetCap);
            _belowStartForPart = capDecision.Change == AdaptiveLimitChange.SharedBudgetCap && _limit < _limits.Initial;
            return capDecision;
        }

        // Before the settling check on purpose: the samples right after a raise, while the
        // extra tests start, are the ones that show what it does to the CPUs.
        if (TryAbortProbe(sample) is { } aborted)
        {
            return aborted;
        }

        // Immediate idle escape when a kept CPU lowering meets slow/sleeping tests (#7915):
        // do not wait 15-30s or 8 completions while tests queue on idle CPUs.
        if (TryIdleEscape(sample) is { } idleEscaped)
        {
            return idleEscaped;
        }

        if (_settling)
        {
            _settleRemaining -= sample.Elapsed;

            if (_settleRemaining > TimeSpan.Zero)
            {
                return NoChange();
            }

            // A lowered limit admits fewer tests only once the tests that were running have
            // finished. Until then nothing measured is measured under it, and with tests that
            // run for a minute a lowering would be judged, and kept, on the CPU time of the
            // limit it came from.
            if (sample.OverLimit)
            {
                if (_settleRemaining > -MaximumWindow)
                {
                    return NoChange();
                }

                // The tests run too long for this trial to learn anything. Nothing spoke
                // against the lowering either, so it is not held against later trials.
                if (_trial == AdaptiveLimitChange.CpuSaturation)
                {
                    return GiveUpLowering();
                }
            }

            _settling = false;
            ResetWindow();
            ResetWork();
            return NoChange();
        }

        Accumulate(sample);
        var workWindowClosed = AccumulateWork(sample);

        if (_trial == AdaptiveLimitChange.CpuSaturation && _trialJudgedByWork)
        {
            // Too few tests finish for throughput to say anything, so the verdict waits for
            // a whole window of CPU time, and the throughput windows are left out of it.
            return workWindowClosed ? JudgeLoweringByWork() : NoChange();
        }

        // Track physics headroom across samples so heterogeneous I/O suites and small
        // adaptive limiters can scale cleanly once baseline completions exist.
        if (TryPhysicsProbe(sample) is { } physicsRaised)
        {
            return physicsRaised;
        }

        if (_physicsTrial && _trial == AdaptiveLimitChange.Probe)
        {
            var estimatedDurationTicks = Math.Max(_averageSlotTime.Ticks, _observedTestDuration.Ticks);
            var scaledWaitTicks = estimatedDurationTicks * 5 / 2;
            var maxWait = TimeSpan.FromTicks(Math.Clamp(scaledWaitTicks, MaximumWindow.Ticks, MaximumPhysicsProbeWait.Ticks));
            var hasEnoughCompletions = _windowEpochCompleted >= _physicsProbeRequiredCompletions && _windowElapsed >= PhysicsProbeVerifyWindow;
            // When tests have unique method names (no latency ratio signal), wait the full
            // PhysicsProbeThroughputWindow (10s) rather than closing early on completion count
            // so periodic bursts cannot align with a threshold and inflate throughput (#7915).
            // If hook wait is already dominating the window, allow reverting at the 3s verify mark.
            // If the burst guard alone makes a 10s verdict ambiguous (raw throughput clears the
            // gain threshold while guarded throughput does not yet), extend up to MaximumWindow
            // (30s) so genuine proportional burst scaling can clear the guard while flat burst
            // aliasing drops back below the threshold.
            var windowHookDominated = _windowSlotTicks > 0
                ? (double) _windowHookTicks / _windowSlotTicks >= HookWaitBlockerShare
                : _windowHookWaitSamples > 0 && _windowHookWaitSum / _windowHookWaitSamples >= HookWaitBlockerShare;
            var epochStreamSmooth = _windowEpochCompletionSamples >= MinimumBaselineCompletions
                && _windowEpochCompletionSamples * 2 >= _windowSamples
                && _windowMaxEpochSampleCompletions < 3;
            var smoothThroughputReady = epochStreamSmooth
                && _cpuEwma < IdleCpuUtilization
                && _windowElapsed >= PhysicsProbeSmoothThroughputWindow
                && _windowEpochCompleted >= Math.Max(24, _limit * 3);
            var burstGuardAmbiguous = false;
            if (_windowLatencyRatioSamples == 0
                && !windowHookDominated
                && !epochStreamSmooth
                && _baselineBeforeTrial > 0
                && _limitBeforeTrial > 0
                && _windowElapsed >= PhysicsProbeThroughputWindow
                && _windowElapsed.Ticks < Math.Min(maxWait.Ticks, MaximumWindow.Ticks))
            {
                var probeChange = (double) _limit / _limitBeforeTrial - 1;
                var requiredRate = _baselineBeforeTrial * (1 + probeChange * MinimumGainShare);
                var rawRate = _windowEpochCompleted / _windowElapsed.TotalSeconds;
                var guardedRate = Math.Max(0, _windowEpochCompleted - 0.5 * Math.Max(1L, _windowMaxEpochSampleCompletions))
                    / _windowElapsed.TotalSeconds;
                burstGuardAmbiguous = rawRate >= requiredRate && guardedRate < requiredRate;
            }
            var hasActionableEvidence = _windowLatencyRatioSamples > 0
                || windowHookDominated
                || smoothThroughputReady
                || (_windowElapsed.Ticks >= Math.Min(maxWait.Ticks, PhysicsProbeThroughputWindow.Ticks) && !burstGuardAmbiguous);
            var timedOut = _windowElapsed >= maxWait;

            if (!(hasEnoughCompletions && hasActionableEvidence) && !timedOut)
            {
                return NoChange();
            }
        }
        else if (!IsWindowComplete())
        {
            return NoChange();
        }

        var windowDuration = _windowElapsed;
        var completions = _windowCompleted;
        var windowEpochCompletions = _windowEpochCompleted;
        var maxEpochSampleCompletions = _windowMaxEpochSampleCompletions;
        var windowEpochCompletionSamples = _windowEpochCompletionSamples;
        var windowSamples = _windowSamples;
        var throughput = completions / windowDuration.TotalSeconds;
        var hadFailures = _windowFailed > 0;

        // Throughput is comparable between windows only when the limit, not a shortage of
        // tests ready to run, decided how many ran.
        var limitReached = _windowLimitReachedSamples * 2 >= _windowSamples;
        var measurable = _windowCompleted >= MinimumWindowCompletions && limitReached;

        if (ObservingRejectedLimit)
        {
            var comparable = measurable && !_windowHadCompetingTrial;
            if (!_rejectedByWork)
            {
                ObserveRetryMeasurement(comparable ? throughput : 0);
            }
            else
            {
                // A sparse-work rejection has no completion rate to compare against.
                // Sustained queued completions can establish a throughput baseline even
                // when the new workload uses the same number of cores as the old one.
                var dense = throughput >= MinimumWindowCompletions / WorkWindow.TotalSeconds;
                _denseThroughputWindows = comparable && dense ? _denseThroughputWindows + 1 : 0;
                if (_denseThroughputWindows == WindowsBeforeRetryingReduction)
                {
                    ReleaseRetryFloor();
                }
            }
        }

        var cpuUtilization = _windowCpuSeconds / _windowElapsed.TotalSeconds;
        var windowOwnCores = _windowOwnCoreSeconds / _windowElapsed.TotalSeconds;
        var windowGcPause = _windowGcPauseSeconds / _windowElapsed.TotalSeconds;
        var windowLatencyRatio = _windowLatencyRatioSamples > 0 ? _windowLatencyRatioSum / _windowLatencyRatioSamples : 0;
        var windowRejectOnlyLatencyRatio = _windowRejectOnlyLatencyRatioSamples > 0
            ? _windowRejectOnlyLatencyRatioSum / _windowRejectOnlyLatencyRatioSamples
            : 0;
        var windowHookWait = _windowSlotTicks > 0
            ? Math.Clamp((double)_windowHookTicks / _windowSlotTicks, 0, 1)
            : (_windowHookWaitSamples > 0 ? _windowHookWaitSum / _windowHookWaitSamples : 0);
        var windowHadActiveSlots = _windowActiveSlotSamples > 0;
        var windowCollectiveCpu = _windowCollectiveCpuSeconds / _windowElapsed.TotalSeconds;

        // With nothing measured on the current basis, the share counts as all of the CPUs:
        // nothing is done on the strength of a figure that is not there.
        var processCpuUtilization = _windowProcessElapsed > TimeSpan.Zero
            ? _windowProcessCpuSeconds / _windowProcessElapsed.TotalSeconds
            : 1;
        var effectiveOwnShare = Math.Max(processCpuUtilization, windowCollectiveCpu);

        // Tests that drive browsers use their CPU time in child processes. Until those have
        // been read, a small share says nothing about whose load keeps the CPUs busy.
        var processShareKnown = !_windowProcessShareIncomplete;
        var cpuStalled = _windowCpuStalledSamples * 4 >= _windowSamples;

        var hasMemoryHeadroom = _windowMaxMemoryLoad < MemoryHeadroomLoad;
        var hasGcHeadroom = windowGcPause < GcHeadroomPauseRatio;
        // A quarter of the samples, as for stalls: one slow thread-pool hand-over in a window
        // is a hiccup, and does not make an idle machine busy.
        var queueDelayed = _windowQueueDelayedSamples * 4 >= _windowSamples;

        // Keep CPU headroom distinct from GC headroom so saturated CPUs are never misattributed
        // to GC pressure in summaries (#7915).
        var hasCpuHeadroom = cpuUtilization < CpuHeadroomUtilization
            && !queueDelayed
            && !cpuStalled;

        // A noisy suite still gives a usable pooled baseline when successive complete
        // windows all show queued demand and ample headroom. Discard partial evidence
        // across trials, idle queues, stalls and changes of limit.
        if (!_triedNoisyRaise && _relievesMemoryPressure && _limit == _limits.Initial && _trial == AdaptiveLimitChange.None
            && !_windowHadCompetingTrial && measurable && hasMemoryHeadroom && hasCpuHeadroom && hasGcHeadroom
            && cpuUtilization < IdleCpuUtilization && !hadFailures)
        {
            _idleDemandTime += windowDuration;
            _idleDemandCompletions += completions;
            _idleDemandWindows++;
        }
        else
        {
            ResetIdleDemand();
        }

        ResetWindow();

        if (measurable)
        {
            _averageSlotTime = TimeSpan.FromSeconds(_limit / throughput);
        }

        _pooledDuration = _lastWindowDuration + windowDuration;
        _pooledThroughput = measurable && _lastLimit == _limit
            ? (_lastWindowCompleted + completions) / _pooledDuration.TotalSeconds : 0;

        if (_trial == AdaptiveLimitChange.CpuSaturation)
        {
            // Physics-verified CPU retention (fixes ModularPipelines 1.90.6 thrashing):
            // when the lower limit is still fully saturating our CPUs (>= 92% own-core retention
            // and >= 92% CPU busy by our own process), fewer slots left zero CPU idle while
            // cutting context switches and GC overhead. Only applies when this policy judges
            // lowering by process CPU (never for per-limiter policies, where unrelated tests
            // can absorb released CPU), and still enforces the severe-drop guard once pooled.
            var cpuRetained = _judgesLoweringByCpuTime
                && windowHadActiveSlots
                && _workBeforeLowering > 0
                && windowOwnCores >= _workBeforeLowering * 0.90
                && (cpuUtilization >= 0.88 || windowGcPause >= GcHeadroomPauseRatio)
                && effectiveOwnShare >= OwnSaturationShare;

            if (!measurable)
            {
                if (cpuRetained)
                {
                    AcceptLowering(_pooledThroughput > 0 ? _pooledThroughput : throughput);
                }
                else
                {
                    return GiveUpLowering(AdaptiveLimitChange.LowerLostMeasurement);
                }
            }
            else if (_pooledThroughput > 0)
            {
                var required = _throughputBeforeLowering * (1 - (1 - CpuDecreaseFactor) * MinimumGainShare);
                var severeDrop = _pooledThroughput < _throughputBeforeLowering * 0.70;
                if (_pooledThroughput < required && !(cpuRetained && !severeDrop))
                {
                    return RejectLowering(_throughputBeforeLowering, _pooledThroughput, _pooledDuration);
                }

                AcceptLowering(_pooledThroughput);
            }
        }
        else if (_trial == AdaptiveLimitChange.Probe)
        {
            var wasPhysicsTrial = _physicsTrial;
            _trial = AdaptiveLimitChange.None;
            _physicsTrial = false;
            _noisyTrialWindow = TimeSpan.Zero;
            var change = (double) _limit / _limitBeforeTrial - 1;
            // Attribute CPU overload causally (#8003): external container noise should not
            // override a probe that improved throughput unless our raise pushed host CPU
            // into sustained saturation from a previously non-saturated baseline.
            var ownOverloaded = ((cpuUtilization >= ProbeCpuCeiling || cpuStalled)
                    && (effectiveOwnShare >= OwnSaturationShare || !processShareKnown))
                || windowGcPause >= GcContentionPauseRatio
                || (queueDelayed && cpuUtilization >= ProbeCpuCeiling);
            var probeInducedExternalOverload = effectiveOwnShare < OwnSaturationShare
                && processShareKnown
                && cpuUtilization >= SaturatedCpuUtilization
                && _preProbeCpu < ExternalProbingMachineCpuCeiling
                && cpuUtilization - _preProbeCpu >= ExternalProbeCpuJump;
            var overloaded = _limit > _limits.Initial && (ownOverloaded || probeInducedExternalOverload);

            if (wasPhysicsTrial)
            {
                var enoughCompletions = windowEpochCompletions >= _physicsProbeRequiredCompletions;

                var hookDominated = windowHookWait >= HookWaitBlockerShare;
                // Hook-only and saved-profile ratios can show inflation, but only whole-test
                // latency measured against this run's own baselines confirms a raise (#8003).
                var latencyInflated = Math.Max(windowLatencyRatio, windowRejectOnlyLatencyRatio) > 1.0 + change * 0.65;
                var latencyConfirmed = enoughCompletions && windowLatencyRatio > 0 && !latencyInflated;
                // Judge throughput from the same current-epoch completion population as the
                // epoch gate. Apply the burst guard only when completions actually arrived in
                // bursts so smooth I/O streams are not artificially penalized (#8003).
                var verdictEpochSmooth = windowEpochCompletionSamples >= MinimumBaselineCompletions
                    && windowEpochCompletionSamples * 2 >= windowSamples
                    && maxEpochSampleCompletions < 3;
                var burstGuard = verdictEpochSmooth ? 0 : 0.5 * Math.Max(1L, maxEpochSampleCompletions);
                var effectiveThroughput = Math.Max(0, windowEpochCompletions - burstGuard) / windowDuration.TotalSeconds;
                var throughputConfirmed = enoughCompletions && limitReached && _baselineBeforeTrial > 0
                    && effectiveThroughput >= _baselineBeforeTrial * (1 + change * MinimumGainShare);
                var cpuScalingConfirmed = enoughCompletions && _judgesLoweringByCpuTime
                    && _workBeforeTrial > 0
                    && windowOwnCores >= _workBeforeTrial * (1 + change * 0.35)
                    && cpuUtilization < CpuHeadroomUtilization;

                var accepted = !hadFailures
                    && !overloaded
                    && !hookDominated
                    && !latencyInflated
                    && (latencyConfirmed || throughputConfirmed || cpuScalingConfirmed);

                if (!accepted)
                {
                    if (_limitBeforeTrial > _limits.Initial || latencyInflated)
                    {
                        RecordKneeRevert(_limitBeforeTrial, _baselineBeforeTrial);
                    }
                    HoldRaises();
                    // A benign flat probe at low CPU lost negligible throughput; weight it at
                    // 0.5x before a knee is confirmed so one noisy probe does not lock raises
                    // out for 2+ minutes (#8003). Confirmed knees and costly reverts stay 1.0x.
                    // Only a probe that held throughput is cheap: one whose throughput fell cost
                    // real work even when no other signal measured it (#8003).
                    var throughputHeld = _baselineBeforeTrial > 0
                        && effectiveThroughput >= _baselineBeforeTrial * BenignRevertThroughputShare;
                    var revertWeight = !overloaded && !latencyInflated && !hookDominated && !hadFailures && _kneeReverts < 2 && throughputHeld
                        ? 0.5
                        : 1.0;
                    CountRevertedRaise(revertWeight);

                    var blocker = hookDominated ? AdaptiveRaiseBlocker.HookWait
                        : latencyInflated ? AdaptiveRaiseBlocker.LatencyInflation
                        : windowGcPause >= GcContentionPauseRatio && hasCpuHeadroom ? AdaptiveRaiseBlocker.GcPressure
                        : overloaded || !hasCpuHeadroom ? AdaptiveRaiseBlocker.CpuBusy
                        : !enoughCompletions ? AdaptiveRaiseBlocker.TooFewTests
                        : AdaptiveRaiseBlocker.WaitingAfterFailedRaise;
                    var reverted = ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeReverted);
                    RaiseBlocker = blocker;
                    return reverted;
                }

                _kneeLimit = 0;
                _kneeReverts = 0;
                _kneeThroughput = 0;
                _kneeShiftedWindows = 0;
                _idleEscapeBounces = 0;
                _raiseHold = InitialRaiseHold;
                _memoryHold = MemoryPressureHold;
                _recoveryHold = InitialRecoveryHold;
                _strongGain = (latencyConfirmed && windowLatencyRatio <= 1.10 && cpuUtilization < IdleCpuUtilization)
                    || (_baselineBeforeTrial > 0 && limitReached && enoughCompletions && effectiveThroughput >= _baselineBeforeTrial * (1 + change * StrongGainShare));
                _belowStartForPart &= _limit < _limits.Initial;
                EndLoweringRunAt(_limit);
            }
            else
            {
                var required = _baselineBeforeTrial * (1 + change * MinimumGainShare);
                if (!measurable || throughput < required || overloaded)
                {
                    if (_limitBeforeTrial > _limits.Initial)
                    {
                        RecordKneeRevert(_limitBeforeTrial, _baselineBeforeTrial);
                    }
                    HoldRaises();
                    CountRevertedRaise();

                    if (_keepingLowering && _limitBeforeTrial < _limits.Initial)
                    {
                        _recoveryHold = Double(_recoveryHold);
                        _recoveryHoldUntil = _clock + _recoveryHold;
                    }

                    return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeReverted);
                }

                _kneeLimit = 0;
                _kneeReverts = 0;
                _kneeThroughput = 0;
                _kneeShiftedWindows = 0;
                _idleEscapeBounces = 0;
                _raiseHold = InitialRaiseHold;
                _memoryHold = MemoryPressureHold;
                _recoveryHold = InitialRecoveryHold;
                _strongGain = throughput >= _baselineBeforeTrial * (1 + change * StrongGainShare);
                _belowStartForPart &= _limit < _limits.Initial;
                EndLoweringRunAt(_limit);
            }
        }

        var steady = measurable
            && _lastLimit == _limit
            && Math.Abs(throughput - _lastThroughput) <= Math.Max(throughput, _lastThroughput) * SteadyThroughputTolerance;

        if (steady)
        {
            // A later noisy window must build a fresh baseline even when a cooldown
            // prevented this steady window from starting its usual trial.
            ResetIdleDemand();
        }
        _steadyThroughput = steady ? (throughput + _lastThroughput) / 2 : 0;
        _steadyLimit = steady ? _limit : 0;
        _steadyHadFailures = hadFailures || _lastWindowHadFailures;
        _lastWindowCompleted = completions;
        _lastWindowDuration = windowDuration;
        _lastThroughput = throughput;
        _lastLimit = measurable ? _limit : 0;
        _lastWindowHadFailures = hadFailures;

        // Lift knee damping only after 3 consecutive windows shifted in the same direction
        // (matching WindowsBeforeRetryingReduction) so single noisy windows in heterogeneous
        // suites do not forget a confirmed throughput ceiling (#8003).
        if (_kneeReverts >= 2 && _limit == _kneeLimit && !measurable)
        {
            // A window that cannot be judged breaks the streak: three uninterrupted shifted
            // windows are required to lift the knee (#8003).
            _kneeShiftedWindows = 0;
        }
        else if (_kneeReverts >= 2 && _limit == _kneeLimit && measurable && _kneeThroughput > 0)
        {
            var kneeDiff = throughput - _kneeThroughput;
            if (Math.Abs(kneeDiff) > Math.Max(throughput, _kneeThroughput) * 0.30)
            {
                var direction = Math.Sign(kneeDiff);
                _kneeShiftedWindows = Math.Sign(_kneeShiftedWindows) == direction
                    ? _kneeShiftedWindows + direction
                    : direction;
                if (Math.Abs(_kneeShiftedWindows) >= WindowsBeforeLiftingKnee)
                {
                    _kneeLimit = 0;
                    _kneeReverts = 0;
                    _kneeThroughput = 0;
                    _kneeShiftedWindows = 0;
                    _raiseHold = InitialRaiseHold;
                    _raiseHoldUntil = _clock;
                }
            }
            else
            {
                _kneeShiftedWindows = 0;
            }
        }

        if (_trial == AdaptiveLimitChange.CpuSaturation)
        {
            return NoChange();
        }

        if (sample.TrialsBlocked)
        {
            return NoRaise(AdaptiveRaiseBlocker.LimiterTrial);
        }

        // A machine without headroom is a reason only while tests wait for the limit. When
        // they do not, the limit is not what holds them back, whatever the machine is doing,
        // and saying "the CPUs have no headroom" on an idle machine sends the reader the
        // wrong way (#7915).
        if (!hasMemoryHeadroom)
        {
            return NoRaise(limitReached ? AdaptiveRaiseBlocker.MemoryBusy : AdaptiveRaiseBlocker.LimitNotReached);
        }

        var highest = RaiseCeiling(sample);
        var ceiling = _clock < _pressureCapUntil
            ? Math.Min(highest, _pressureCap)
            : highest;

        if (_limit >= ceiling)
        {
            return NoRaise(
                _limit >= _limits.Maximum ? AdaptiveRaiseBlocker.AtMaximum
                : _limit >= _failureCeiling ? AdaptiveRaiseBlocker.PinnedAfterFailures
                : _limit >= _memoryCeiling ? AdaptiveRaiseBlocker.MemoryBusy
                : _limit >= sample.SharedCeiling ? AdaptiveRaiseBlocker.CpuBusy
                : AdaptiveRaiseBlocker.WaitingAfterFailedRaise);
        }

        // Whether only busy CPUs stand between a limit below the starting one and its return:
        // with headroom it would go back without a trial.
        var needsTrialForBusyCpus = false;

        var higher = Math.Min(ceiling, Math.Max(_limit + 1, (int) Math.Ceiling(_limit * (_strongGain ? StrongIncreaseFactor : IncreaseFactor))));

        if (_limit < _limits.Initial)
        {
            // Keep the hook-wait guard ahead of below-start recovery (e.g. after memory pressure)
            // when CPUs are idle, while preserving CpuBusy precedence when CPUs lack headroom.
            if (limitReached && hasCpuHeadroom && windowHookWait >= HookWaitBlockerShare && cpuUtilization < IdleCpuUtilization)
            {
                return NoRaise(AdaptiveRaiseBlocker.HookWait);
            }

            // The lowering has already shown what fewer tests cost. Headroom undoes it only
            // once the CPUs have stayed unsaturated for a while, and a trial only after as long.
            if (_keepingLowering
                && ((hasCpuHeadroom && hasGcHeadroom) ? _clock - _lastSaturatedAt < _recoveryHold : _clock < _recoveryHoldUntil))
            {
                // The lowering was kept because it cost no throughput. Idle CPUs alone do not
                // undo it early: tests that alternate between computing and waiting would
                // take the limit down and up with every phase (#7889). Idle CPUs with
                // tests waiting for the limit and throughput below what the lowering was
                // judged against do: the tests have changed, the few slots are now full of
                // ones that mostly wait, and the lower limit costs what it was kept for
                // not costing.
                var idleWhileTestsWait = hasCpuHeadroom
                    && hasGcHeadroom
                    && measurable
                    && cpuUtilization < IdleCpuUtilization
                    && _throughputBeforeLowering > 0
                    && throughput < _throughputBeforeLowering * (1 - (1 - CpuDecreaseFactor) * MinimumGainShare)
                    && (_clock - _lastSaturatedAt).Ticks >= _recoveryHold.Ticks * IdleRecoveryHoldShare;

                if (!idleWhileTestsWait)
                {
                    return NoRaise(AdaptiveRaiseBlocker.KeepingLowerLimit);
                }
            }

            higher = Math.Min(higher, _limits.Initial);

            if (hasCpuHeadroom && hasGcHeadroom)
            {
                _recoveredFromKeptLowering |= _keepingLowering;
                EndLoweringRunAt(higher);
                return ChangeLimit(higher, AdaptiveLimitChange.Recovery);
            }

            // A part of a shared budget is where the limit starts, to keep the budget's
            // members from oversubscribing the CPUs between them. When the CPUs are busy
            // and the members use little of them, the load is someone else's (containers,
            // other programs), and staying at the part relieves nothing: a process without
            // a budget is not lowered for such load either, and a trial could not show a
            // gain while that load moves throughput about (#7915). The other members are
            // taken to use what this one does, which is all it can know of them.
            if (_belowStartForPart
                && hasGcHeadroom
                && limitReached
                && processShareKnown
                && processCpuUtilization * Math.Max(1, sample.BudgetMembers) < OwnSaturationShare)
            {
                return ChangeLimit(higher, AdaptiveLimitChange.PartOutgrown);
            }

            if (limitReached && !hasGcHeadroom)
            {
                // Prefer reporting busy CPUs over GC pressure when CPUs themselves have no headroom,
                // while still blocking busy-CPU recovery trials under GC pressure.
                return NoRaise(hasCpuHeadroom ? AdaptiveRaiseBlocker.GcPressure : AdaptiveRaiseBlocker.CpuBusy);
            }

            // Busy CPUs are no reason to stay below the starting limit when the tests have
            // changed, or other processes are what keeps the CPUs busy. Without headroom the
            // way back is a trial like any other.
            needsTrialForBusyCpus = limitReached;
        }
        else if (!hasCpuHeadroom)
        {
            return NoRaise(limitReached ? AdaptiveRaiseBlocker.CpuBusy : AdaptiveRaiseBlocker.LimitNotReached);
        }
        else if (limitReached && windowHookWait >= HookWaitBlockerShare && cpuUtilization < IdleCpuUtilization)
        {
            return NoRaise(AdaptiveRaiseBlocker.HookWait);
        }
        else if (limitReached && !hasGcHeadroom)
        {
            return NoRaise(AdaptiveRaiseBlocker.GcPressure);
        }

        var tryNoisyRaise = _idleDemandWindows >= 3 && _idleDemandTime >= NoisyBaselineMinimum;
        if (_steadyLimit != _limit && !tryNoisyRaise)
        {
            // Below the starting limit the busy CPUs are the reason, and the one to give:
            // "throughput kept changing" at 97% CPU sends the reader looking for unsteady
            // tests (#7915).
            return NoRaise(needsTrialForBusyCpus ? AdaptiveRaiseBlocker.CpuBusy
                : measurable ? AdaptiveRaiseBlocker.ThroughputNotSteady
                : limitReached ? AdaptiveRaiseBlocker.TooFewTests : AdaptiveRaiseBlocker.LimitNotReached);
        }

        if (_clock < _raiseHoldUntil)
        {
            return NoRaise(AdaptiveRaiseBlocker.WaitingAfterFailedRaise);
        }

        if (IsOverExplorationBudget)
        {
            return NoRaise(AdaptiveRaiseBlocker.ExplorationBudget);
        }

        if (_steadyLimit != _limit)
        {
            _triedNoisyRaise = true;
            _noisyTrialWindow = _idleDemandTime < MaximumWindow ? _idleDemandTime : MaximumWindow;
            return StartTrial(higher, AdaptiveLimitChange.NoisyProbe, _idleDemandCompletions / _idleDemandTime.TotalSeconds);
        }

        return StartTrial(higher, AdaptiveLimitChange.Probe, _steadyThroughput);
    }

    /// <summary>
    /// Puts back a raise on trial when tests fail during it and none failed in the
    /// measurements before it: what the limit protects (a database's connections, for
    /// example) cannot be observed, so failing tests are the evidence that it was overloaded.
    /// The limit is not raised past that point again in the run.
    /// Outside an active raise trial, timeout or transient contention failures back off
    /// an adaptive limiter or an above-initial session limit so overloaded services recover.
    /// </summary>
    private AdaptiveDecision? TryRevertForFailures(long failedTests, long contentionFailedTests)
    {
        _windowFailed += failedTests;

        if (_trial == AdaptiveLimitChange.Probe)
        {
            _failuresDuringTrial += failedTests;

            if (_failuresDuringTrial > 0 && (!_failuresBeforeTrial || contentionFailedTests > 0))
            {
                return RevertRaiseForFailures();
            }

            return null;
        }

        // Contention/timeout failures outside an active raise trial: back off adaptive
        // limiters (even down toward MinimumLimit) or session limits above Initial.
        if (contentionFailedTests > 0
            && _limit > _limits.Minimum
            && _clock >= _pressureCooldownUntil
            && (!_relievesMemoryPressure || _limit > _limits.Initial))
        {
            var floor = _relievesMemoryPressure ? Math.Max(_limits.Minimum, _limits.Initial) : _limits.Minimum;
            var lowered = Math.Max(floor, LowerBy(ContentionFailureBackoffFactor));
            if (lowered < _limit)
            {
                _trial = AdaptiveLimitChange.None;
                _physicsTrial = false;
                _failureCeiling = Math.Min(_failureCeiling, lowered);
                _pressureCooldownUntil = _clock + PressureCooldown;
                HoldRaises();
                EndLoweringRun();
                return ChangeLimit(lowered, AdaptiveLimitChange.ContentionFailureBackoff);
            }
        }

        return null;
    }

    private AdaptiveDecision RevertRaiseForFailures()
    {
        _trial = AdaptiveLimitChange.None;
        _physicsTrial = false;
        // Never below the starting limit: that one is the user's own choice, and tests that
        // fail at it fail without adaptive parallelism too.
        _failureCeiling = Math.Max(_limitBeforeTrial, _limits.Initial);
        HoldRaises();
        CountRevertedRaise();
        return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeRevertedForFailures);
    }

    /// <summary>
    /// Recovers promptly when a kept CPU lowering enters a phase of slow/sleeping tests so
    /// queued work does not sit behind idle CPUs for 15-30s waiting for completions (#7915).
    /// </summary>
    private AdaptiveDecision? TryIdleEscape(AdaptiveSample sample)
    {
        if (!_keepingLowering
            || _trial != AdaptiveLimitChange.None
            || _settling
            || _limit >= _limits.Initial
            || sample.ActiveSlots <= 0
            || sample.TrialsBlocked)
        {
            _idleEscapeTime = TimeSpan.Zero;
            return null;
        }

        var effectiveOwnShare = Math.Max(sample.ProcessCpuUtilization, sample.CollectiveBudgetCpuShare);
        var idleWithDemand = sample.LimitReached
            && sample.CpuUtilization < IdleCpuUtilization
            && effectiveOwnShare < 0.35
            && !sample.CpuStalled
            && sample.QueueDelay < QueueDelayLimit
            && sample.MemoryLoad < MemoryHeadroomLoad
            && sample.GcPauseRatio < GcHeadroomPauseRatio;

        if (!idleWithDemand)
        {
            _idleEscapeTime = TimeSpan.Zero;
            return null;
        }

        // Back off idle escape exponentially after repeated saturation bounces (e.g. Playwright
        // E2E suites with brief 1.5s lulls between browser waves) so kept lowerings don't yo-yo (#7915).
        var requiredIdleDuration = TimeSpan.FromTicks(Math.Min(
            MaximumHold.Ticks,
            IdleEscapeDuration.Ticks * (1L << Math.Min(_idleEscapeBounces, 6))));

        _idleEscapeTime += sample.Elapsed;
        if (_idleEscapeTime < requiredIdleDuration)
        {
            return null;
        }

        var highest = RaiseCeiling(sample);
        var ceiling = _clock < _pressureCapUntil ? Math.Min(highest, _pressureCap) : highest;
        var stepFactor = _idleEscapeBounces > 0 ? 1 + PhysicsProbeStepFactor : IncreaseFactor;
        var target = Math.Min(ceiling, Math.Min(_limits.Initial, Math.Max(_limit + 1, (int) Math.Ceiling(_limit * stepFactor))));
        if (target <= _limit)
        {
            return null;
        }

        _idleEscapeTime = TimeSpan.Zero;
        _recoveredFromKeptLowering = true;
        _keepingLowering = false;
        EndLoweringRunAt(target);
        return ChangeLimit(target, AdaptiveLimitChange.IdleRecovery);
    }

    /// <summary>
    /// Starts a completion-gated, additive upward probe when tests are queued with clear CPU,
    /// memory, GC, hook, and latency headroom. Requires baseline completions before probing
    /// so startup warm-up never multiplies concurrency into a hidden downstream limit (#7915).
    /// </summary>
    private AdaptiveDecision? TryPhysicsProbe(AdaptiveSample sample)
    {
        if (sample.ActiveSlots <= 0
            || _trial != AdaptiveLimitChange.None
            || _settling
            || sample.TrialsBlocked
            || _keepingLowering)
        {
            _physicsHeadroomTime = TimeSpan.Zero;
            return null;
        }

        var hardBlocker = !sample.LimitReached
            || sample.CpuStalled
            || sample.QueueDelay >= QueueDelayLimit
            || sample.MemoryLoad >= MemoryHeadroomLoad
            || sample.GcPauseRatio >= GcHeadroomPauseRatio
            || sample.HookWaitShare >= HookWaitBlockerShare
            || sample.FailedTests > 0;

        if (hardBlocker)
        {
            _physicsHeadroomTime = TimeSpan.Zero;
            return null;
        }

        // Use smoothed CPU EWMA with a leaky accumulator so suites hovering around 55-65% CPU
        // are not paralyzed by brief spikes. When external containers keep host CPU moderately
        // busy (72-88%, not saturated) while this process uses < 25%, still allow a cautious
        // probe to be judged on actual throughput and latency (#8003).
        var effectiveOwnShare = Math.Max(sample.ProcessCpuUtilization, sample.CollectiveBudgetCpuShare);
        var cpuCeiling = effectiveOwnShare < ExternalProbingOwnShareCeiling && sample.ProcessShareCountsChildProcesses
            ? ExternalProbingMachineCpuCeiling
            : PhysicsHeadroomCpuUtilization;
        var headroom = _cpuEwma < cpuCeiling
            && sample.CpuUtilization < ProbeCpuCeiling
            && (sample.LatencyRatio <= 0 || sample.LatencyRatio <= 1.30);

        if (!headroom)
        {
            var decayed = _physicsHeadroomTime - TimeSpan.FromTicks(sample.Elapsed.Ticks * 2);
            _physicsHeadroomTime = decayed > TimeSpan.Zero ? decayed : TimeSpan.Zero;
            return null;
        }

        _physicsHeadroomTime += sample.Elapsed;
        if (_physicsHeadroomTime < PhysicsProbeHold || !HasBaselineCompletions)
        {
            return null;
        }

        var highest = RaiseCeiling(sample);
        var ceiling = _clock < _pressureCapUntil ? Math.Min(highest, _pressureCap) : highest;
        if (_limit >= ceiling || _clock < _raiseHoldUntil || IsOverExplorationBudget)
        {
            return null;
        }

        // Step gently in bounded increments (+25%, capped at processorCount; up to +50% after a
        // verified strong gain) instead of blindly multiplying concurrency across slow tests.
        var stepFactor = _strongGain ? PhysicsProbeStrongStepFactor : PhysicsProbeStepFactor;
        var maxStep = Math.Max(2, _strongGain ? _processorCount * 2 : _processorCount);
        var step = Math.Clamp((int) Math.Ceiling(_limit * stepFactor), 1, maxStep);
        var higher = Math.Min(ceiling, _limit + step);
        if (_limit < _limits.Initial)
        {
            higher = Math.Min(higher, _limits.Initial);
        }
        else if (!_strongGain && _limit >= _limits.Initial * 2)
        {
            // Beyond 2x start, require a verified strong gain or steady-throughput probe.
            return null;
        }

        if (higher <= _limit)
        {
            return null;
        }

        // When neither a steady throughput baseline nor a per-method latency signal exists,
        // require a comparable pre-trial window before probing: 4s for ordinary streams, or the
        // full 10s PhysicsProbeThroughputWindow when completions arrive in intermittent bursts.
        // A shorter window can catch only the slow phase of a periodic stream and make an
        // unchanged cadence look like a gain (#7915, #8003).
        var isBurstySubWindow = _windowMaxSampleCompletions > 1
            && (_windowCompletionSamples < MinimumBaselineCompletions || _windowCompletionSamples * 2 < _windowSamples);
        var requiredBaselineWindow = isBurstySubWindow
            ? PhysicsProbeThroughputWindow
            : PhysicsProbeMinBaselineWindow;
        var hasReliableBaseline = _pooledThroughput > 0
            || (_lastLimit == _limit && _lastThroughput > 0)
            || _windowLatencyRatioSamples > 0
            || sample.LatencyRatio > 0
            || _windowElapsed >= requiredBaselineWindow;
        if (!hasReliableBaseline)
        {
            return null;
        }

        _physicsHeadroomTime = TimeSpan.Zero;
        _workBeforeTrial = _coresPerSlotEwma > 0 ? _coresPerSlotEwma * sample.ActiveSlots : sample.OwnCores;
        // Capture a real pre-trial baseline from the current limit even before the first 30s
        // window closes, so short/medium heterogeneous I/O suites can confirm throughput gains.
        // Require _lastLimit == _limit before reusing _lastThroughput so stale throughput from a
        // prior limit is never compared against the current limit, and apply the discrete burst
        // upper bound only when the stream is actually bursty (#7915, #8003).
        var baselineBurstGuard = isBurstySubWindow ? 0.5 * Math.Max(1L, _windowMaxSampleCompletions) : 0;
        var baseline = _pooledThroughput > 0 ? _pooledThroughput
            : _lastLimit == _limit && _lastThroughput > 0 ? _lastThroughput
            : (_windowElapsed >= MinimumWindow && _windowCompleted >= 2 ? (_windowCompleted + baselineBurstGuard) / _windowElapsed.TotalSeconds : 0);
        return StartTrial(higher, AdaptiveLimitChange.PhysicsProbe, baseline);
    }

    private void CountRevertedRaise(double weight = 1.0)
    {
        _strongGain = false;
        _explorationBudget.AddPutBack(_clock - _trialStartedAt, weight);
    }

    // Nothing is spent until a trial has been put back, so the first trial is always allowed.
    private bool IsOverExplorationBudget => _explorationBudget.IsSpent;

    private void Advance(TimeSpan elapsed)
    {
        _clock += elapsed;

        if (_ownsExplorationBudget)
        {
            _explorationBudget.Advance(elapsed);
        }
    }

    /// <summary>
    /// Puts back a lowering that could not be judged. Unlike one that was judged and lost,
    /// it is not counted toward the allowance for trials that are put back, and the wait
    /// before the next lowering does not grow: nothing was learned, as when a trial is
    /// abandoned. The next lowering still waits, so tests that always outlast the
    /// measurement do not have the limit going down and back without end.
    /// </summary>
    private AdaptiveDecision GiveUpLowering(AdaptiveLimitChange reason = AdaptiveLimitChange.LowerNotJudged)
    {
        _trial = AdaptiveLimitChange.None;
        _lowerHoldUntil = _clock + _lowerHold;
        EndLoweringRunAt(_limitBeforeTrial);
        return ChangeLimit(_limitBeforeTrial, reason);
    }

    private AdaptiveDecision RejectLowering(double baseline, double observed, TimeSpan duration)
    {
        var baselineDuration = _trialJudgedByWork ? _workBaselineDuration : _throughputBaselineDuration;
        LastRejectedMeasurement = (baseline, baselineDuration, observed, duration);
        _retryRelief = TimeSpan.Zero;
        _rejectedFrom = _limitBeforeTrial;
        _retryFloor = _limit == _rejectedFrom - 1 ? _rejectedFrom : _rejectedFrom - 1;
        _rejectedByWork = _trialJudgedByWork;
        _rejectedBaseline = _baselineBeforeTrial;
        _trial = AdaptiveLimitChange.None;
        _explorationBudget.AddPutBack(_clock - _trialStartedAt);
        _lowerHoldUntil = _clock + _lowerHold;
        _lowerHold = Double(_lowerHold);
        _recoveryHold = InitialRecoveryHold;
        EndLoweringRunAt(_limitBeforeTrial);
        return ChangeLimit(_limitBeforeTrial, _trialJudgedByWork ? AdaptiveLimitChange.LowerRevertedForCpuTime : AdaptiveLimitChange.LowerReverted);
    }

    private void AcceptLowering(double observed)
    {
        if (_limit == _retryFloor)
        {
            // The smaller retry worked. Compare later workloads at this new limit.
            _rejectedFrom = _limit;
            _rejectedBaseline = observed;
            _rejectedByWork = _trialJudgedByWork;
        }

        _trial = AdaptiveLimitChange.None;

        // From here the limit is where this policy's own measurement put it. Not before:
        // a lowering that is put back leaves the limit where the part put it.
        _belowStartForPart = false;
        _lowerHold = InitialLowerHold;

        // The gain that earned a doubling was measured before the CPUs saturated: the next
        // raise from here is an ordinary one.
        _strongGain = false;

        if (_limitBeforeTrial > _limits.Initial)
        {
            // Fewer tests did as well above the starting limit, so the raise that led there
            // was a mistake, and the next one waits like any failed raise.
            HoldRaises();
        }
        else
        {
            // Fewer tests did as well, so trying more again straight away would only undo
            // it. The wait does not grow: nothing failed.
            HoldRaisesUntil(_clock + _raiseHold);
            KeepLowering();
        }
    }

    /// <summary>
    /// The verdict on a lowering for saturated CPUs when too few tests finish to compare
    /// throughput. The lowering is kept when this process and its child processes used as
    /// much CPU time as before: the CPUs stayed busy with fewer tests, so no capacity was
    /// left idle. It is put back when they used less, which is CPU time the lowering gave away.
    /// </summary>
    private AdaptiveDecision JudgeLoweringByWork()
    {
        // A fresh start for the throughput windows, which were not what this trial waited for.
        ResetWindow();

        if (!_sparseWorkWindow)
        {
            // Completions can now measure progress, but there is no comparable throughput
            // from before this trial. Restore the limit and collect that baseline first.
            return GiveUpLowering(AdaptiveLimitChange.LowerCpuMeasurementChanged);
        }

        var requiredWork = _workBeforeLowering * (1 - (1 - CpuDecreaseFactor) * MinimumGainShare);

        if (_workCores < requiredWork)
        {
            return RejectLowering(_workBeforeLowering, _workCores, _lastWorkDuration);
        }

        if (++_cpuWindowsPassed >= WindowsBeforeKeepingLowering)
        {
            AcceptLowering(_workCores);
        }

        return NoChange();
    }

    /// <summary>
    /// Drops the measurements in progress because the number of tests the session runs at
    /// once changed for a reason other than this policy's own decision: this process's part
    /// of a budget it shares with other test processes. Throughput before and after was
    /// measured under two different limits, so a trial's limit goes back. Nothing was learned,
    /// so the next trial does not wait longer.
    /// </summary>
    /// <param name="elapsed">Time since the previous sample, which this call stands in for.</param>
    /// <param name="failedTests">Tests that failed since the previous sample. A failure during a raise still counts against it.</param>
    public AdaptiveDecision Abandon(TimeSpan elapsed, long failedTests = 0)
    {
        Advance(elapsed);
        ResetMeasurements();

        if (_trial == AdaptiveLimitChange.None)
        {
            return NoChange();
        }

        if (_trial == AdaptiveLimitChange.Probe
            && _failuresDuringTrial + failedTests > 0
            && !_failuresBeforeTrial)
        {
            return RevertRaiseForFailures();
        }

        _trial = AdaptiveLimitChange.None;
        return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.TrialAbandoned);
    }

    /// <summary>
    /// Takes over a limit that was set from outside: this process's part of a budget it
    /// shares with other test processes, which shrank to make room for one that has started.
    /// A trial in progress is dropped without putting its limit back, and every measurement
    /// starts over. From a limit below the starting one, the policy returns to the starting
    /// limit as soon as the machine has headroom, as after any lowering.
    /// </summary>
    /// <param name="elapsed">Time since the previous sample, which this call stands in for.</param>
    /// <param name="limit">The limit as it is now.</param>
    /// <param name="failedTests">Tests that failed since the previous sample. Failures during a raise still pin the failure ceiling.</param>
    /// <param name="contentionFailedTests">Timeouts or transient resource-contention failures since the previous sample.</param>
    public AdaptiveDecision Rebase(TimeSpan elapsed, int limit, long failedTests = 0, long contentionFailedTests = 0)
    {
        var wasProbe = _trial == AdaptiveLimitChange.Probe;
        var probeLimitBefore = _limitBeforeTrial;
        var hadFailuresInProbe = wasProbe && _failuresDuringTrial + failedTests > 0 && !_failuresBeforeTrial;
        var hadContentionInProbe = wasProbe && contentionFailedTests > 0;

        Advance(elapsed);
        ResetMeasurements();
        _trial = AdaptiveLimitChange.None;
        _physicsTrial = false;

        var clamped = Math.Min(Math.Max(limit, _limits.Minimum), _limits.Maximum);
        ChangeLimit(clamped, AdaptiveLimitChange.None);
        _belowStartForPart = _limit < _limits.Initial;

        if (hadFailuresInProbe || hadContentionInProbe)
        {
            var ceiling = Math.Max(probeLimitBefore, _limits.Initial);
            _failureCeiling = Math.Min(_failureCeiling, ceiling);
            HoldRaises();
            CountRevertedRaise();

            if (_limit > ceiling)
            {
                return ChangeLimit(ceiling, AdaptiveLimitChange.ProbeRevertedForFailures);
            }

            return NoChange();
        }

        if (contentionFailedTests > 0
            && _limit > _limits.Minimum
            && _clock >= _pressureCooldownUntil
            && (!_relievesMemoryPressure || _limit > _limits.Initial))
        {
            var floor = _relievesMemoryPressure ? Math.Max(_limits.Minimum, _limits.Initial) : _limits.Minimum;
            var lowered = Math.Max(floor, LowerBy(ContentionFailureBackoffFactor));
            if (lowered < _limit)
            {
                _failureCeiling = Math.Min(_failureCeiling, lowered);
                _pressureCooldownUntil = _clock + PressureCooldown;
                HoldRaises();
                return ChangeLimit(lowered, AdaptiveLimitChange.ContentionFailureBackoff);
            }
        }

        return NoChange();
    }

    private void ResetMeasurements()
    {
        _retryFloor = 0;
        ResetIdleDemand();
        ResetWindow();
        ResetWork();
        _physicsTrial = false;
        _physicsHeadroomTime = TimeSpan.Zero;
        _idleEscapeTime = TimeSpan.Zero;
        _gcContentionDuration = TimeSpan.Zero;
        _strongGain = false;
        _lastThroughput = 0;
        _lastLimit = 0;
        _pooledThroughput = 0;
        _steadyThroughput = 0;
        _steadyLimit = 0;
        SaturationDuration = TimeSpan.Zero;
        _saturatedSamples = 0;
        _probeBusySamples = 0;
        _probeExternalBusySamples = 0;
        _kneeShiftedWindows = 0;
        _cpuWindowsPassed = 0;

        // The next lowering is judged against a fresh measurement.
        EndLoweringRun();
    }

    private void EndLoweringRun()
    {
        _inLoweringRun = false;
        _throughputBeforeLowering = 0;
        _workBeforeLowering = 0;
    }

    // The wait doubles when the last kept lowering was followed by a return to a higher
    // limit: the suite is going back and forth.
    private void KeepLowering()
    {
        if (_recoveredFromKeptLowering)
        {
            _recoveryHold = Double(_recoveryHold);
            _idleEscapeBounces = Math.Min(_idleEscapeBounces + 1, 6);
        }

        _recoveredFromKeptLowering = false;
        _keepingLowering = true;
        _recoveryHoldUntil = _clock + _recoveryHold;
    }

    private void RecordKneeRevert(int baseLimit, double baselineThroughput)
    {
        if (baseLimit == _kneeLimit)
        {
            _kneeReverts++;
            _kneeShiftedWindows = 0;
            if (_kneeThroughput <= 0 && baselineThroughput > 0)
            {
                _kneeThroughput = baselineThroughput;
            }
        }
        else
        {
            _kneeLimit = baseLimit;
            _kneeReverts = 1;
            _kneeThroughput = baselineThroughput;
            _kneeShiftedWindows = 0;
        }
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
        if (limit < _limit)
        {
            // Where the run began is set by its first step alone, whichever way that step is
            // judged. A lowering judged by CPU time has no throughput to record, so a test
            // on the throughput here would move the start of the run down with every step,
            // and a later step that is put back would end the run and its baseline while
            // the limit was still below where it began.
            if (!_inLoweringRun)
            {
                _inLoweringRun = true;
                _limitBeforeLowering = _limit;
            }

            // And each kind of baseline is the one from the first step that had it.
            if (_throughputBeforeLowering <= 0)
            {
                _throughputBeforeLowering = throughput;
                _throughputBaselineDuration = _pooledDuration;
            }
        }

        // Raises and GC/CPU lowerings share the core trial state machines while preserving
        // distinct decision reasons for diagnostics and summaries.
        _physicsTrial = change == AdaptiveLimitChange.PhysicsProbe;
        _physicsProbeRequiredCompletions = _physicsTrial
            ? Math.Max(2, Math.Min(limit - _limit, 8))
            : 0;
        _trial = change is AdaptiveLimitChange.NoisyProbe or AdaptiveLimitChange.PhysicsProbe
            ? AdaptiveLimitChange.Probe
            : change == AdaptiveLimitChange.GcContention
                ? AdaptiveLimitChange.CpuSaturation
                : change;
        _probeBusySamples = 0;
        _probeExternalBusySamples = 0;
        _preProbeCpu = limit > _limit && _hasCpuEwma ? _cpuEwma : 0;
        _cpuWindowsPassed = 0;
        _limitBeforeTrial = _limit;
        _baselineBeforeTrial = _trial == AdaptiveLimitChange.CpuSaturation && _trialJudgedByWork ? _workCores : throughput;
        _failuresBeforeTrial = _steadyHadFailures;
        _failuresDuringTrial = 0;
        _trialStartedAt = _clock;
        return ChangeLimit(limit, change);
    }

    private void ObserveCpuSaturation(AdaptiveSample sample)
    {
        var effectiveOwnShare = Math.Max(sample.ProcessCpuUtilization, sample.CollectiveBudgetCpuShare);

        // Either the OS says tasks are waiting for a CPU, CPUs are saturated with thread-pool
        // queuing (or above Initial), or our own process + children are actively running more
        // slots than physical cores while saturating >= 90% of all cores (OS-independent on
        // Windows and macOS where Linux PSI CpuStalled is unavailable, #7915).
        var ownOversubscribed = _limit > _processorCount
            && sample.ActiveSlots > _processorCount
            && sample.CpuUtilization >= SaturatedCpuUtilization
            && effectiveOwnShare >= OwnOversubscriptionShare
            && sample.OwnCores >= _processorCount * 0.90;

        var saturated = sample.CpuStalled
            || ownOversubscribed
            || (sample.CpuUtilization >= SaturatedCpuUtilization
                && (sample.QueueDelay >= QueueDelayLimit || _limit > _limits.Initial));

        if (_retryFloor > 0)
        {
            // Pressure attribution can move to another limiter while this one is holding.
            // Only relief on the machine itself starts a new saturation episode.
            _retryRelief = saturated ? TimeSpan.Zero : _retryRelief + sample.Elapsed;
            if (_retryRelief >= WorkWindow)
            {
                _retryFloor = 0;
            }
        }

        // Other processes' load is no reason to go below the starting limit. Above it the
        // limit has to prove itself, so saturation from any source still sends it back.
        // Collective load from sibling TUnit processes sharing a budget DOES count as our own.
        HeldForOutsideLoad = saturated
            && _limit <= _limits.Initial
            && effectiveOwnShare < OwnSaturationShare;

        // And when most of the running tests are inside another limit, that limit is the
        // one that admits the load: lowering this one would change nothing. At the starting
        // limit or below it only, like the load of other processes. A limit above it is
        // there on the strength of one trial, and the tests it admits beyond the start take
        // whatever slots the other limit frees, so saturation from any source sends it back.
        var pressureElsewhere = sample.PressureElsewhere && _limit <= _limits.Initial;
        saturated &= !HeldForOutsideLoad && !pressureElsewhere;

        var gcContended = sample.GcPauseRatio >= GcContentionPauseRatio
            && sample.CpuUtilization >= CpuHeadroomUtilization
            && effectiveOwnShare >= OwnSaturationShare
            && !pressureElsewhere;
        _gcContentionDuration = gcContended ? _gcContentionDuration + sample.Elapsed : TimeSpan.Zero;

        SaturationDuration = saturated ? SaturationDuration + sample.Elapsed : TimeSpan.Zero;
        _saturatedSamples = saturated ? _saturatedSamples + 1 : 0;

        if (saturated || gcContended)
        {
            _lastSaturatedAt = _clock;
        }
    }

    private bool ObservingRejectedLimit => _retryFloor > 0 && _limit == _rejectedFrom && _trial == AdaptiveLimitChange.None;

    // Update the floor as soon as a fresh window closes. FindPressureOwner reads readiness
    // before the next sample, so it must see the same floor as the trial selection.
    private void ObserveRetryMeasurement(double observed)
    {
        if (_rejectedBaseline == 0)
        {
            _rejectedBaseline = observed;
            return;
        }

        var difference = observed - _rejectedBaseline;
        var tolerance = Math.Max(observed, _rejectedBaseline) * SteadyThroughputTolerance;
        if (observed <= 0 || Math.Abs(difference) <= tolerance)
        {
            _shiftedWindows = 0;
            return;
        }

        var direction = Math.Sign(difference);
        _shiftedWindows = Math.Sign(_shiftedWindows) == direction ? _shiftedWindows + direction : direction;
        if (Math.Abs(_shiftedWindows) == WindowsBeforeRetryingReduction)
        {
            ReleaseRetryFloor();
        }
    }

    private void ReleaseRetryFloor()
    {
        _retryFloor = 0;
        EndLoweringRunAt(_limit);
    }

    private AdaptiveDecision? TryRelievePressure(AdaptiveSample sample)
    {
        if (_limit <= _limits.Minimum || _clock < _pressureCooldownUntil)
        {
            return null;
        }

        if (_relievesMemoryPressure && sample.MemoryLoad >= MemoryPressureLoad)
        {
            return LowerForMemoryPressure();
        }

        // A lowering for CPU saturation or GC contention is a trial, so it needs a baseline
        // at this limit to be judged against, and no other trial in progress.
        var cpuTriggered = SaturationDuration >= MinimumCpuSaturationDuration
            && _saturatedSamples >= MinimumPressureSamples;
        var gcTriggered = _gcContentionDuration >= MinimumGcContentionDuration;

        if ((cpuTriggered || gcTriggered)
            && !sample.TrialsBlocked
            && IsReadyToLowerForCpu)
        {
            var judgedByWork = _pooledThroughput <= 0 && _judgesLoweringByCpuTime;
            _saturatedSamples = 0;
            _gcContentionDuration = TimeSpan.Zero;
            _trialJudgedByWork = judgedByWork;

            var currentWork = _workCores > 0 ? _workCores : (sample.OwnCores > 0 ? sample.OwnCores : _coresPerSlotEwma * sample.ActiveSlots);
            if (_workBeforeLowering <= 0 && currentWork > 0)
            {
                _workBeforeLowering = currentWork;
                _workBaselineDuration = _lastWorkDuration > TimeSpan.Zero ? _lastWorkDuration : WorkWindow;
            }

            // From above the starting limit, one step goes no further down than back to it.
            var effectiveFloor = GetEffectiveCpuSaturationFloor();
            var floor = _limit > _limits.Initial ? Math.Max(effectiveFloor, _limits.Initial) : effectiveFloor;
            var lower = LowerBy(CpuDecreaseFactor);

            // Physics-aware step sizing when no prior rejection floor applies (#8003):
            // 1) Heavy GC pause overhead while oversubscribed -> step directly toward 1x cores
            //    (replaces the unreachable _coresPerSlotEwma >= 0.85 check above ProcessorCount).
            // 2) Multi-core tests (each burning > 1.15 cores) -> step toward core-equivalent slots.
            if (_retryFloor == 0 && sample.ActiveSlots > 0)
            {
                var minStep = LowerBy(0.5);
                if (gcTriggered && sample.GcPauseRatio >= 0.25 && _limit > _processorCount)
                {
                    var gcTarget = Math.Max(floor, _processorCount);
                    if (gcTarget < lower)
                    {
                        lower = Math.Max(minStep, gcTarget);
                    }
                }
                else if (_coresPerSlotEwma >= MultiCorePerSlotThreshold)
                {
                    var physicsTarget = Math.Max(floor, (int) Math.Floor(_processorCount / _coresPerSlotEwma));
                    if (physicsTarget < lower)
                    {
                        lower = Math.Max(minStep, physicsTarget);
                    }
                }
            }

            lower = Math.Max(_retryFloor, lower);
            var reason = gcTriggered && !cpuTriggered ? AdaptiveLimitChange.GcContention : AdaptiveLimitChange.CpuSaturation;
            return StartTrial(Math.Max(floor, lower), reason, _pooledThroughput);
        }

        return null;
    }

    /// <summary>
    /// Undoes a raise above the starting limit once this process (or its sibling/child load)
    /// leaves the CPUs busy, or when the raise pushes a previously non-saturated host/container
    /// into sustained saturation. External background CPU spikes are not fast-aborted in 1s so
    /// container-backed suites can complete their throughput/latency verdict (#8003).
    /// </summary>
    private AdaptiveDecision? TryAbortProbe(AdaptiveSample sample)
    {
        // A raise from below the starting limit stops at it, so a limit above it here was
        // raised from the starting limit or higher, and undoing it never goes below.
        if (_trial != AdaptiveLimitChange.Probe || _limit <= _limits.Initial)
        {
            return null;
        }

        var effectiveOwnShare = Math.Max(sample.ProcessCpuUtilization, sample.CollectiveBudgetCpuShare);
        var ownCausedBusy = (sample.CpuStalled || sample.CpuUtilization >= ProbeCpuCeiling)
            && (effectiveOwnShare >= OwnSaturationShare || !sample.ProcessShareCountsChildProcesses);
        var ownContention = sample.GcPauseRatio >= GcContentionPauseRatio
            || (sample.QueueDelay >= QueueDelayLimit && sample.CpuUtilization >= ProbeCpuCeiling);

        if (ownCausedBusy || ownContention)
        {
            _probeBusySamples++;
            _probeExternalBusySamples = 0;

            var requiredSamples = _physicsTrial ? PhysicsProbeAbortSamples : MinimumPressureSamples;
            if (_probeBusySamples < requiredSamples)
            {
                return null;
            }

            _trial = AdaptiveLimitChange.None;
            _physicsTrial = false;
            HoldRaises();
            CountRevertedRaise();
            return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeAborted);
        }

        _probeBusySamples = 0;

        // Cover every baseline the external-load headroom path may probe from (#8003).
        var probeInducedExternalSaturation = sample.CpuUtilization >= SaturatedCpuUtilization
            && _preProbeCpu < ExternalProbingMachineCpuCeiling
            && sample.CpuUtilization - _preProbeCpu >= ExternalProbeCpuJump;
        _probeExternalBusySamples = probeInducedExternalSaturation ? _probeExternalBusySamples + 1 : 0;

        if (_probeExternalBusySamples < ExternalProbeAbortSamples)
        {
            return null;
        }

        _trial = AdaptiveLimitChange.None;
        _physicsTrial = false;
        HoldRaises();
        CountRevertedRaise();
        return ChangeLimit(_limitBeforeTrial, AdaptiveLimitChange.ProbeAbortedForExternalCpu);
    }

    private int LowerBy(double factor) => Math.Max(_limits.Minimum, Math.Min(_limit - 1, (int) (_limit * factor)));

    private AdaptiveDecision LowerForMemoryPressure()
    {
        _retryFloor = 0;
        var lowered = LowerBy(MemoryDecreaseFactor);

        // Halfway back is the highest the limit may return to while the pressure is recent, so
        // repeated pressure closes in on a limit the machine can hold.
        _pressureCap = Math.Max(lowered, (_limit + lowered) / 2);
        _pressureCapUntil = _clock + _memoryHold;
        _pressureCooldownUntil = _clock + PressureCooldown;
        _saturatedSamples = 0;
        _trial = AdaptiveLimitChange.None;
        _physicsTrial = false;
        _belowStartForPart = false;

        // Whatever run of lowerings was in progress is over: the next one is judged
        // against a fresh measurement, of throughput or of CPU time.
        EndLoweringRun();
        _strongGain = false;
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
            EndLoweringRun();
        }
    }

    // Failed raises, kept lowerings and memory pressure each make raises wait. A shorter wait
    // never cuts a longer one short.
    private void HoldRaisesUntil(TimeSpan until) => _raiseHoldUntil = until > _raiseHoldUntil ? until : _raiseHoldUntil;

    private void HoldRaises()
    {
        var maxHold = _kneeReverts >= 2 ? MaximumHold : MaximumRaiseHold;
        HoldRaisesUntil(_clock + _raiseHold);
        _raiseHold = TimeSpan.FromTicks(Math.Min(_raiseHold.Ticks * 2, maxHold.Ticks));
    }

    private static TimeSpan Double(TimeSpan hold) => TimeSpan.FromTicks(Math.Min(hold.Ticks * 2, MaximumHold.Ticks));

    private int RaiseCeiling(AdaptiveSample sample) =>
        Math.Min(Math.Min(_limits.Maximum, _failureCeiling), Math.Min(sample.SharedCeiling, _memoryCeiling));

    private AdaptiveDecision ChangeLimit(int limit, AdaptiveLimitChange change)
    {
        // Restoring a CPU trial can also admit more tests. A rebase only records
        // a limit already applied by the shared budget.
        if (change != AdaptiveLimitChange.None && limit > _limit)
        {
            limit = Math.Max(_limit, Math.Min(limit, _memoryCeiling));
        }

        _shiftedWindows = 0;
        _denseThroughputWindows = 0;
        ResetIdleDemand();
        if (change != AdaptiveLimitChange.NoisyProbe)
        {
            _noisyTrialWindow = TimeSpan.Zero;
        }
        _limit = limit;

        // Not while a raise is on trial: one that reaches the starting limit and is put
        // back leaves the limit where the part put it, and it must still count as that.
        if (_trial == AdaptiveLimitChange.None)
        {
            _belowStartForPart &= limit < _limits.Initial;
        }

        RaiseBlocker = AdaptiveRaiseBlocker.None;
        _lastLimit = 0;
        _pooledThroughput = 0;
        _steadyLimit = 0;

        // With the limit it was measured at: nothing may take it for this limit's.
        _steadyThroughput = 0;
        _settling = true;
        // Physics probes track completions admitted under the new epoch directly, so they only
        // need a short 1s ramp for newly added slots to start rather than discarding up to 15s.
        _settleRemaining = change == AdaptiveLimitChange.PhysicsProbe
            ? MinimumWindow
            : TimeSpan.FromTicks(Math.Min(Math.Max(_averageSlotTime.Ticks, MinimumWindow.Ticks), MaximumSettle.Ticks));
        ResetWork();
        return new AdaptiveDecision(limit, change);
    }

    private AdaptiveDecision NoChange() => new(_limit, AdaptiveLimitChange.None);

    private void Accumulate(AdaptiveSample sample)
    {
        _windowElapsed += sample.Elapsed;
        _windowCompleted += sample.CompletedTests;
        if (sample.CompletedTests > 0)
        {
            _windowCompletionSamples++;
            if (sample.CompletedTests > _windowMaxSampleCompletions)
            {
                _windowMaxSampleCompletions = sample.CompletedTests;
            }
        }

        var sampleEpochCompletions = sample.CurrentEpochCompletions >= 0 ? sample.CurrentEpochCompletions : sample.CompletedTests;
        if (sampleEpochCompletions > 0)
        {
            _windowEpochCompletionSamples++;
            _windowEpochCompleted += sampleEpochCompletions;
            if (sampleEpochCompletions > _windowMaxEpochSampleCompletions)
            {
                _windowMaxEpochSampleCompletions = sampleEpochCompletions;
            }
        }
        _windowCpuSeconds += sample.CpuUtilization * sample.Elapsed.TotalSeconds;
        _windowProcessCpuSeconds += sample.ProcessCpuUtilization * sample.Elapsed.TotalSeconds;
        _windowProcessElapsed += sample.Elapsed;
        _windowProcessShareIncomplete |= !sample.ProcessShareCountsChildProcesses;
        _windowMaxMemoryLoad = Math.Max(_windowMaxMemoryLoad, sample.MemoryLoad);
        _windowOwnCoreSeconds += sample.OwnCores * sample.Elapsed.TotalSeconds;
        _windowGcPauseSeconds += sample.GcPauseRatio * sample.Elapsed.TotalSeconds;
        _windowCollectiveCpuSeconds += sample.CollectiveBudgetCpuShare * sample.Elapsed.TotalSeconds;
        if (sample.LatencyRatio > 0)
        {
            var weight = sample.LatencyRatioSamples > 0 ? sample.LatencyRatioSamples : 1;
            _windowLatencyRatioSum += sample.LatencyRatio * weight;
            _windowLatencyRatioSamples += weight;
        }

        if (sample.RejectOnlyLatencyRatio > 0)
        {
            var weight = sample.RejectOnlyLatencyRatioSamples > 0 ? sample.RejectOnlyLatencyRatioSamples : 1;
            _windowRejectOnlyLatencyRatioSum += sample.RejectOnlyLatencyRatio * weight;
            _windowRejectOnlyLatencyRatioSamples += weight;
        }

        if (sample.SlotTicks > 0)
        {
            _windowSlotTicks += sample.SlotTicks;
            _windowHookTicks += Math.Clamp(sample.HookTicks, 0, sample.SlotTicks);
        }
        else if (sample.HookWaitShare > 0 || sample.CompletedTests > 0)
        {
            _windowHookWaitSum += sample.HookWaitShare;
            _windowHookWaitSamples++;
        }

        if (sample.ActiveSlots > 0)
        {
            _windowActiveSlotSamples++;
        }

        _windowSamples++;
        _windowHadCompetingTrial |= sample.TrialsBlocked;

        if (sample.LimitReached)
        {
            _windowLimitReachedSamples++;
        }

        if (sample.CpuStalled)
        {
            _windowCpuStalledSamples++;
        }

        if (sample.QueueDelay >= QueueDelayLimit)
        {
            _windowQueueDelayedSamples++;
        }
    }

    /// <summary>
    /// Adds the sample to the CPU time measured at this limit. Returns whether that closed a
    /// whole <see cref="WorkWindow"/>.
    /// </summary>
    private bool AccumulateWork(AdaptiveSample sample)
    {
        _workWindowHadCompetingTrial |= sample.TrialsBlocked;
        _workCompleted += sample.CompletedTests;
        _workElapsed += sample.Elapsed;
        _workCoreSeconds += sample.OwnCores * sample.Elapsed.TotalSeconds;

        if (_workElapsed < WorkWindow)
        {
            return false;
        }

        _workCores = _workCoreSeconds / _workElapsed.TotalSeconds;
        _workLimit = _limit;
        _sparseWorkWindow = _workCompleted < MinimumWindowCompletions;
        _lastWorkDuration = _workElapsed;
        if (_rejectedByWork && ObservingRejectedLimit)
        {
            // Another limiter can change CPU use during any sample in this window.
            // Such a window interrupts the streak of comparable measurements.
            ObserveRetryMeasurement(_workWindowHadCompetingTrial ? 0 : _workCores);
        }

        ResetWorkWindow();
        return true;
    }

    // CPU time measured under one limit says nothing about another.
    private void ResetWork()
    {
        _workCores = 0;
        _workLimit = 0;
        ResetWorkWindow();
    }

    private void ResetWorkWindow()
    {
        _workWindowHadCompetingTrial = false;
        _workCompleted = 0;
        _workElapsed = TimeSpan.Zero;
        _workCoreSeconds = 0;
    }

    // Long enough to average over at least two tests per slot, so a mix of short and long
    // tests does not read as a change in throughput. Tests too long for that close the window
    // at the maximum instead.
    private bool IsWindowComplete()
        => _windowElapsed >= MaximumWindow
           || (_windowElapsed >= MinimumWindow && _windowElapsed >= _noisyTrialWindow && _windowCompleted >= Math.Max(MinimumWindowCompletions, _limit * 2L));

    private void ResetIdleDemand()
    {
        _idleDemandTime = TimeSpan.Zero;
        _idleDemandCompletions = 0;
        _idleDemandWindows = 0;
    }

    private void ResetWindow()
    {
        _windowElapsed = TimeSpan.Zero;
        _windowCompleted = 0;
        _windowEpochCompleted = 0;
        _windowMaxSampleCompletions = 0;
        _windowMaxEpochSampleCompletions = 0;
        _windowCompletionSamples = 0;
        _windowEpochCompletionSamples = 0;
        _windowCpuSeconds = 0;
        _windowProcessCpuSeconds = 0;
        _windowProcessElapsed = TimeSpan.Zero;
        _windowProcessShareIncomplete = false;
        _windowMaxMemoryLoad = 0;
        _windowOwnCoreSeconds = 0;
        _windowGcPauseSeconds = 0;
        _windowCollectiveCpuSeconds = 0;
        _windowLatencyRatioSum = 0;
        _windowLatencyRatioSamples = 0;
        _windowRejectOnlyLatencyRatioSum = 0;
        _windowRejectOnlyLatencyRatioSamples = 0;
        _windowHookWaitSum = 0;
        _windowHookWaitSamples = 0;
        _windowSlotTicks = 0;
        _windowHookTicks = 0;
        _windowActiveSlotSamples = 0;
        _windowSamples = 0;
        _windowLimitReachedSamples = 0;
        _windowCpuStalledSamples = 0;
        _windowQueueDelayedSamples = 0;
        _windowHadCompetingTrial = false;
        _windowFailed = 0;
    }
}
