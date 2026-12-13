#if NET
using TUnit.Core.Logging;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveParallelismControllerTests
{
    [Test]
    public async Task Constraint_Report_Separates_Overlapping_Waits_And_Key_Holder_Delay()
    {
        long tick = 0;
        using var report = new ConstraintReport(new NullLogger(), () => tick * System.Diagnostics.Stopwatch.Frequency);
        var activity = new ParallelismActivity { IsObserved = true };
        var test = new WaitingTest
        {
            TestId = "one", ConstraintKeys = ["A", "B"], Priority = 0,
            StartSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var batch = new WaitingTestIndex();
        test.SetBlocker("A", activity, report, batch);
        tick = 2;
        using (report.WaitForSlot(["A"], batch))
        {
            using var another = report.Wait(ConstraintReport.KeyName("A"), "two");
            tick = 5;
        }
        report.Sample(TimeSpan.FromSeconds(1), 0.25, hasFreeSlots: true);
        test.SetBlocker("B", activity, report, batch);
        // A separate dynamic batch uses the same key but has nobody behind its holder.
        using (report.WaitForSlot(["B"], new WaitingTestIndex()))
        {
            tick = 7;
        }
        test.SetBlocker(null, activity, report, batch);

        var lines = report.Lines();
        await Assert.That(lines.Length).IsEqualTo(2);
        await Assert.That(lines[0]).Contains("key \"A\": 2 tests observed, elapsed 5s, sampled with free slots 1s");
        await Assert.That(lines[0]).Contains("with tests behind it 3s");
        await Assert.That(lines[1]).Contains("key \"B\": 1 test observed, elapsed 2s");
        await Assert.That(lines[1]).Contains("with tests behind it 0s");
        await Assert.That(activity.WaitingForKeys).IsZero();
    }

    [Test]
    public async Task Undoing_A_Cpu_Trial_Restores_The_Cause_Of_The_Previous_Limit()
    {
        foreach (var rollback in new[] { AdaptiveLimitChange.LowerReverted, AdaptiveLimitChange.LowerRevertedForCpuTime, AdaptiveLimitChange.LowerLostMeasurement, AdaptiveLimitChange.LowerCpuMeasurementChanged, AdaptiveLimitChange.LowerNotJudged, AdaptiveLimitChange.TrialAbandoned })
        {
            var cause = new AdaptiveParallelismController.BelowStartCause();
            cause.Record(AdaptiveLimitChange.MemoryPressure, belowStart: true, raised: false);
            cause.Record(AdaptiveLimitChange.CpuSaturation, belowStart: true, raised: false);
            await Assert.That(cause.Current).IsEqualTo(AdaptiveLimitChange.CpuSaturation);
            cause.Record(rollback, belowStart: true, raised: true);
            await Assert.That(cause.Current).IsEqualTo(AdaptiveLimitChange.MemoryPressure);
        }
    }

    [Test]
    public async Task Headline_Explains_A_Final_Memory_Reduction()
    {
        var text = AdaptiveParallelismSummary.Format(8, 4, 4, 8, 1, 0, belowStartCause: AdaptiveLimitChange.MemoryPressure);
        await Assert.That(text).Contains("Memory pressure lowered the limit below its start.");
    }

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
        // With the test project's name: several test processes print between each other's lines.
        await Assert.That(summaries[0]).StartsWith($"Adaptive parallelism ({TestProcessName.Current}): the parallel test limit ");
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

        await Assert.That(summary).IsEqualTo("Adaptive parallelism: the parallel test limit stayed at 36. The run was too short to measure.");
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
            .IsEqualTo("Adaptive parallelism: the parallel test limit went from 8 to 4 (lowest 4, highest 8). The run was too short to measure.");

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 4, 8, changes: 0, changesPutBack: 0))
            .IsEqualTo("Adaptive parallelism: the parallel test limit moved and ended back at 8 (lowest 4, highest 8). The run was too short to measure.");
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
            + "For 44s of 1m 49s, tests marked [NotInParallel] ran one at a time, which no limit changes. "
            + "Also, for 30s, tests waited for this limit.");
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
            + "For 10m 11s of 10m 50s, tests waited for the [NotInParallel] key \"Resilience\", which no limit changes.");

        // "The most" only when there was more than one.
        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics with { KeysWaitedFor = 3 })).IsEqualTo(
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
            OutsideLoadWhileCpuBusy = true,
        };

        var summary = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 4m 0s of 4m 2s, with the CPUs 100% busy; it was not raised mostly because the CPUs had no headroom; "
            + "most of their load came from other processes or containers.");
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
            + "Tests waited for it for 2m 45s of 3m 2s, with the CPUs 34% busy; it was not raised again mostly because an earlier raise did not help, or memory was short. "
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
            + "For 3m 20s the CPUs were saturated mostly by other processes or containers (this process and its child processes used less than half of them), which is no reason to lower the limit.");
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

        await Assert.That(limits).IsEqualTo(new ParallelismLimits(initial, minimum, maximum) { PreferKeyedChains = true });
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

        await Assert.That(limits).IsEqualTo(new ParallelismLimits(initial, minimum, maximum) { PreferKeyedChains = true });
    }

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
    [Test]
    public async Task Summary_Says_Not_Raised_Further_After_A_Raise_That_Was_Kept()
    {
        // The Kevlar report in #7915: "went from 8 to 12 ... it was not raised" read as a contradiction.
        var statistics = new AdaptiveRunStatistics(0.5, 0.4, TimeSpan.Zero, AdaptiveRaiseBlocker.CpuBusy)
        {
            Sampled = TimeSpan.FromSeconds(15),
            WaitedForLimit = TimeSpan.FromSeconds(9),
            CpuUtilizationWhileWaiting = 0.76,
            CpuUtilizationWhileBlocked = 0.8,
        };

        await Assert.That(AdaptiveParallelismSummary.Format(8, 12, 8, 12, changes: 1, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit went from 8 to 12 (lowest 8, highest 12, 1 change). "
            + "Tests waited for it for 9s of 15s, with the CPUs 76% busy; it was not raised further mostly because the CPUs had no headroom.");
    }

    [Test]
    public async Task Summary_Says_So_When_Too_Little_Was_Measured_To_Try_A_Raise()
    {
        // The shared budget report in #7915: "waited for it for 24s of 30s, with the CPUs 100% busy." and no reason.
        var statistics = new AdaptiveRunStatistics(1.0, 0.6, TimeSpan.Zero, AdaptiveRaiseBlocker.None)
        {
            Sampled = TimeSpan.FromSeconds(28),
            RunTime = TimeSpan.FromSeconds(30),
            WaitedForLimit = TimeSpan.FromSeconds(24),
            CpuUtilizationWhileWaiting = 1.0,
        };

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 24s of 30s, with the CPUs 100% busy; CPUs had little headroom during the wait, and too few measurements completed to try a raise.");
    }

    [Test]
    public async Task Summary_Points_Away_From_The_Limit_When_Throughput_Never_Settles_On_An_Idle_Machine()
    {
        // The Dekaf 1.90.1 report in #7915: the hook semaphore again, but no raise was tried
        // this time, so the reason was "throughput kept changing" and the hint was missing.
        var statistics = new AdaptiveRunStatistics(0.08, 0.03, TimeSpan.Zero, AdaptiveRaiseBlocker.ThroughputNotSteady)
        {
            Sampled = TimeSpan.FromSeconds(183),
            WaitedForLimit = TimeSpan.FromSeconds(167),
            CpuUtilizationWhileWaiting = 0.08,
        };

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 2m 47s of 3m 3s, with the CPUs 8% busy; it was not raised mostly because throughput kept changing between measurements. "
            + "The tests are probably waiting on something other than the CPUs or this limit, such as a lock, a fixture or an external service.");

        // Not after a raise that was kept: more tests at once did help, so they waited for the limit.
        await Assert.That(AdaptiveParallelismSummary.Format(8, 12, 8, 12, changes: 1, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit went from 8 to 12 (lowest 8, highest 12, 1 change). "
            + "Tests waited for it for 2m 47s of 3m 3s, with the CPUs 8% busy; it was not raised further mostly because throughput kept changing between measurements.");
    }

    [Test]
    public async Task Summary_Leaves_Out_A_Wait_That_Rounds_To_No_Time()
    {
        // The Respire report in #7915: "For 0s of 3s, tests waited for [ParallelLimiter] ...".
        var statistics = new AdaptiveRunStatistics(0.3, 0.2, TimeSpan.Zero, AdaptiveRaiseBlocker.None)
        {
            Sampled = TimeSpan.FromSeconds(3),
            WaitedForLimiter = TimeSpan.FromSeconds(0.4),
            MostWaitedLimiter = "StreamingTestParallelLimit",
            LimitersWaitedFor = 1,
        };

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "The run was too short to measure.");
    }

    [Test]
    public async Task Summary_Names_The_Test_Process_It_Is_From()
    {
        // The Relayer report in #7915: 18 lines from 4 test processes at a time, and nothing to match them by.
        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, processName: "Relayer.Kafka.Tests, net10.0"))
            .IsEqualTo("Adaptive parallelism (Relayer.Kafka.Tests, net10.0): the parallel test limit stayed at 8. The run was too short to measure.");

        await Assert.That(TestProcessName.Format("MyTests", ".NETCoreApp,Version=v10.0")).IsEqualTo("MyTests, net10.0");
        await Assert.That(TestProcessName.Format("MyTests", ".NETFramework,Version=v4.7.2")).IsEqualTo("MyTests, net472");
        await Assert.That(TestProcessName.Format("MyTests", null)).IsEqualTo("MyTests");
        await Assert.That(TestProcessName.Format(null, ".NETCoreApp,Version=v10.0")).IsNull();
    }

    [Test]
    public async Task No_Headroom_Is_Charged_Only_To_Samples_In_Which_The_Cpus_Were_Busy()
    {
        // The Dekaf and Relayer reports in #7915: "with the CPUs 42% busy; it was not raised
        // mostly because the CPUs had no headroom". The reason is from the policy's last
        // whole window, and the tests had gone from computing to waiting since.
        var totals = new AdaptiveRunTotals();
        totals.Add(TimeSpan.FromSeconds(1), 0.95, 0.9, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, cpuBusy: true);
        totals.Add(TimeSpan.FromSeconds(3), 0.07, 0.02, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, cpuBusy: false);

        var statistics = totals.ToStatistics()!.Value;

        await Assert.That(statistics.CpuUtilizationWhileBlocked).IsEqualTo(0.95).Within(0.0001);
        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics)).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 4s of 4s, with the CPUs 29% busy; it was not raised mostly because the CPUs had no headroom (95% busy at those times).");
    }

    [Test]
    public async Task Whose_Load_Kept_The_Cpus_Busy_Is_Judged_Over_The_Time_They_Were_Busy()
    {
        // This process saturates the CPUs for 10 s while tests wait for the limit. Then
        // other programs do for 90 s, while no test waits. Over the whole run this process
        // used a tenth of the load, but the time the line is about was all its own.
        var totals = new AdaptiveRunTotals();
        totals.Add(TimeSpan.FromSeconds(10), 0.9, 0.9, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false);
        totals.Add(TimeSpan.FromSeconds(90), 0.9, 0.0, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.None);

        await Assert.That(totals.ToStatistics()!.Value.OutsideLoadWhileCpuBusy).IsFalse();

        // And the other way round: containers keep the CPUs busy while tests wait, and
        // the child processes that were read then count as this process's own.
        var outside = new AdaptiveRunTotals();
        outside.Add(TimeSpan.FromSeconds(10), 0.95, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: true, childProcessCpuUtilization: 0.1);
        await Assert.That(outside.ToStatistics()!.Value.OutsideLoadWhileCpuBusy).IsTrue();

        // The same load before the child processes have been read is not known to be
        // someone else's, so it is not said to be.
        var unread = new AdaptiveRunTotals();
        unread.Add(TimeSpan.FromSeconds(10), 0.95, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false);
        await Assert.That(unread.ToStatistics()!.Value.OutsideLoadWhileCpuBusy).IsFalse();

        // One sample that was read and shows outside load does not speak for nine that
        // were not: child processes may have caused the load in those.
        var mixed = new AdaptiveRunTotals();
        mixed.Add(TimeSpan.FromSeconds(1), 0.95, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, childProcessCpuUtilization: 0.1);
        mixed.Add(TimeSpan.FromSeconds(9), 0.95, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false);
        await Assert.That(mixed.ToStatistics()!.Value.OutsideLoadWhileCpuBusy).IsFalse();

        var children = new AdaptiveRunTotals();
        children.Add(TimeSpan.FromSeconds(10), 0.95, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, childProcessCpuUtilization: 0.7);
        await Assert.That(children.ToStatistics()!.Value.OutsideLoadWhileCpuBusy).IsFalse();
    }

    [Test]
    public async Task Summary_Does_Not_Say_Too_Little_Was_Measured_When_The_Last_Measurement_Found_The_Cpus_Busy()
    {
        // The policy's reason is from its last whole window. When the CPUs go idle after
        // it, that reason is not charged, and nothing else is: measurements did complete.
        var totals = new AdaptiveRunTotals();
        totals.Add(TimeSpan.FromSeconds(20), 0.1, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, cpuBusy: false);

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, totals.ToStatistics())).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 20s of 20s, with the CPUs 10% busy; the CPUs had no headroom when it was last measured, and no measurement completed after they went idle.");

        // A later measurement ends in a raise, which clears the policy's reason. The old
        // one no longer describes the run, and after a change "too few measurements" would not either.
        totals.Add(TimeSpan.FromSeconds(5), 0.1, 0.05, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, cpuBusy: false);

        await Assert.That(totals.ToStatistics()!.Value.CpuBusyWhenLastMeasured).IsFalse();

        // So does a later measurement that found fewer tests ready than the limit allows.
        var later = new AdaptiveRunTotals();
        later.Add(TimeSpan.FromSeconds(20), 0.1, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, cpuBusy: false);
        later.Add(TimeSpan.FromSeconds(5), 0.1, 0.05, AdaptiveRaiseBlocker.LimitNotReached, heldForOutsideLoad: false, cpuBusy: false);
        await Assert.That(later.ToStatistics()!.Value.CpuBusyWhenLastMeasured).IsFalse();

        // And one that ended after the tests had stopped waiting for the limit.
        var stopped = new AdaptiveRunTotals();
        stopped.Add(TimeSpan.FromSeconds(20), 0.1, 0.05, AdaptiveRaiseBlocker.CpuBusy, heldForOutsideLoad: false, cpuBusy: false);
        stopped.Add(TimeSpan.FromSeconds(5), 0.1, 0.05, AdaptiveRaiseBlocker.LimitNotReached, heldForOutsideLoad: false, bottleneck: ParallelismBottleneck.None, cpuBusy: false);
        await Assert.That(stopped.ToStatistics()!.Value.CpuBusyWhenLastMeasured).IsFalse();

        // With a limit that never moved, that run is not one in which too little was measured,
        // and the summary stays neutral without claiming no window completed or blaming completions (#7915).
        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, stopped.ToStatistics())).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "Tests waited for it for 20s of 25s, with the CPUs 10% busy; the policy did not have enough comparable headroom across measurement windows to raise the limit.");
        await Assert.That(AdaptiveParallelismSummary.Format(8, 12, 8, 12, changes: 1, changesPutBack: 0, totals.ToStatistics())).IsEqualTo(
            "Adaptive parallelism: the parallel test limit went from 8 to 12 (lowest 8, highest 12, 1 change). "
            + "Tests waited for it for 25s of 25s, with the CPUs 10% busy; the policy did not have enough comparable headroom across measurement windows to raise the limit.");
    }

    [Test]
    public async Task Change_Kinds_And_Raise_Reasons_Count_Up_From_Zero_Without_Gaps()
    {
        // Both index arrays in the sampling loop, where an index out of range would stop
        // adaptive parallelism for the rest of the run.
        await Assert.That(Enum.GetValues<AdaptiveLimitChange>().Select(x => (int) x))
            .IsEquivalentTo(Enumerable.Range(0, Enum.GetValues<AdaptiveLimitChange>().Length));
        await Assert.That(Enum.GetValues<AdaptiveRaiseBlocker>().Select(x => (int) x))
            .IsEquivalentTo(Enumerable.Range(0, Enum.GetValues<AdaptiveRaiseBlocker>().Length));
    }

    [Test]
    public async Task Summary_Of_A_Wait_Too_Short_To_Give_Does_Not_Say_Tests_Seldom_Waited()
    {
        // One sample of a run that ended just after the warm-up: tests waited for all of it.
        var statistics = new AdaptiveRunStatistics(0.9, 0.8, TimeSpan.Zero, AdaptiveRaiseBlocker.None)
        {
            Sampled = TimeSpan.FromMilliseconds(250),
            WaitedForLimit = TimeSpan.FromMilliseconds(250),
            CpuUtilizationWhileWaiting = 0.9,
        };

        await Assert.That(AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, statistics))
            .IsEqualTo("Adaptive parallelism: the parallel test limit stayed at 8. The run was too short to measure.");
    }

    [Test]
    public async Task Details_Say_Why_The_Limit_Changed_And_Mark_A_Change_Made_As_The_Run_Ended()
    {
        // The Relayer report in #7915: lowered to 2 for 57 s with no reason given, and a
        // line that said "went from 8 to 6" for a change with "6 for 0s".
        var timeAtLimit = new SortedDictionary<int, TimeSpan>
        {
            [2] = TimeSpan.FromSeconds(57),
            [3] = TimeSpan.FromSeconds(0.3),
            [6] = TimeSpan.FromSeconds(0.2),
            [8] = TimeSpan.FromSeconds(42),
        };

        var changes = new int[Enum.GetValues<AdaptiveLimitChange>().Length];
        changes[(int) AdaptiveLimitChange.MemoryPressure] = 1;
        changes[(int) AdaptiveLimitChange.Recovery] = 2;
        changes[(int) AdaptiveLimitChange.Probe] = 1;
        changes[(int) AdaptiveLimitChange.NoisyProbe] = 1;
        changes[(int) AdaptiveLimitChange.ProbeReverted] = 1;

        // Saturated by other processes for a third of a second: not worth a sentence.
        var statistics = new AdaptiveRunStatistics(0.8, 0.06, TimeSpan.FromSeconds(0.3), AdaptiveRaiseBlocker.MemoryBusy);

        await Assert.That(AdaptiveParallelismSummary.FormatDetails(timeAtLimit, statistics, changes, finalLimit: 6)).IsEqualTo(
            "Adaptive parallelism details: time at each limit: 2 for 57s, 6 as the run ended, 8 for 42s. "
            + "Changes: 1x raised to try more tests, 1x tried a higher limit despite variable throughput (tests were queued and CPU use was low), 1x raise put back for no gain in throughput, 1x lowered for memory pressure, 2x raised back after pressure eased. "
            + "The machine's CPUs were 80% busy on average, and this process alone used 6% of them.");
    }

    [Test]
    [Arguments(true, false, 0.51, false)]
    [Arguments(true, false, 0.85, true)]
    [Arguments(true, true, 0.3, true)]
    [Arguments(false, false, 0.99, false)]
    public async Task Tasks_Waiting_For_A_Cpu_Count_Only_While_The_Cpus_Are_Busy_Or_A_Quota_Throttles(
        bool stalled, bool throttled, double cpuUtilization, bool expected)
    {
        // The Dekaf report in #7915: the limit went 8 -> 6 -> 4 "for saturated CPUs" at 51%
        // and 63% CPU, on the operating system's count of tasks that waited for a processor.
        var load = new MachineLoad(cpuUtilization, MemoryUsed: null, CpuStalled: stalled, MemoryStalled: false, CpuThrottled: throttled);

        await Assert.That(AdaptiveParallelismController.IsCpuStalled(load, cpuUtilization)).IsEqualTo(expected);
    }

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
