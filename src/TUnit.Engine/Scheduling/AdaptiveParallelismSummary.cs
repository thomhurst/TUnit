#if NET
using System.Globalization;
using System.Text;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// What kept more tests from running at once at one moment of the run.
/// </summary>
internal enum ParallelismBottleneck
{
    /// <summary>Nothing: fewer tests were ready to run than the limits allow.</summary>
    None,

    /// <summary>Tests waited for a slot of the session-wide limit.</summary>
    SessionLimit,

    /// <summary>Tests waited for a [ParallelLimiter] while the session-wide limit had room.</summary>
    Limiter,

    /// <summary>The tests marked [NotInParallel] without a key were running, one at a time.</summary>
    NotInParallel,

    /// <summary>Tests waited for a [NotInParallel] key while the session-wide limit had room.</summary>
    NotInParallelKey,
}

/// <summary>
/// Adds up what each sample measured. Not thread-safe.
/// </summary>
internal sealed class AdaptiveRunTotals
{
    private readonly TimeSpan[] _timeNotRaising = new TimeSpan[AdaptiveParallelismSummary.RaiseBlockerCount];
    private readonly TimeSpan[] _timeByBottleneck = new TimeSpan[Enum.GetValues<ParallelismBottleneck>().Length];
    private Dictionary<string, TimeSpan>? _timeByLimiter;
    private TimeSpan _sampledTime;
    private double _machineCpuSeconds;
    private double _processCpuSeconds;
    private double _cpuSecondsWhileWaiting;
    private readonly double[] _cpuSecondsNotRaising = new double[AdaptiveParallelismSummary.RaiseBlockerCount];

    // Over the samples charged to "the CPUs had no headroom" only: what the machine used and
    // what this process and its child processes used, to say whose load it was at those times.
    private double _machineCpuSecondsWhileBusy;
    private double _ownCpuSecondsWhileBusy;

    // Whether, in the latest sample in which tests waited for the limit, "the CPUs had no
    // headroom" was still the policy's reason while they had it. Any later reason, or a
    // change of the limit, means a measurement has ended since.
    private bool _cpuBusyReasonIsStale;

    // Whether the policy ever gave a reason for not raising, in any sample.
    private bool _measurementsCompleted;
    private bool _waitedWithLimitNotReached;
    private TimeSpan _busyWhileWaiting;
    private TimeSpan _heldForOutsideLoad;
    private TimeSpan _childProcessesMeasured;
    private double _childProcessCpuSeconds;

