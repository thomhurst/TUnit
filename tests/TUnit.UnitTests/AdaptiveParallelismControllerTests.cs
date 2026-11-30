#if NET
using TUnit.Core.Logging;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveParallelismControllerTests
{
    [Test]
    public async Task Does_Not_Start_For_A_Fixed_Limit()
    {
        using var controller = AdaptiveParallelismController.Start(new MaxParallelismLimiter(() => 4), new NullLogger());

        await Assert.That(controller).IsNull();
    }

    [Test]
    public async Task Reports_The_Limit_When_It_Stops()
    {
        var logger = new RecordingLogger();
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 4, Minimum: 1, Maximum: 8));

        var controller = AdaptiveParallelismController.Start(limiter, logger);
        await Assert.That(controller).IsNotNull();

        controller!.Dispose();
        controller.Dispose();

        // One summary for the two calls. Its wording depends on whether the host was under
        // enough pressure to move the limit while the controller ran.
        var summaries = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => x.Message).ToArray();
        await Assert.That(summaries).HasSingleItem();
        await Assert.That(summaries[0]).StartsWith("Adaptive parallelism: the parallel test limit ");
    }

    [Test]
    public async Task Reports_An_Adaptive_Limiter_When_The_Session_Limit_Is_Fixed()
    {
        var logger = new RecordingLogger();
        var lockProvider = new TUnit.Core.ParallelLimitLockProvider();

        using (AdaptiveParallelismController.Start(new MaxParallelismLimiter(() => 4), logger, lockProvider))
        {
            // The first test behind the limiter is what starts the controller's thread.
            lockProvider.GetLock(new ThreeToNine());
        }

        // A fixed session-wide limit has nothing to report, and neither has a limiter that
        // never moved and that no test waited for.
        await Assert.That(logger.Messages.Where(x => x.Level == LogLevel.Information)).IsEmpty();
    }

    [Test]
    public async Task Reports_Nothing_Without_An_Adaptive_Limiter_When_The_Session_Limit_Is_Fixed()
    {
        var logger = new RecordingLogger();

        using (AdaptiveParallelismController.Start(new MaxParallelismLimiter(() => 4), logger, new TUnit.Core.ParallelLimitLockProvider()))
        {
        }

        await Assert.That(logger.Messages).IsEmpty();
    }

    [Test]
    public async Task Summary_Of_A_Limit_That_Never_Moved_Is_One_Sentence()
    {
        var summary = AdaptiveParallelismSummary.Format(36, 36, 36, 36, changes: 0, changesPutBack: 0);

        await Assert.That(summary).IsEqualTo("Adaptive parallelism: the parallel test limit stayed at 36.");
    }

    [Test]
    public async Task Summary_Says_Where_The_Limit_Went_And_How_Many_Changes_Were_Put_Back()
    {
        // The Redis client report in #7915: 8 at the start, 18 at the end.
        await Assert.That(AdaptiveParallelismSummary.Format(8, 18, 6, 27, changes: 12, changesPutBack: 5))
            .IsEqualTo("Adaptive parallelism: the parallel test limit went from 8 to 18 (lowest 6, highest 27, 12 changes, 5 put back).");

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 6, 8, changes: 2, changesPutBack: 1))
            .IsEqualTo("Adaptive parallelism: the parallel test limit moved and ended back at 8 (lowest 6, highest 8, 2 changes, 1 put back).");

        await Assert.That(AdaptiveParallelismSummary.Format(16, 24, 16, 24, changes: 1, changesPutBack: 0))
            .IsEqualTo("Adaptive parallelism: the parallel test limit went from 16 to 24 (lowest 16, highest 24, 1 change).");
    }

    [Test]
    public async Task Summary_Of_A_Limit_That_A_Shared_Budget_Moved_Does_Not_Say_It_Stayed()
    {
        // No change of the policy's own, but this process's part of the budget went from 8 to 4.
        await Assert.That(AdaptiveParallelismSummary.Format(8, 4, 4, 8, changes: 0, changesPutBack: 0))
            .IsEqualTo("Adaptive parallelism: the parallel test limit went from 8 to 4 (lowest 4, highest 8).");

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 4, 8, changes: 0, changesPutBack: 0))
            .IsEqualTo("Adaptive parallelism: the parallel test limit moved and ended back at 8 (lowest 4, highest 8).");
    }

    [Test]
    public async Task Summary_Does_Not_Give_One_Limiter_The_Time_Tests_Waited_For_Several()
    {
        var statistics = new AdaptiveRunStatistics(0.3, 0.16, TimeSpan.Zero, AdaptiveRaiseBlocker.None)
        {
            Sampled = TimeSpan.FromSeconds(20),
            WaitedForLimiter = TimeSpan.FromSeconds(10),
            MostWaitedLimiter = "Hosts",
            LimitersWaitedFor = 2,
        };

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "For 10s of 20s, tests waited for 2 [ParallelLimiter] limits (Hosts the most), not for this limit.");
    }

    [Test]
    public async Task Summary_Names_Tests_That_Ran_One_At_A_Time_When_They_Held_The_Run_Back()
    {
        // The Dekaf unit test report in #7915: 44 of 109 seconds had one test running, and
        // the summary said "the CPUs have no headroom" at 38% CPU.
        var statistics = new AdaptiveRunStatistics(0.38, 0.36, TimeSpan.Zero, AdaptiveRaiseBlocker.CpuBusy)
        {
            Sampled = TimeSpan.FromSeconds(109),
            NotInParallel = TimeSpan.FromSeconds(44),
            WaitedForLimit = TimeSpan.FromSeconds(30),
            CpuUtilizationWhileWaiting = 0.97,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 12, 6, 12, changes: 5, changesPutBack: 2, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit went from 8 to 12 (lowest 6, highest 12, 5 changes, 2 put back). "
            + "For 44s of 1m 49s, tests marked [NotInParallel] ran one at a time, which no limit changes.");
    }

    [Test]
    public async Task Summary_Names_The_Key_That_Tests_Waited_For_The_Longest()
    {
        // The Dekaf resilience report in #7915: one keyed chain ran alone for 94% of 11 minutes.
        var statistics = new AdaptiveRunStatistics(0.32, 0.03, TimeSpan.Zero, AdaptiveRaiseBlocker.LimitNotReached)
        {
            Sampled = TimeSpan.FromSeconds(650),
            WaitedForKeys = TimeSpan.FromSeconds(611),
            MostWaitedKey = "Resilience",
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "For 10m 11s of 10m 50s, tests waited for a [NotInParallel] key (\"Resilience\" the most), which no limit changes.");
    }

    [Test]
    public async Task Summary_Names_The_Limiter_That_Tests_Waited_For_Instead_Of_The_Session_Limit()
    {
        // The ModularPipelines report in #7915: an assembly-wide limiter at 2 bound the run.
        var statistics = new AdaptiveRunStatistics(0.3, 0.16, TimeSpan.Zero, AdaptiveRaiseBlocker.None)
        {
            Sampled = TimeSpan.FromSeconds(159),
            WaitedForLimiter = TimeSpan.FromSeconds(150),
            MostWaitedLimiter = "PipelineTestParallelLimit",
            LimitersWaitedFor = 1,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "For 2m 30s of 2m 39s, tests waited for [ParallelLimiter] PipelineTestParallelLimit, not for this limit.");
    }

    [Test]
    public async Task Summary_Gives_The_Cpu_Use_While_Tests_Waited_For_The_Limit_Not_The_Average()
    {
        // The Relayer report in #7915: containers kept the CPUs saturated for the whole run.
        var statistics = new AdaptiveRunStatistics(0.6, 0.05, TimeSpan.FromSeconds(242), AdaptiveRaiseBlocker.CpuBusy)
        {
            Sampled = TimeSpan.FromSeconds(242),
            WaitedForLimit = TimeSpan.FromSeconds(240),
            CpuUtilizationWhileWaiting = 1.0,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 4m 0s of 4m 2s, with the CPUs 100% busy; it was not raised mostly because the CPUs had no headroom.");
    }

    [Test]
    public async Task Summary_Points_Away_From_The_Limit_When_Raises_Bring_Nothing_On_An_Idle_Machine()
    {
        // The Dekaf consumer group report in #7915: a semaphore taken in a [Before(Test)]
        // hook let four tests run, whatever the limit.
        var statistics = new AdaptiveRunStatistics(0.34, 0.03, TimeSpan.Zero, AdaptiveRaiseBlocker.WaitingAfterFailedRaise)
        {
            Sampled = TimeSpan.FromSeconds(182),
            WaitedForLimit = TimeSpan.FromSeconds(165),
            CpuUtilizationWhileWaiting = 0.34,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 12, changes: 2, changesPutBack: 1, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit moved and ended back at 8 (lowest 8, highest 12, 2 changes, 1 put back). "
            + "Tests waited for it for 2m 45s of 3m 2s, with the CPUs 34% busy; it was not raised mostly because an earlier raise did not help, or memory was short. "
            + "The tests are probably waiting on something other than the CPUs or this limit, such as a lock, a fixture or an external service.");
    }

    [Test]
    public async Task Summary_Of_A_Run_Where_Tests_Seldom_Waited_Never_Blames_The_Machine()
    {
        // Reports in #7915 of "the CPUs have no headroom" on a machine that was 13% busy.
        var statistics = new AdaptiveRunStatistics(0.13, 0.05, TimeSpan.FromSeconds(1), AdaptiveRaiseBlocker.CpuBusy)
        {
            Sampled = TimeSpan.FromSeconds(180),
            WaitedForLimit = TimeSpan.FromSeconds(4),
            CpuUtilizationWhileWaiting = 0.96,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests seldom waited for it: fewer were ready to run than it allows.");
    }

    [Test]
    public async Task Summary_Decides_Whether_A_Wait_Matters_Against_The_Time_It_Was_Measured_Over()
    {
        // A 6 s run: 2 s of warm-up and 4 s measured, in which tests waited 0.55 s for the
        // limit. That is 14% of the time measured, though under a tenth of the whole run.
        var statistics = new AdaptiveRunStatistics(0.5, 0.4, TimeSpan.Zero, AdaptiveRaiseBlocker.TooFewTests)
        {
            Sampled = TimeSpan.FromSeconds(4),
            RunTime = TimeSpan.FromSeconds(6),
            WaitedForLimit = TimeSpan.FromSeconds(0.55),
            CpuUtilizationWhileWaiting = 0.5,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics);

        // Given "of" the whole run, which is the duration the reader sees next to it.
        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 1s of 6s, with the CPUs 50% busy; it was not raised mostly because too few tests finished to measure throughput.");
    }

    [Test]
    public async Task Summary_Is_Short_Enough_For_A_Ci_Log()
    {
        // The lines in #7915 ran past 600 characters, and CI log viewers cut them off.
        var statistics = new AdaptiveRunStatistics(0.6, 0.05, TimeSpan.FromSeconds(242), AdaptiveRaiseBlocker.KeepingLowerLimit)
        {
            Sampled = TimeSpan.FromSeconds(3599),
            WaitedForLimit = TimeSpan.FromSeconds(3598),
            CpuUtilizationWhileWaiting = 1.0,
        };

        var summary = AdaptiveParallelismSummary.Format(128, 256, 100, 512, changes: 120, changesPutBack: 110, statistics);

        await Assert.That(summary.Length).IsLessThan(300);
    }

    [Test]
    public async Task Details_Report_The_Time_At_Each_Limit_And_Cpu_Use()
    {
        var timeAtLimit = new SortedDictionary<int, TimeSpan>
        {
            [8] = TimeSpan.FromSeconds(190.4),
            [4] = TimeSpan.FromSeconds(12.2),
            [6] = TimeSpan.FromSeconds(30),
        };

        var statistics = new AdaptiveRunStatistics(
            MachineCpuUtilization: 0.984,
            ProcessCpuUtilization: 0.12,
            HeldForOutsideLoad: TimeSpan.FromSeconds(200),
            MostCommonRaiseBlocker: AdaptiveRaiseBlocker.CpuBusy,
            ChildProcessesMeasured: TimeSpan.FromSeconds(130),
            ChildProcessCpuUtilization: 0.61);

        await Assert.That(AdaptiveParallelismSummary.FormatDetails(timeAtLimit, statistics)).IsEqualTo(
            "Adaptive parallelism details: time at each limit: 4 for 12s, 6 for 30s, 8 for 3m 10s. "
            + "The machine's CPUs were 98% busy on average, and this process alone used 12% of them. "
            + "Its child processes used 61% over the 2m 10s they were measured. "
            + "For 3m 20s the CPUs were saturated while this process and its child processes used less than half of them, so the limit was not lowered.");
    }

    [Test]
    public async Task Details_Leave_Out_What_Did_Not_Happen()
    {
        var statistics = new AdaptiveRunStatistics(0.4, 0.35, TimeSpan.Zero, AdaptiveRaiseBlocker.None);

        var details = AdaptiveParallelismSummary.FormatDetails(
            new SortedDictionary<int, TimeSpan> { [16] = TimeSpan.FromSeconds(2), [24] = TimeSpan.FromSeconds(9) }, statistics);

        await Assert.That(details).IsEqualTo(
            "Adaptive parallelism details: time at each limit: 16 for 2s, 24 for 9s. "
            + "The machine's CPUs were 40% busy on average, and this process alone used 35% of them.");
    }

    [Test]
    public async Task Totals_Average_Child_Process_Cpu_Use_Over_The_Samples_That_Read_It()
    {
        var totals = new AdaptiveRunTotals();

        totals.Add(TimeSpan.FromSeconds(6), 0.5, 0.1, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false);
        totals.Add(TimeSpan.FromSeconds(1), 1.0, 0.1, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, childProcessCpuUtilization: 0.8);
        totals.Add(TimeSpan.FromSeconds(3), 1.0, 0.1, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, childProcessCpuUtilization: 0.4);

        var statistics = totals.ToStatistics()!.Value;

        await Assert.That(statistics.ChildProcessesMeasured).IsEqualTo(TimeSpan.FromSeconds(4));
        await Assert.That(statistics.ChildProcessCpuUtilization).IsEqualTo(0.5).Within(0.0001);
    }

    [Test]
    public async Task Totals_Count_A_Reason_For_Not_Raising_Only_While_Tests_Wait_For_The_Limit()
    {
        var totals = new AdaptiveRunTotals();

        // Half a minute of tests running one at a time, during which the policy's latest
        // reason happens to be the CPUs: nothing waited for the limit, so it does not count.
        totals.Add(TimeSpan.FromSeconds(30), 0.25, 0.2, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.NotInParallel);
        totals.Add(TimeSpan.FromSeconds(5), 0.9, 0.8, AdaptiveRaiseBlocker.TooFewTests, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.SessionLimit);

        // Tests wait for the limit while the policy's reason, from its last whole window, is
        // that fewer were ready: the wait counts, the reason cannot explain it.
        totals.Add(TimeSpan.FromSeconds(9), 0.9, 0.8, AdaptiveRaiseBlocker.LimitNotReached, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.SessionLimit);
        totals.Add(TimeSpan.FromSeconds(8), 0.1, 0.1, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.Limiter, limiter: "Hosts");
        totals.Add(TimeSpan.FromSeconds(2), 0.1, 0.1, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.Limiter, limiter: "Databases");
        totals.Add(TimeSpan.FromSeconds(3), 0.1, 0.1, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.NotInParallelKey);

        var statistics = totals.ToStatistics()!.Value;

        await Assert.That(statistics.Sampled).IsEqualTo(TimeSpan.FromSeconds(57));
        await Assert.That(statistics.MostCommonRaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.TooFewTests);
        await Assert.That(statistics.WaitedForLimit).IsEqualTo(TimeSpan.FromSeconds(14));
        await Assert.That(statistics.LimitersWaitedFor).IsEqualTo(2);
        await Assert.That(statistics.CpuUtilizationWhileWaiting).IsEqualTo(0.9).Within(0.0001);
        await Assert.That(statistics.NotInParallel).IsEqualTo(TimeSpan.FromSeconds(30));
        await Assert.That(statistics.WaitedForLimiter).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(statistics.MostWaitedLimiter).IsEqualTo("Hosts");
        await Assert.That(statistics.WaitedForKeys).IsEqualTo(TimeSpan.FromSeconds(3));
    }

    [Test]
    [Arguments("Debug", LogLevel.Debug)]
    [Arguments(" trace ", LogLevel.Trace)]
    [Arguments("NONE", LogLevel.None)]
    public async Task Log_Level_Environment_Variable_Names_A_Level(string value, LogLevel expected)
    {
        await Assert.That(TUnit.Engine.CommandLineProviders.LogLevelCommandProvider.ParseEnvironmentLogLevel(value)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("verbose")]
    [Arguments("99")]
    // Enum.TryParse would accept both of these: a number that names a level, and a list.
    [Arguments("1")]
    [Arguments("Error, Debug")]
    public async Task Log_Level_Environment_Variable_Is_Ignored_When_It_Names_No_Level(string? value)
    {
        await Assert.That(TUnit.Engine.CommandLineProviders.LogLevelCommandProvider.ParseEnvironmentLogLevel(value)).IsNull();
    }

    [Test]
    // One process on an 8-processor machine: both capacities are the same.
    [Arguments(2.0, 8.0, 8, 0.99, false, 0.25)]
    [Arguments(6.0, 8.0, 8, 0.99, false, 0.75)]
    // A quota of a quarter of a processor that throttles: the process is the whole cause.
    [Arguments(0.25, 0.25, 8, 0.05, true, 1.0)]
    // A quota of two processors on a host that other tenants saturate.
    [Arguments(1.5, 2.0, 8, 0.99, false, 0.1875)]
    // Bound to two of eight processors and using both, on a host that is otherwise idle.
    [Arguments(2.0, 2.0, 8, 0.25, false, 1.0)]
    // Throttled along with other processes that share the quota.
    [Arguments(0.5, 2.0, 8, 0.3, true, 0.25)]
    public async Task Process_Share_Is_Of_The_Capacity_That_Ran_Out(
        double cores, double ownCapacity, int machineCpuCount, double machineCpuUtilization, bool throttled, double expected)
    {
        var share = AdaptiveParallelismController.GetProcessShare(cores, ownCapacity, machineCpuCount, machineCpuUtilization, throttled);

        await Assert.That(share).IsEqualTo(expected).Within(0.0001);
    }

    [Test]
    public async Task Totals_Average_Cpu_Use_And_Find_The_Most_Common_Reason()
    {
        var totals = new AdaptiveRunTotals();
        await Assert.That(totals.ToStatistics()).IsNull();

        totals.Add(TimeSpan.FromSeconds(1), 1.0, 0.2, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false);
        totals.Add(TimeSpan.FromSeconds(2), 0.7, 0.1, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: true);
        totals.Add(TimeSpan.FromSeconds(1), 0.6, 0.4, AdaptiveRaiseBlocker.TooFewTests, heldForOutsideLoad: false);

        var statistics = totals.ToStatistics()!.Value;

        await Assert.That(statistics.MachineCpuUtilization).IsEqualTo(0.75).Within(0.0001);
        await Assert.That(statistics.ProcessCpuUtilization).IsEqualTo(0.2).Within(0.0001);
        await Assert.That(statistics.HeldForOutsideLoad).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(statistics.MostCommonRaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.CpuBusy);
    }

    [Test]
    public async Task Totals_Report_No_Reason_When_Nothing_Stood_In_The_Way_Of_A_Raise()
    {
        var totals = new AdaptiveRunTotals();
        totals.Add(TimeSpan.FromSeconds(5), 0.3, 0.2, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false);

        await Assert.That(totals.ToStatistics()!.Value.MostCommonRaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.None);
    }

    [Test]
    public async Task Runtime_Memory_Load_Is_A_Sane_Ratio()
    {
        // The runtime fills these numbers in at the first garbage collection.
        GC.Collect();

        await Assert.That(AdaptiveParallelismController.ReadRuntimeMemoryLoad()).IsBetween(0, 2);
    }

    [Test]
    [Arguments(null, 8, 16, 4, 64)]
    // A configured maximum is where a fixed run would be, so it is the start and the upper bound.
    [Arguments(100, 8, 100, 4, 100)]
    [Arguments(4, 8, 4, 1, 4)]
    [Arguments(1, 8, 1, 1, 1)]
    [Arguments(null, 1, 2, 1, 8)]
    public async Task Adaptive_Limits_Follow_The_Configured_Maximum(int? configured, int processorCount, int initial, int minimum, int maximum)
    {
        var limits = TUnit.Engine.Scheduling.TestScheduler.GetAdaptiveLimits(configured, processorCount);

        await Assert.That(limits).IsEqualTo(new ParallelismLimits(initial, minimum, maximum));
    }

    [Test]
    // A floor for tests that each use a lot of memory.
    [Arguments(null, 8, 1, null, 16, 1, 64)]
    // A ceiling above the configured maximum: start there, and go higher.
    [Arguments(8, 8, null, 32, 8, 2, 32)]
    // A ceiling below the default start pulls the start down.
    [Arguments(null, 8, null, 6, 6, 1, 6)]
    // A floor above the start pulls the start up.
    [Arguments(4, 8, 6, 12, 6, 6, 12)]
    // The ceiling wins when the two cross.
    [Arguments(null, 8, 100, 10, 10, 10, 10)]
    public async Task Adaptive_Limits_Follow_The_Configured_Bounds(
        int? configured, int processorCount, int? adaptiveMinimum, int? adaptiveMaximum, int initial, int minimum, int maximum)
    {
        var limits = TUnit.Engine.Scheduling.TestScheduler.GetAdaptiveLimits(configured, processorCount, adaptiveMinimum, adaptiveMaximum);

        await Assert.That(limits).IsEqualTo(new ParallelismLimits(initial, minimum, maximum));
    }

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
    private sealed class ThreeToNine : TUnit.Core.Interfaces.IAdaptiveParallelLimit
    {
        public int Limit => 3;
        public int MinimumLimit => 3;
        public int MaximumLimit => 9;
    }
#pragma warning restore TUNITEXP001

    private sealed class RecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _messages = [];

        public (LogLevel Level, string Message)[] Messages
        {
            get
            {
                lock (_messages)
                {
                    return [.. _messages];
                }
            }
        }

        public ValueTask LogAsync<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Log(logLevel, state, exception, formatter);
            return default;
        }

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
            {
                _messages.Add((logLevel, formatter(state, exception)));
            }
        }

        public bool IsEnabled(LogLevel logLevel) => true;
    }
}
#endif
