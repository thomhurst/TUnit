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

        // Only the limiter: a fixed session-wide limit has nothing to report.
        var summaries = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => x.Message).ToArray();
        await Assert.That(summaries).IsEquivalentTo(["Adaptive [ParallelLimiter] ThreeToNine: the limit stayed at 3"]);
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
        var summary = AdaptiveParallelismController.FormatSummary(36, 36, 36, changes: 0, changesPutBack: 0, []);

        await Assert.That(summary).IsEqualTo("Adaptive parallelism: the parallel test limit stayed at 36");
    }

    [Test]
    public async Task Summary_Reports_Changes_Put_Back_And_The_Time_At_Each_Limit()
    {
        var timeAtLimit = new SortedDictionary<int, TimeSpan>
        {
            [8] = TimeSpan.FromSeconds(190.4),
            [4] = TimeSpan.FromSeconds(12.2),
            [6] = TimeSpan.FromSeconds(30),
        };

        var summary = AdaptiveParallelismController.FormatSummary(8, 4, 8, changes: 6, changesPutBack: 1, timeAtLimit);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit ranged from 4 to 8 over 6 changes (1 put back because it did not help) and ended at 8. "
            + "Time at each limit: 4 for 12s, 6 for 30s, 8 for 3m 10s");
    }

    [Test]
    public async Task Summary_Reports_Cpu_Use_And_Why_The_Limit_Did_Not_Move()
    {
        var statistics = new AdaptiveRunStatistics(
            MachineCpuUtilization: 0.984,
            ProcessCpuUtilization: 0.12,
            HeldForOutsideLoad: TimeSpan.FromSeconds(200),
            MostCommonRaiseBlocker: AdaptiveRaiseBlocker.CpuBusy);

        var summary = AdaptiveParallelismController.FormatSummary(8, 8, 8, changes: 0, changesPutBack: 0, [], statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 8. "
            + "The machine's CPUs were 98% busy on average, and this process alone used 12% of them. "
            + "For 3m 20s the CPUs were saturated while this process and its child processes used less than half of them, so the limit was not lowered for CPU saturation. "
            + "Most common reason for not raising the limit: the CPUs have no headroom");
    }

    [Test]
    public async Task Summary_Reports_Child_Process_Cpu_Use_Over_The_Time_It_Was_Measured()
    {
        var statistics = new AdaptiveRunStatistics(
            MachineCpuUtilization: 0.97,
            ProcessCpuUtilization: 0.04,
            HeldForOutsideLoad: TimeSpan.Zero,
            MostCommonRaiseBlocker: AdaptiveRaiseBlocker.None,
            ChildProcessesMeasured: TimeSpan.FromSeconds(130),
            ChildProcessCpuUtilization: 0.61);

        var summary = AdaptiveParallelismController.FormatSummary(16, 16, 16, changes: 0, changesPutBack: 0, [], statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit stayed at 16. "
            + "The machine's CPUs were 97% busy on average, and this process alone used 4% of them. "
            + "Its child processes used 61% in the 2m 10s they were measured, which is while the CPUs were nearly saturated");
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
    public async Task Summary_Leaves_Out_What_Did_Not_Happen()
    {
        var statistics = new AdaptiveRunStatistics(0.4, 0.35, TimeSpan.Zero, AdaptiveRaiseBlocker.None);

        var summary = AdaptiveParallelismController.FormatSummary(
            24, 16, 24, changes: 1, changesPutBack: 0, new SortedDictionary<int, TimeSpan> { [16] = TimeSpan.FromSeconds(2), [24] = TimeSpan.FromSeconds(9) }, statistics);

        await Assert.That(summary).IsEqualTo(
            "Adaptive parallelism: the parallel test limit ranged from 16 to 24 over 1 change and ended at 24. "
            + "Time at each limit: 16 for 2s, 24 for 9s. "
            + "The machine's CPUs were 40% busy on average, and this process alone used 35% of them");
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