    /// <param name="elapsed">How long the sample covers.</param>
    /// <param name="machineCpuUtilization">Share of the machine's CPU capacity in use, 0 to 1.</param>
    /// <param name="processCpuUtilization">Share of the machine's CPU capacity that this process used, 0 to 1.</param>
    /// <param name="raiseBlocker">Why the limit was not being raised, if anything stood in the way.</param>
    /// <param name="heldForOutsideLoad">Whether saturated CPUs were left alone because other processes caused the load.</param>
    /// <param name="childProcessCpuUtilization">Share of the machine's CPU capacity that this process's child processes used, 0 to 1, or <c>null</c> when it was not read for this sample.</param>
    /// <param name="bottleneck">What kept more tests from running at once.</param>
    /// <param name="limiter">The name of the limiter tests waited for, when that is the bottleneck.</param>
    /// <param name="decisionCpuUtilization">
    /// The CPU figure the limit is decided from, 0 to 1, when it differs from the machine's:
    /// a process held to a quota, or bound to some of the processors, can be at its own
    /// limit on a machine that is mostly idle.
    /// </param>
    /// <param name="cpuBusy">Whether the CPUs had no headroom in this sample.</param>
    /// <param name="policyBusy">Whether the policy was settling or measuring a trial in this sample.</param>
    public void Add(
        TimeSpan elapsed,
        double machineCpuUtilization,
        double processCpuUtilization,
        AdaptiveRaiseBlocker raiseBlocker,
        bool heldForOutsideLoad,
        double? childProcessCpuUtilization = null,
        ParallelismBottleneck bottleneck = ParallelismBottleneck.SessionLimit,
        string? limiter = null,
        double? decisionCpuUtilization = null,
        bool cpuBusy = true,
        bool policyBusy = false)
    {
        var cpuForDecision = decisionCpuUtilization ?? machineCpuUtilization;

        if (childProcessCpuUtilization is { } childProcessCpu)
        {
            _childProcessesMeasured += elapsed;
            _childProcessCpuSeconds += childProcessCpu * elapsed.TotalSeconds;
        }

        _sampledTime += elapsed;
        _machineCpuSeconds += machineCpuUtilization * elapsed.TotalSeconds;
        _processCpuSeconds += processCpuUtilization * elapsed.TotalSeconds;
        _timeByBottleneck[(int) bottleneck] += elapsed;

        // Any other reason means a measurement has ended since the one that found the CPUs
        // busy, whether or not tests wait for the limit in this sample.
        if (raiseBlocker != AdaptiveRaiseBlocker.CpuBusy)
        {
            _cpuBusyReasonIsStale = false;
        }

        // The policy gives a reason only when a measurement has ended.
        _measurementsCompleted |= raiseBlocker != AdaptiveRaiseBlocker.None;

        if (bottleneck == ParallelismBottleneck.SessionLimit)
        {
            // The reason counts only while tests wait for the limit. The rest of the time
            // the limit holds nothing back, and a reason for not raising it would mislead:
            // "the CPUs have no headroom" over a run that was mostly idle (#7915). And the
            // policy's reason is from its last whole window, so "fewer tests were ready"
            // cannot explain a sample in which tests are waiting.
            // Nor can "the CPUs had no headroom" explain a sample in which they have it:
            // the tests that fill the slots may have gone from computing to waiting since.
            _cpuBusyReasonIsStale = raiseBlocker == AdaptiveRaiseBlocker.CpuBusy && !cpuBusy;

            if (_cpuBusyReasonIsStale)
            {
                // Charged to nothing.
            }
            else if (raiseBlocker == AdaptiveRaiseBlocker.LimitNotReached)
            {
                _waitedWithLimitNotReached = true;
            }
            else
            {
                _timeNotRaising[(int) raiseBlocker] += elapsed;
                _cpuSecondsNotRaising[(int) raiseBlocker] += cpuForDecision * elapsed.TotalSeconds;

                if (raiseBlocker == AdaptiveRaiseBlocker.CpuBusy)
                {
                    // Child processes are read from the moment the CPUs are nearly
                    // saturated while this process alone uses little, their first reading
                    // comes a sample or two later, and a reading can fail. Without one,
                    // the whole load of the sample counts as this process's own: the
                    // line names other programs only when what was read leaves no doubt,
                    // whatever the unread samples held.
                    var own = childProcessCpuUtilization is { } children
                        ? processCpuUtilization + children
                        : Math.Max(processCpuUtilization, machineCpuUtilization);

                    _machineCpuSecondsWhileBusy += machineCpuUtilization * elapsed.TotalSeconds;
                    _ownCpuSecondsWhileBusy += own * elapsed.TotalSeconds;
                }
            }

            _cpuSecondsWhileWaiting += cpuForDecision * elapsed.TotalSeconds;

            if (policyBusy)
            {
                _busyWhileWaiting += elapsed;
            }
        }
        else if (bottleneck == ParallelismBottleneck.Limiter && limiter is not null)
        {
            _timeByLimiter ??= [];
            _timeByLimiter[limiter] = _timeByLimiter.GetValueOrDefault(limiter) + elapsed;
        }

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

        string? limiter = null;

        if (_timeByLimiter is not null)
        {
            var longest = TimeSpan.Zero;

            foreach (var entry in _timeByLimiter)
            {
                if (entry.Value > longest)
                {
                    (limiter, longest) = (entry.Key, entry.Value);
                }
            }
        }

        var waitedForLimit = _timeByBottleneck[(int) ParallelismBottleneck.SessionLimit];
        var mostCommonBlocker = AdaptiveParallelismSummary.MostCommon(_timeNotRaising);
        var blockedFor = _timeNotRaising[(int) mostCommonBlocker];

        return new AdaptiveRunStatistics(
            _machineCpuSeconds / _sampledTime.TotalSeconds,
            _processCpuSeconds / _sampledTime.TotalSeconds,
            _heldForOutsideLoad,
            mostCommonBlocker,
            _childProcessesMeasured,
            _childProcessesMeasured > TimeSpan.Zero ? _childProcessCpuSeconds / _childProcessesMeasured.TotalSeconds : 0)
        {
            Sampled = _sampledTime,
            WaitedForLimit = waitedForLimit,
            CpuUtilizationWhileWaiting = waitedForLimit > TimeSpan.Zero ? _cpuSecondsWhileWaiting / waitedForLimit.TotalSeconds : 0,
            CpuUtilizationWhileBlocked = mostCommonBlocker != AdaptiveRaiseBlocker.None && blockedFor > TimeSpan.Zero
                ? _cpuSecondsNotRaising[(int) mostCommonBlocker] / blockedFor.TotalSeconds
                : 0,
            OutsideLoadWhileCpuBusy = _machineCpuSecondsWhileBusy > 0
                && _ownCpuSecondsWhileBusy < _machineCpuSecondsWhileBusy * AdaptiveParallelismPolicy.OwnSaturationShare,
            CpuBusyWhenLastMeasured = _cpuBusyReasonIsStale,
            MeasurementsCompleted = _measurementsCompleted,
            WaitedWithLimitNotReached = _waitedWithLimitNotReached,
            BusyWhileWaiting = _busyWhileWaiting,
            WaitedForLimiter = _timeByBottleneck[(int) ParallelismBottleneck.Limiter],
            MostWaitedLimiter = limiter,
            LimitersWaitedFor = _timeByLimiter?.Count ?? 0,
            NotInParallel = _timeByBottleneck[(int) ParallelismBottleneck.NotInParallel],
            WaitedForKeys = _timeByBottleneck[(int) ParallelismBottleneck.NotInParallelKey],
        };
    }
}

