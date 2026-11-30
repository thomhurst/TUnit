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
    public void Add(
        TimeSpan elapsed,
        double machineCpuUtilization,
        double processCpuUtilization,
        AdaptiveRaiseBlocker raiseBlocker,
        bool heldForOutsideLoad,
        double? childProcessCpuUtilization = null,
        ParallelismBottleneck bottleneck = ParallelismBottleneck.SessionLimit,
        string? limiter = null)
    {
        if (childProcessCpuUtilization is { } childProcessCpu)
        {
            _childProcessesMeasured += elapsed;
            _childProcessCpuSeconds += childProcessCpu * elapsed.TotalSeconds;
        }

        _sampledTime += elapsed;
        _machineCpuSeconds += machineCpuUtilization * elapsed.TotalSeconds;
        _processCpuSeconds += processCpuUtilization * elapsed.TotalSeconds;
        _timeByBottleneck[(int) bottleneck] += elapsed;

        if (bottleneck == ParallelismBottleneck.SessionLimit)
        {
            // The reason counts only while tests wait for the limit. The rest of the time
            // the limit holds nothing back, and a reason for not raising it would mislead:
            // "the CPUs have no headroom" over a run that was mostly idle (#7915). And the
            // policy's reason is from its last whole window, so "fewer tests were ready"
            // cannot explain a sample in which tests are waiting.
            if (raiseBlocker != AdaptiveRaiseBlocker.LimitNotReached)
            {
                _timeNotRaising[(int) raiseBlocker] += elapsed;
            }

            _cpuSecondsWhileWaiting += machineCpuUtilization * elapsed.TotalSeconds;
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

        return new AdaptiveRunStatistics(
            _machineCpuSeconds / _sampledTime.TotalSeconds,
            _processCpuSeconds / _sampledTime.TotalSeconds,
            _heldForOutsideLoad,
            AdaptiveParallelismSummary.MostCommon(_timeNotRaising),
            _childProcessesMeasured,
            _childProcessesMeasured > TimeSpan.Zero ? _childProcessCpuSeconds / _childProcessesMeasured.TotalSeconds : 0)
        {
            Sampled = _sampledTime,
            WaitedForLimit = waitedForLimit,
            CpuUtilizationWhileWaiting = waitedForLimit > TimeSpan.Zero ? _cpuSecondsWhileWaiting / waitedForLimit.TotalSeconds : 0,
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

    // CPUs less busy than this have room for more tests that use them.
    internal const double IdleCpuUtilization = 0.5;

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
        AdaptiveRunStatistics? statistics = null)
    {
        var summary = new StringBuilder("Adaptive parallelism: the parallel test limit ");
        AppendLimit(summary, startLimit, currentLimit, lowestLimit, highestLimit, changes, changesPutBack);

        if (statistics is { } run && run.Sampled > TimeSpan.Zero)
        {
            AppendBottleneck(summary, run);
        }

        return summary.ToString();
    }

    /// <summary>
    /// Where a limit went, as the end of a sentence that names it: "stayed at 8." or
    /// "went from 8 to 18 (lowest 6, highest 27, 12 changes, 5 put back)."
    /// </summary>
    internal static void AppendLimit(StringBuilder text, int startLimit, int currentLimit, int lowestLimit, int highestLimit, int changes, int changesPutBack)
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

        text.Append(" (lowest ").Append(lowestLimit).Append(", highest ").Append(highestLimit);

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

    // One sentence, for whatever held tests back the longest.
    private static void AppendBottleneck(StringBuilder summary, AdaptiveRunStatistics run)
    {
        var longest = Max(run.WaitedForLimit, run.WaitedForLimiter, run.NotInParallel, run.WaitedForKeys);
        var total = FormatDuration(run.RunTime > TimeSpan.Zero ? run.RunTime : run.Sampled);

        if (longest.Ticks < run.Sampled.Ticks * NotableShare)
        {
            summary.Append(" Tests seldom waited for it: fewer were ready to run than it allows.");
            return;
        }

        if (longest == run.NotInParallel)
        {
            summary.Append(" For ").Append(FormatDuration(longest)).Append(" of ").Append(total)
                .Append(", tests marked [NotInParallel] ran one at a time, which no limit changes.");
        }
        else if (longest == run.WaitedForKeys)
        {
            summary.Append(" For ").Append(FormatDuration(longest)).Append(" of ").Append(total)
                .Append(", tests waited for a [NotInParallel] key");

            if (run.MostWaitedKey is { } key)
            {
                summary.Append(" (\"").Append(key).Append("\" the most)");
            }

            summary.Append(", which no limit changes.");
        }
        else if (longest == run.WaitedForLimiter)
        {
            summary.Append(" For ").Append(FormatDuration(longest)).Append(" of ").Append(total)
                .Append(", tests waited for ");

            if (run.MostWaitedLimiter is not { } limiter)
            {
                summary.Append("a [ParallelLimiter]");
            }
            else if (run.LimitersWaitedFor > 1)
            {
                // The time is the total over all of them, so it is not given to one.
                summary.Append(run.LimitersWaitedFor).Append(" [ParallelLimiter] limits (").Append(limiter).Append(" the most)");
            }
            else
            {
                summary.Append("[ParallelLimiter] ").Append(limiter);
            }

            summary.Append(", not for this limit.");
        }
        else
        {
            summary.Append(" Tests waited for it for ").Append(FormatDuration(longest)).Append(" of ").Append(total)
                .Append(CultureInfo.InvariantCulture, $", with the CPUs {run.CpuUtilizationWhileWaiting * 100:0}% busy");

            if (run.MostCommonRaiseBlocker != AdaptiveRaiseBlocker.None)
            {
                summary.Append("; it was not raised mostly because ").Append(Describe(run.MostCommonRaiseBlocker));
            }

            summary.Append('.');

            // Raises that bring nothing on a machine with idle CPUs mean the tests wait for
            // something this limit does not control and TUnit cannot see: a lock or a
            // semaphore taken in a hook, a shared fixture, a service that is slow to answer.
            if (run.CpuUtilizationWhileWaiting < IdleCpuUtilization
                && run.MostCommonRaiseBlocker is AdaptiveRaiseBlocker.WaitingAfterFailedRaise or AdaptiveRaiseBlocker.ExplorationBudget)
            {
                summary.Append(" The tests are probably waiting on something other than the CPUs or this limit, such as a lock, a fixture or an external service.");
            }
        }
    }

    /// <summary>
    /// The figures behind the summary line: how long the run spent at each limit and how
    /// busy the machine was.
    /// </summary>
    internal static string FormatDetails(IEnumerable<KeyValuePair<int, TimeSpan>> timeAtLimit, AdaptiveRunStatistics? statistics)
    {
        var details = new StringBuilder("Adaptive parallelism details: time at each limit: ");

        var first = true;
        foreach (var entry in timeAtLimit)
        {
            if (!first)
            {
                details.Append(", ");
            }

            first = false;
            details.Append(entry.Key).Append(" for ").Append(FormatDuration(entry.Value));
        }

        if (statistics is not { } run)
        {
            return details.ToString();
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

        if (run.HeldForOutsideLoad > TimeSpan.Zero)
        {
            details.Append(". For ").Append(FormatDuration(run.HeldForOutsideLoad))
                .Append(" the CPUs were saturated while this process and its child processes used less than half of them, so the limit was not lowered");
        }

        return details.Append('.').ToString();
    }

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
            or AdaptiveLimitChange.ProbeRevertedForFailures
            or AdaptiveLimitChange.LowerReverted
            or AdaptiveLimitChange.LowerNotJudged;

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
        _ => blocker.ToString(),
    };

    internal static string Describe(AdaptiveLimitChange change) => change switch
    {
        AdaptiveLimitChange.Probe => "trying more tests at once",
        AdaptiveLimitChange.ProbeReverted => "the last raise did not improve throughput",
        AdaptiveLimitChange.ProbeAborted => "the last raise left the CPUs busy",
        AdaptiveLimitChange.ProbeRevertedForFailures => "tests failed after the last raise; the limit will not go higher again in this run",
        AdaptiveLimitChange.Recovery => "pressure eased",
        AdaptiveLimitChange.MemoryPressure => "memory pressure",
        AdaptiveLimitChange.CpuSaturation => "CPUs saturated; checking that fewer tests cost nothing",
        AdaptiveLimitChange.LowerReverted => "the lower limit cost throughput or left CPU time unused",
        AdaptiveLimitChange.LowerNotJudged => "the tests that were running outlasted the measurement, so the lower limit could not be judged",
        AdaptiveLimitChange.TrialAbandoned => "the number of tests the session runs at once changed during the measurement",
        _ => change.ToString(),
    };

    private static TimeSpan Max(TimeSpan a, TimeSpan b, TimeSpan c, TimeSpan d)
    {
        var max = a > b ? a : b;
        max = c > max ? c : max;
        return d > max ? d : max;
    }
}
#endif