/// <summary>
/// What the controller measured over the whole run, for its summary.
/// </summary>
/// <param name="MachineCpuUtilization">Average share of the machine's CPU capacity in use, 0 to 1.</param>
/// <param name="ProcessCpuUtilization">Average share of the machine's CPU capacity that this process used, 0 to 1, without its child processes.</param>
/// <param name="HeldForOutsideLoad">How long the CPUs were saturated while this process and its child processes used too small a share of them to lower the limit.</param>
/// <param name="MostCommonRaiseBlocker">The reason that kept the limit from being raised for the longest, of the time tests waited for it.</param>
/// <param name="ChildProcessesMeasured">How long the CPU use of this process's child processes was read for.</param>
/// <param name="ChildProcessCpuUtilization">Average share of the machine's CPU capacity that the child processes used over that time, 0 to 1.</param>
internal readonly record struct AdaptiveRunStatistics(
    double MachineCpuUtilization,
    double ProcessCpuUtilization,
    TimeSpan HeldForOutsideLoad,
    AdaptiveRaiseBlocker MostCommonRaiseBlocker,
    TimeSpan ChildProcessesMeasured = default,
    double ChildProcessCpuUtilization = 0)
{
    /// <summary>How long the run was measured for: what the waits below are shares of.</summary>
    public TimeSpan Sampled { get; init; }

    /// <summary>
    /// How long the run lasted, with the time before measuring began. It is the duration
    /// the reader sees next to the summary, so the summary gives waits "of" this. Whether a
    /// wait is worth a sentence is still decided against <see cref="Sampled"/>, the time
    /// it was measured over. <see cref="Sampled"/> when not set.
    /// </summary>
    public TimeSpan RunTime { get; init; }

    /// <summary>How long tests waited for a slot of the session-wide limit.</summary>
    public TimeSpan WaitedForLimit { get; init; }

    /// <summary>Average share of the machine's CPU capacity in use over that time, 0 to 1.</summary>
    public double CpuUtilizationWhileWaiting { get; init; }

    /// <summary>
    /// Average CPU use, 0 to 1, over the time <see cref="MostCommonRaiseBlocker"/> kept the
    /// limit from being raised. 0 when nothing did.
    /// </summary>
    public double CpuUtilizationWhileBlocked { get; init; }

    /// <summary>
    /// Whether, over the time the CPUs had no headroom while tests waited for the limit,
    /// this process and its child processes used less than half of what was in use.
    /// </summary>
    public bool OutsideLoadWhileCpuBusy { get; init; }

    /// <summary>
    /// Whether, the last time tests waited for the limit, the policy's reason was still "the
    /// CPUs had no headroom" while they had it: a measurement found them busy, the tests
    /// have changed since, and no measurement has ended after that.
    /// </summary>
    public bool CpuBusyWhenLastMeasured { get; init; }

    /// <summary>
    /// Whether any measurement ended during the run, whatever tests were waiting for then.
    /// </summary>
    public bool MeasurementsCompleted { get; init; }

    /// <summary>
    /// Whether tests waited for the limit while the latest completed window reported
    /// <see cref="AdaptiveRaiseBlocker.LimitNotReached"/> (intermittent demand).
    /// </summary>
    public bool WaitedWithLimitNotReached { get; init; }

    /// <summary>
    /// How long tests waited for the limit while the controller was actively settling or
    /// measuring a trial.
    /// </summary>
    public TimeSpan BusyWhileWaiting { get; init; }

    /// <summary>
    /// Peak rolling GC stop-the-world pause overhead observed during the run, 0 to 1.
    /// </summary>
    public double PeakGcPauseRatio { get; init; }

    /// <summary>
    /// Window span that produced <see cref="PeakGcPauseRatio"/> (between 5s and 10s), or zero when unset.
    /// </summary>
    public TimeSpan PeakGcPauseWindow { get; init; }

    /// <summary>
    /// Limit where the run spent the most time when it differs from the final limit and
    /// accounts for a substantial share of the run, or <c>null</c> otherwise.
    /// </summary>
    public int? ModalLimit { get; init; }

    /// <summary>How many upward probes were put back because they did not improve throughput.</summary>
    public int ProbeReverts { get; init; }

    /// <summary>How long tests waited for a [ParallelLimiter] while the session-wide limit had room.</summary>
    public TimeSpan WaitedForLimiter { get; init; }

    /// <summary>The limiter they waited for the longest.</summary>
    public string? MostWaitedLimiter { get; init; }

    /// <summary>How many limiters they waited for.</summary>
    public int LimitersWaitedFor { get; init; }

    /// <summary>How long the tests marked [NotInParallel] without a key ran, one at a time.</summary>
    public TimeSpan NotInParallel { get; init; }

    /// <summary>How long tests waited for a [NotInParallel] key while the session-wide limit had room.</summary>
    public TimeSpan WaitedForKeys { get; init; }

    /// <summary>The key they waited for the longest.</summary>
    public string? MostWaitedKey { get; init; }

    /// <summary>How many keys they waited for.</summary>
    public int KeysWaitedFor { get; init; }

    /// <summary>Share of test slot time spent inside [Before(Test)] hooks, 0 to 1.</summary>
    public double HookWaitShare { get; init; }

    /// <summary>Total time tests spent inside [Before(Test)] hooks.</summary>
    public TimeSpan HookWaitTime { get; init; }

    /// <summary>Class whose [Before(Test)] hook accumulated the most wait time.</summary>
    public string? TopHookClass { get; init; }
}

/// <summary>
/// The text adaptive parallelism writes when the run ends.
/// </summary>
/// <remarks>
/// The first line is short enough for a CI log and says what most held the run back, because
/// that is what a reader acts on: a limit that tests did not wait for is not worth tuning.
/// The figures behind it go on a second line.
/// </remarks>
internal static class AdaptiveParallelismSummary
{
    // Below this share of the run, a bottleneck is not worth a sentence.
    internal const double NotableShare = 0.1;

    // From this share of the run, what held tests back second-longest gets a clause too: a
    // third of a run spent in [NotInParallel] tests matters to a reader whose tests waited
    // for the limit a little longer than that.
    internal const double SecondaryShare = 0.2;

    // CPUs less busy than this have room for more tests that use them.
    internal const double IdleCpuUtilization = AdaptiveParallelismPolicy.IdleCpuUtilization;

    // Two CPU figures closer than this are the same figure to a reader.
    private const double NotableCpuDifference = 0.1;

    internal static int RaiseBlockerCount { get; } = Enum.GetValues<AdaptiveRaiseBlocker>().Length;

    /// <summary>
    /// The line that ends the run: where the limit went, and what held the run back the most.
    /// </summary>
    internal static string Format(
        int startLimit,
        int currentLimit,
        int lowestLimit,
        int highestLimit,
        int changes,
        int changesPutBack,
        AdaptiveRunStatistics? statistics = null,
        string? processName = null, AdaptiveLimitChange belowStartCause = AdaptiveLimitChange.None)
    {
        var summary = new StringBuilder("Adaptive parallelism");
        TestProcessName.AppendTo(summary, processName).Append(": the parallel test limit ");
        AppendLimit(summary, startLimit, currentLimit, lowestLimit, highestLimit, changes, changesPutBack, statistics?.ModalLimit);

        if (currentLimit < startLimit
            && belowStartCause is AdaptiveLimitChange.MemoryPressure or AdaptiveLimitChange.CpuSaturation or AdaptiveLimitChange.GcContention or AdaptiveLimitChange.ContentionFailureBackoff or AdaptiveLimitChange.SharedBudgetCap or AdaptiveLimitChange.ProjectedMemoryCap)
        {
            summary.Append(belowStartCause switch
            {
                AdaptiveLimitChange.MemoryPressure => " Memory pressure lowered the limit below its start.",
                AdaptiveLimitChange.GcContention => " GC pause overhead lowered the limit below its start.",
                AdaptiveLimitChange.ContentionFailureBackoff => " Contention failures lowered the limit below its start.",
                AdaptiveLimitChange.ProjectedMemoryCap => " The estimated memory needed by more tests capped the limit below its start.",
                AdaptiveLimitChange.SharedBudgetCap => " Collective CPU load across sibling test processes capped the limit below its start.",
                _ => " CPU saturation lowered the limit below its start.",
            });
        }

        if (statistics is { } run && run.Sampled > TimeSpan.Zero)
        {
            AppendBottleneck(summary, run, raised: currentLimit > startLimit, triedHigher: highestLimit > startLimit, moved: changes > 0);
        }
        else if (changes == 0)
        {
            // Without it the line gives no reason at all, and reads as if one were missing.
            summary.Append(" The run was too short to measure.");
        }

        return summary.ToString();
    }

    /// <summary>
    /// Where a limit went, as the end of a sentence that names it: "stayed at 8." or
    /// "went from 8 to 18 (lowest 6, highest 27, 12 changes, 5 put back)."
    /// </summary>
    internal static void AppendLimit(StringBuilder text, int startLimit, int currentLimit, int lowestLimit, int highestLimit, int changes, int changesPutBack, int? modalLimit = null)
    {
        // The range as well as the count: a limit can move without a change of the policy's
        // own, when this process's part of a shared budget shrinks.
        if (changes == 0 && lowestLimit == highestLimit && currentLimit == startLimit)
        {
            text.Append("stayed at ").Append(currentLimit).Append('.');
            return;
        }

        if (currentLimit == startLimit)
        {
            text.Append("moved and ended back at ").Append(currentLimit);
        }
        else
        {
            text.Append("went from ").Append(startLimit).Append(" to ").Append(currentLimit);
        }

        text.Append(" (");
        if (modalLimit is { } modal && modal != currentLimit)
        {
            text.Append("mostly at ").Append(modal).Append(", ");
        }

        text.Append("lowest ").Append(lowestLimit).Append(", highest ").Append(highestLimit);

        if (changes > 0)
        {
            text.Append(", ").Append(changes).Append(changes == 1 ? " change" : " changes");
        }

        if (changesPutBack > 0)
        {
            text.Append(", ").Append(changesPutBack).Append(" put back");
        }

        text.Append(").");
    }

    // One sentence for whatever held tests back the longest, and a clause for the runner-up
    // when that is a fair share of the run too.
    private static void AppendBottleneck(StringBuilder summary, AdaptiveRunStatistics run, bool raised, bool triedHigher, bool moved)
    {
        // In the order that decides a tie: what no limit changes comes first.
        ReadOnlySpan<(ParallelismBottleneck Kind, TimeSpan Time)> bottlenecks =
        [
            (ParallelismBottleneck.NotInParallel, run.NotInParallel),
            (ParallelismBottleneck.NotInParallelKey, run.WaitedForKeys),
            (ParallelismBottleneck.Limiter, run.WaitedForLimiter),
            (ParallelismBottleneck.SessionLimit, run.WaitedForLimit),
        ];

        var longest = 0;

        for (var i = 1; i < bottlenecks.Length; i++)
        {
            if (bottlenecks[i].Time > bottlenecks[longest].Time)
            {
                longest = i;
            }
        }

        var second = -1;

        for (var i = 0; i < bottlenecks.Length; i++)
        {
            if (i != longest && (second < 0 || bottlenecks[i].Time > bottlenecks[second].Time))
            {
                second = i;
            }
        }

        var (kind, time) = bottlenecks[longest];

        if (time.Ticks < run.Sampled.Ticks * NotableShare)
        {
            summary.Append(" Tests seldom waited for it: fewer were ready to run than it allows.");
            return;
        }

        if (!IsNotable(time, run, NotableShare))
        {
            // A fair share of a measurement that lasted a second or two: tests did wait,
            // so "seldom" would be wrong, and "for 0s" says nothing.
            summary.Append(" The run was too short to measure.");
            return;
        }

        var total = FormatDuration(run.RunTime > TimeSpan.Zero ? run.RunTime : run.Sampled);

        if (kind == ParallelismBottleneck.SessionLimit)
        {
            AppendWaitForLimit(summary, run, time, total, raised, triedHigher, moved);
        }
        else
        {
            summary.Append(" For ").Append(FormatDuration(time)).Append(" of ").Append(total).Append(", ");
            AppendHeldBack(summary, kind, run);

            summary.Append(kind == ParallelismBottleneck.Limiter ? ", not for this limit." : ", which no limit changes.");
        }

        if (IsNotable(bottlenecks[second].Time, run, SecondaryShare))
        {
            summary.Append(" Also, for ").Append(FormatDuration(bottlenecks[second].Time)).Append(", ");
            AppendHeldBack(summary, bottlenecks[second].Kind, run);
            summary.Append('.');
        }
    }

    // A wait is worth a sentence from a share of the measured run, and from a second: "for
    // 0s of 3s" says nothing.
    private static bool IsNotable(TimeSpan time, AdaptiveRunStatistics run, double share)
        => time.Ticks >= run.Sampled.Ticks * share && Math.Round(time.TotalSeconds) >= 1;

    // What held tests back, as a clause: "tests waited for the [NotInParallel] key "Db"".
    private static void AppendHeldBack(StringBuilder summary, ParallelismBottleneck kind, AdaptiveRunStatistics run)
    {
        switch (kind)
        {
            case ParallelismBottleneck.NotInParallel:
                summary.Append("tests marked [NotInParallel] ran one at a time");
                break;

            case ParallelismBottleneck.NotInParallelKey when run.MostWaitedKey is { } key && run.KeysWaitedFor > 1:
                summary.Append("tests waited for a [NotInParallel] key (\"").Append(key).Append("\" the most)");
                break;

            case ParallelismBottleneck.NotInParallelKey when run.MostWaitedKey is { } key:
                summary.Append("tests waited for the [NotInParallel] key \"").Append(key).Append('"');
                break;

            case ParallelismBottleneck.NotInParallelKey:
                summary.Append("tests waited for a [NotInParallel] key");
                break;

            case ParallelismBottleneck.Limiter when run.MostWaitedLimiter is { } limiter && run.LimitersWaitedFor > 1:
                // The time is the total over all of them, so it is not given to one.
                summary.Append("tests waited for ").Append(run.LimitersWaitedFor).Append(" [ParallelLimiter] limits (").Append(limiter).Append(" the most)");
                break;

            case ParallelismBottleneck.Limiter when run.MostWaitedLimiter is { } limiter:
                summary.Append("tests waited for [ParallelLimiter] ").Append(limiter);
                break;

            case ParallelismBottleneck.Limiter:
                summary.Append("tests waited for a [ParallelLimiter]");
                break;

            default:
                summary.Append("tests waited for this limit");
                break;
        }
    }

    private static void AppendWaitForLimit(StringBuilder summary, AdaptiveRunStatistics run, TimeSpan waited, string total, bool raised, bool triedHigher, bool moved)
    {
        var invariant = CultureInfo.InvariantCulture;

        summary.Append(" Tests waited for it for ").Append(FormatDuration(waited)).Append(" of ").Append(total)
            .Append(invariant, $", with the CPUs {run.CpuUtilizationWhileWaiting * 100:0}% busy");

        // When the details line will also print a much higher whole-run average CPU
        // (e.g. containers busy during setup vs idle during waits), clarify the scope (#8003).
        if (moved && run.MachineCpuUtilization - run.CpuUtilizationWhileWaiting >= 0.25)
        {
            summary.Append(" during that wait");
        }

        var blocker = run.MostCommonRaiseBlocker;

        if (blocker == AdaptiveRaiseBlocker.None && run.CpuBusyWhenLastMeasured)
        {
            // Measurements did complete, and the last one found the CPUs busy. The tests
            // went from computing to waiting after it, and no measurement has ended since.
            summary.Append("; the CPUs had no headroom when it was last measured, and no measurement completed after they went idle.");
        }
        else if (blocker == AdaptiveRaiseBlocker.None && (moved || run.MeasurementsCompleted))
        {
            // Distinguish active settling/trials, intermittent demand, and incomplete windows
            // without falsely blaming completion count when LimitNotReached excluded a window (#7915).
            var mostlyBusy = run.BusyWhileWaiting.Ticks * 2 >= waited.Ticks && run.BusyWhileWaiting > TimeSpan.Zero;
            if (mostlyBusy)
            {
                summary.Append(run.CpuUtilizationWhileWaiting >= AdaptiveParallelismPolicy.CpuHeadroomUtilization
                    ? "; CPUs had little headroom while the controller was measuring a limit change."
                    : "; the controller was settling or measuring a limit change during most of this wait.");
            }
            else if (run.WaitedWithLimitNotReached)
            {
                summary.Append(run.CpuUtilizationWhileWaiting >= AdaptiveParallelismPolicy.CpuHeadroomUtilization
                    ? "; CPUs had little headroom during the wait, and demand was too intermittent across measurement windows to try a raise."
                    : "; demand was too intermittent across measurement windows to try a raise.");
            }
            else
            {
                summary.Append(run.CpuUtilizationWhileWaiting >= AdaptiveParallelismPolicy.CpuHeadroomUtilization
                    ? "; CPUs had little headroom during the wait, and the policy did not have enough comparable headroom across measurement windows to raise the limit."
                    : "; the policy did not have enough comparable headroom across measurement windows to raise the limit.");
            }
        }
        else if (blocker == AdaptiveRaiseBlocker.None)
        {
            // No measurement ended: a raise is tried only on throughput that has been
            // measured twice, and a short run, or one of slow tests, never gets that far.
            summary.Append(run.CpuUtilizationWhileWaiting >= AdaptiveParallelismPolicy.CpuHeadroomUtilization
                ? "; CPUs had little headroom during the wait, and too few measurements completed to try a raise."
                : "; too few measurements completed to try a raise.");
        }
        else
        {
            // "Further" after a kept raise; "again" after a tried-and-reverted raise so
            // "moved and ended back at 8 (highest 10) ... it was not raised" never contradicts (#8003).
            summary.Append(raised
                    ? "; it was not raised further mostly because "
                    : triedHigher
                        ? "; it was not raised again mostly because "
                        : "; it was not raised mostly because ")
                .Append(Describe(blocker));

            if (blocker == AdaptiveRaiseBlocker.CpuBusy)
            {
                // The average over the whole wait can be far below the figure at the times
                // that counted: a suite that saturates the CPUs for half of it and idles
                // for the rest is "42% busy" and had no headroom all the same.
                if (run.CpuUtilizationWhileBlocked - run.CpuUtilizationWhileWaiting >= NotableCpuDifference)
                {
                    summary.Append(invariant, $" ({run.CpuUtilizationWhileBlocked * 100:0}% busy at those times)");
                }

                // Containers and other programs are not this process's load, and nothing
                // else in the line says where a busy machine's load came from.
                if (run.OutsideLoadWhileCpuBusy)
                {
                    summary.Append("; most of their load came from other processes or containers");
                }
            }
            else if (blocker == AdaptiveRaiseBlocker.GcPressure && run.PeakGcPauseRatio > 0)
            {
                // Always carry the measured GC figure inline so "stayed at N" headlines (which
                // omit the details line) back up GC claims with a number (#7915).
                if (run.PeakGcPauseWindow > TimeSpan.Zero)
                {
                    summary.Append(invariant, $" (peak {run.PeakGcPauseRatio * 100:0}% over {FormatDuration(run.PeakGcPauseWindow)})");
                }
                else
                {
                    summary.Append(invariant, $" (peak {run.PeakGcPauseRatio * 100:0}%)");
                }
            }

            summary.Append('.');
        }

        // Idle CPUs, every slot taken and no raise that helps mean the tests wait for
        // something this limit does not control and TUnit cannot see: a lock or a semaphore
        // taken in a hook, a shared fixture, a service that is slow to answer. A raise that
        // failed says so, and so does throughput that never settles, or too few tests
        // finishing to measure, when the CPUs have nothing to do. Those two only for a limit
        // that did not end higher than it began: a raise that was kept shows that tests did
        // wait for the limit.
        var raisesBroughtNothing = blocker is AdaptiveRaiseBlocker.WaitingAfterFailedRaise or AdaptiveRaiseBlocker.ExplorationBudget;
        var nothingToMeasure = !raised && blocker is AdaptiveRaiseBlocker.ThroughputNotSteady or AdaptiveRaiseBlocker.TooFewTests;
        var repeatedFlatRaises = run.ProbeReverts >= 2;

        if (run.CpuUtilizationWhileWaiting < IdleCpuUtilization && run.HookWaitShare >= 0.35 && Math.Round(run.HookWaitTime.TotalSeconds) >= 1)
        {
            var hookSource = string.IsNullOrEmpty(run.TopHookClass) ? "[Before(Test)] hooks" : $"[Before(Test)] hooks ({run.TopHookClass} the most)";
            summary.Append(" Tests spent ").Append(FormatDuration(run.HookWaitTime))
                .Append(" waiting inside ").Append(hookSource)
                .Append("; if a hook holds a lock or SemaphoreSlim, consider [ParallelLimiter<T>] instead.");
        }
        else if (run.CpuUtilizationWhileWaiting < IdleCpuUtilization && repeatedFlatRaises && raised)
        {
            summary.Append(" Further raises were put back with idle CPUs; the tests are probably capped by a shared or external bottleneck.");
        }
        else if (run.CpuUtilizationWhileWaiting < IdleCpuUtilization && (raisesBroughtNothing || repeatedFlatRaises || nothingToMeasure || blocker is AdaptiveRaiseBlocker.HookWait or AdaptiveRaiseBlocker.LatencyInflation))
        {
            summary.Append(" The tests are probably waiting on something other than the CPUs or this limit, such as a lock, a fixture or an external service.");
        }
    }

    /// <summary>
    /// The figures behind the summary line: how long the run spent at each limit, what
    /// changed it and how busy the machine was.
    /// </summary>
    /// <param name="timeAtLimit">How long the run spent at each limit.</param>
    /// <param name="statistics">What was measured over the run.</param>
    /// <param name="changesByKind">How many changes of each <see cref="AdaptiveLimitChange"/> were made, indexed by it.</param>
    /// <param name="finalLimit">The limit the run ended at.</param>
    /// <param name="processName">The test process the line is from.</param>
    internal static string FormatDetails(
        IEnumerable<KeyValuePair<int, TimeSpan>> timeAtLimit,
        AdaptiveRunStatistics? statistics,
        IReadOnlyList<int>? changesByKind = null,
        int? finalLimit = null,
        string? processName = null)
    {
        var details = new StringBuilder("Adaptive parallelism details");
        TestProcessName.AppendTo(details, processName).Append(": time at each limit: ");

        var first = true;
        foreach (var entry in timeAtLimit)
        {
            var endedThere = entry.Key == finalLimit;
            var none = Math.Round(entry.Value.TotalSeconds) < 1;

            // A limit the run only passed through says nothing. The one it ended at does,
            // even then: the first line names it, and a change made as the last tests
            // finished never took effect.
            if (none && !endedThere)
            {
                continue;
            }

            if (!first)
            {
                details.Append(", ");
            }

            first = false;
            details.Append(entry.Key);

            if (none)
            {
                details.Append(" as the run ended");
            }
            else
            {
                details.Append(" for ").Append(FormatDuration(entry.Value));
            }
        }

        if (first)
        {
            details.Append("none for a second or more");
        }

        AppendChanges(details, changesByKind);

        if (statistics is not { } run)
        {
            return details.Append('.').ToString();
        }

        var invariant = CultureInfo.InvariantCulture;

        // Both CPU figures, because the limit is read differently on a machine that other
        // processes keep busy.
        details.Append(invariant, $". The machine's CPUs were {run.MachineCpuUtilization * 100:0}% busy on average, and this process alone used {run.ProcessCpuUtilization * 100:0}% of them");

        // Child processes are read only while the figure can change a decision, so there is
        // no average over the whole run to give.
        if (run.ChildProcessesMeasured > TimeSpan.Zero)
        {
            details.Append(invariant, $". Its child processes used {run.ChildProcessCpuUtilization * 100:0}% over the ")
                .Append(FormatDuration(run.ChildProcessesMeasured))
                .Append(" they were measured");
        }

        // "So the limit was not lowered" next to a limit that went down for another reason
        // read as a contradiction (#7915): say what the time was, and what it was not a reason for.
        if (Math.Round(run.HeldForOutsideLoad.TotalSeconds) >= 1)
        {
            details.Append(". For ").Append(FormatDuration(run.HeldForOutsideLoad))
                .Append(" the CPUs were saturated mostly by other processes or containers (this process and its child processes used less than half of them), which is no reason to lower the limit");
        }

        return details.Append('.').ToString();
    }

    // The order a reader follows a limit in: raises and what became of them, then lowerings.
    private static readonly AdaptiveLimitChange[] ChangeOrder =
    [
        AdaptiveLimitChange.Probe,
        AdaptiveLimitChange.PhysicsProbe,
        AdaptiveLimitChange.NoisyProbe,
        AdaptiveLimitChange.ProbeReverted,
        AdaptiveLimitChange.ProbeAborted,
        AdaptiveLimitChange.ProbeAbortedForExternalCpu,
        AdaptiveLimitChange.ProbeRevertedForFailures,
        AdaptiveLimitChange.CpuSaturation,
        AdaptiveLimitChange.GcContention,
        AdaptiveLimitChange.ContentionFailureBackoff,
        AdaptiveLimitChange.LowerReverted,
        AdaptiveLimitChange.LowerRevertedForCpuTime,
        AdaptiveLimitChange.LowerLostMeasurement,
        AdaptiveLimitChange.LowerCpuMeasurementChanged,
        AdaptiveLimitChange.LowerNotJudged,
        AdaptiveLimitChange.MemoryPressure,
        AdaptiveLimitChange.Recovery,
        AdaptiveLimitChange.IdleRecovery,
        AdaptiveLimitChange.PartOutgrown,
        AdaptiveLimitChange.ProjectedMemoryCap,
        AdaptiveLimitChange.SharedBudgetCap,
        AdaptiveLimitChange.TrialAbandoned,
    ];

    // Why the limit moved, and why it was put back: the first line counts the changes, and
    // a reader of "lowest 2" wants to know what took it there (#7915).
    private static void AppendChanges(StringBuilder details, IReadOnlyList<int>? changesByKind)
    {
        if (changesByKind is null)
        {
            return;
        }

        var first = true;

        foreach (var change in ChangeOrder)
        {
            var count = (int) change < changesByKind.Count ? changesByKind[(int) change] : 0;

            if (count == 0)
            {
                continue;
            }

            details.Append(first ? ". Changes: " : ", ").Append(count).Append("x ").Append(DescribeCounted(change));
            first = false;
        }
    }

    // Each reads after a count: "3x raised to try more tests".
    private static string DescribeCounted(AdaptiveLimitChange change) => change switch
    {
        AdaptiveLimitChange.Probe => "raised to try more tests",
        AdaptiveLimitChange.PhysicsProbe => "raised from CPU/memory headroom to try more tests",
        AdaptiveLimitChange.NoisyProbe => "tried a higher limit despite variable throughput (tests were queued and CPU use was low)",
        AdaptiveLimitChange.ProbeReverted => "raise put back for no gain in throughput",
        AdaptiveLimitChange.ProbeAborted => "raise put back because it left the CPUs busy",
        AdaptiveLimitChange.ProbeAbortedForExternalCpu => "raise put back because adding tests pushed machine or container CPUs to saturation",
        AdaptiveLimitChange.ProbeRevertedForFailures => "raise put back after tests failed",
        // Not "that its own tests saturated": above the starting limit, saturated CPUs
        // send the limit back whoever uses them.
        AdaptiveLimitChange.CpuSaturation => "lowered for saturated CPUs",
        AdaptiveLimitChange.GcContention => "lowered for high GC pause overhead",
        AdaptiveLimitChange.ContentionFailureBackoff => "lowered after timeout or contention failures",
        AdaptiveLimitChange.LowerReverted => "lowering put back because fewer tests completed per second",
        AdaptiveLimitChange.LowerRevertedForCpuTime => "lowering put back because the tests used less CPU capacity",
        AdaptiveLimitChange.LowerCpuMeasurementChanged => "lowering put back because CPU time could no longer be compared",
        AdaptiveLimitChange.LowerLostMeasurement => "lowering put back because queued test throughput could no longer be measured",
        AdaptiveLimitChange.LowerNotJudged => "lowering put back because it could not be judged",
        AdaptiveLimitChange.MemoryPressure => "lowered for memory pressure",
        AdaptiveLimitChange.Recovery => "raised back after pressure eased",
        AdaptiveLimitChange.IdleRecovery => "raised back promptly after CPUs went idle while tests waited",
        AdaptiveLimitChange.PartOutgrown => "raised from its part of the shared budget",
        AdaptiveLimitChange.ProjectedMemoryCap => "capped for projected memory use",
        AdaptiveLimitChange.SharedBudgetCap => "capped for collective CPU load across sibling test processes",
        AdaptiveLimitChange.TrialAbandoned => "trial dropped when its part of the shared budget changed",
        _ => change.ToString(),
    };

    internal static AdaptiveRaiseBlocker MostCommon(TimeSpan[] timeNotRaising)
    {
        // From 1: index 0 is the time when nothing stood in the way of a raise.
        var mostCommon = 0;

        for (var i = 1; i < timeNotRaising.Length; i++)
        {
            if (timeNotRaising[i] > (mostCommon == 0 ? TimeSpan.Zero : timeNotRaising[mostCommon]))
            {
                mostCommon = i;
            }
        }

        return (AdaptiveRaiseBlocker) mostCommon;
    }

    internal static bool IsPutBack(AdaptiveLimitChange change)
        => change is AdaptiveLimitChange.ProbeReverted
            or AdaptiveLimitChange.ProbeAborted
            or AdaptiveLimitChange.ProbeAbortedForExternalCpu
            or AdaptiveLimitChange.ProbeRevertedForFailures
            or AdaptiveLimitChange.LowerReverted
            or AdaptiveLimitChange.LowerRevertedForCpuTime
            or AdaptiveLimitChange.LowerCpuMeasurementChanged
            or AdaptiveLimitChange.LowerLostMeasurement
            or AdaptiveLimitChange.LowerNotJudged;

    internal static string DescribeMeasurement(AdaptiveLimitChange change, AdaptiveParallelismPolicy policy)
    {
        var unit = change switch
        {
            AdaptiveLimitChange.LowerReverted => "tests/s",
            AdaptiveLimitChange.LowerRevertedForCpuTime => "cores",
            _ => null,
        };
        var measurement = policy.LastRejectedMeasurement;
        return unit is null ? string.Empty : string.Create(CultureInfo.InvariantCulture,
            $" Baseline {measurement.Baseline:0.##} {unit} over {measurement.BaselineDuration.TotalSeconds:0.##}s, observed {measurement.Observed:0.##} {unit} over {measurement.Duration.TotalSeconds:0.##}s.");
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        var seconds = (long) Math.Round(duration.TotalSeconds);
        return seconds < 60
            ? string.Create(CultureInfo.InvariantCulture, $"{seconds}s")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}m {seconds % 60}s");
    }

    // Each reads as the end of "it was not raised mostly because ...".
    internal static string Describe(AdaptiveRaiseBlocker blocker) => blocker switch
    {
        AdaptiveRaiseBlocker.LimitNotReached => "fewer tests were ready to run than it allows",
        AdaptiveRaiseBlocker.TooFewTests => "too few tests finished to measure throughput",
        AdaptiveRaiseBlocker.ThroughputNotSteady => "throughput kept changing between measurements",
        AdaptiveRaiseBlocker.CpuBusy => "the CPUs had no headroom",
        AdaptiveRaiseBlocker.MemoryBusy => "memory had no headroom",
        AdaptiveRaiseBlocker.WaitingAfterFailedRaise => "an earlier raise did not help, or memory was short",
        AdaptiveRaiseBlocker.KeepingLowerLimit => "a lower limit cost no throughput and the CPUs had been saturated",
        AdaptiveRaiseBlocker.AtMaximum => "it was at the highest limit allowed",
        AdaptiveRaiseBlocker.LimiterTrial => "another limit was being tried",
        AdaptiveRaiseBlocker.PinnedAfterFailures => "tests failed after an earlier raise",
        AdaptiveRaiseBlocker.ExplorationBudget => "earlier changes were put back, and more trials would cost the run time",
        AdaptiveRaiseBlocker.HookWait => "tests spent most of their slot time waiting inside [Before(Test)] hooks",
        AdaptiveRaiseBlocker.LatencyInflation => "raising the limit inflated per-test latency on a downstream resource",
        AdaptiveRaiseBlocker.GcPressure => "GC pause overhead was high",
        _ => blocker.ToString(),
    };

    internal static string Describe(AdaptiveLimitChange change) => change switch
    {
        AdaptiveLimitChange.Probe => "trying more tests at once",
        AdaptiveLimitChange.PhysicsProbe => "CPU and memory headroom available; trying more tests at once",
        AdaptiveLimitChange.NoisyProbe => "trying a higher limit despite variable throughput (queued tests, low CPU use, comparing pooled throughput)",
        AdaptiveLimitChange.ProbeReverted => "the last raise did not improve throughput",
        AdaptiveLimitChange.ProbeAborted => "the last raise left the CPUs busy",
        AdaptiveLimitChange.ProbeAbortedForExternalCpu => "adding tests pushed machine or container CPUs to saturation",
        AdaptiveLimitChange.ProbeRevertedForFailures => "tests failed after the last raise; the limit will not go higher again in this run",
        AdaptiveLimitChange.Recovery => "pressure eased",
        AdaptiveLimitChange.IdleRecovery => "CPUs went idle while tests waited for a slot",
        AdaptiveLimitChange.MemoryPressure => "memory pressure",
        AdaptiveLimitChange.CpuSaturation => "CPUs saturated; checking that fewer tests cost nothing",
        AdaptiveLimitChange.GcContention => "high GC pause overhead while CPUs were busy",
        AdaptiveLimitChange.ContentionFailureBackoff => "timeout or resource-contention failure detected",
        AdaptiveLimitChange.LowerReverted => "the lower limit completed fewer tests per second",
        AdaptiveLimitChange.LowerRevertedForCpuTime => "the lower limit used less CPU capacity",
        AdaptiveLimitChange.LowerCpuMeasurementChanged => "the CPU-time measurement no longer covered comparable work",
        AdaptiveLimitChange.LowerLostMeasurement => "queued test throughput could no longer be measured at the lower limit",
        AdaptiveLimitChange.LowerNotJudged => "the tests that were running outlasted the measurement, so the lower limit could not be judged",
        AdaptiveLimitChange.TrialAbandoned => "the number of tests the session runs at once changed during the measurement",
        AdaptiveLimitChange.PartOutgrown => "tests wait for the limit, and the busy CPUs are not the doing of the test processes that share the budget",
        AdaptiveLimitChange.ProjectedMemoryCap => "more tests would risk exhausting memory",
        AdaptiveLimitChange.SharedBudgetCap => "sibling test processes collectively saturated the CPUs",
        _ => change.ToString(),
    };
}
#endif
