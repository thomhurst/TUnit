using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveParallelismPolicyTests
{
    private static readonly ParallelismLimits Limits = new(Initial: 16, Minimum: 4, Maximum: 64);

    // 100 ms tests: each slot completes ten tests per second.
    private const double TestsPerSecondPerSlot = 10;

    [Test]
    [Arguments(true, 2)]
    [Arguments(false, 3)]
    public async Task Minimum_One_Alone_Allows_A_Third_Four_GiB_Test_On_A_Twelve_GiB_Machine(bool project, int highest)
    {
        var projection = new TestMemoryProjection();
        projection.Observe(1d / 12, 0);
        var simulation = new Simulation(new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8))
        {
            MemoryLoad = 9d / 12 / AdaptiveParallelismController.HighMemoryUse,
            MemoryCeiling = project ? projection.Observe(9d / 12, 2) : int.MaxValue,
        };

        simulation.RunUntilChange();

        await Assert.That(simulation.Policy.Limit).IsEqualTo(highest);
    }

    [Test]
    public async Task Projection_Clips_A_Multi_Slot_Probe_And_Allows_Growth_After_Memory_Is_Freed()
    {
        var projection = new TestMemoryProjection();
        projection.Observe(0.12, 0);
        var simulation = new Simulation(new ParallelismLimits(8, 1, 32))
        {
            MemoryLoad = 0.8 / AdaptiveParallelismController.HighMemoryUse,
            MemoryCeiling = projection.Observe(0.8, 8),
        };
        simulation.Run(TimeSpan.FromSeconds(30));
        await Assert.That(simulation.Policy.Limit).IsEqualTo(9);

        simulation.MemoryLoad = 0.4 / AdaptiveParallelismController.HighMemoryUse;
        simulation.MemoryCeiling = projection.Observe(0.4, 9);
        simulation.Run(TimeSpan.FromSeconds(30));
        await Assert.That(simulation.Policy.Limit).IsGreaterThan(9);
    }

    [Test]
    public async Task Projection_Reserves_Room_For_Delayed_Child_Allocations_And_Respects_Minimum()
    {
        var projection = new TestMemoryProjection();
        projection.Observe(0.2, 0);
        projection.Observe(0.2, 2);
        var simulation = new Simulation(Limits) { MemoryCeiling = projection.Observe(0.75, 2) };
        simulation.Step();

        await Assert.That(simulation.MemoryCeiling).IsEqualTo(2);
        await Assert.That(simulation.Changes.Single()).IsEqualTo(new AdaptiveDecision(Limits.Minimum, AdaptiveLimitChange.ProjectedMemoryCap));
    }

    [Test]
    public async Task Projection_Measures_A_Delayed_Allocation_After_Another_Test_Completes()
    {
        var projection = new TestMemoryProjection();
        projection.Observe(0.1, 0);
        await Assert.That(projection.Observe(0.1, 2)).IsEqualTo(int.MaxValue);
        await Assert.That(projection.Observe(0.1, 1)).IsEqualTo(int.MaxValue);

        // The remaining test's browser takes 60% of memory. A second one does not fit.
        await Assert.That(projection.Observe(0.7, 1)).IsEqualTo(1);
    }

    [Test]
    public async Task Projection_Does_Not_Charge_Memory_Left_By_Completed_Tests_To_The_Rest()
    {
        var projection = new TestMemoryProjection();
        projection.Observe(0.1, 0);
        // 0.075 for each test, so three more fit below 95%.
        await Assert.That(projection.Observe(0.7, 8)).IsEqualTo(11);
        await Assert.That(projection.Observe(0.7, 1)).IsEqualTo(4);
        await Assert.That(projection.Observe(0.7, 1)).IsEqualTo(4);
    }

    [Test]
    public async Task Projection_Measures_An_Allocation_Hidden_By_Memory_Released_On_Completion()
    {
        var projection = new TestMemoryProjection();
        projection.Observe(0.1, 0);
        projection.Observe(0.3, 2);
        projection.Observe(0.3, 1);
        projection.Observe(0.2, 1);

        // 0.1 measured before the completion and 0.4 since: one more test does not fit.
        await Assert.That(projection.Observe(0.6, 1)).IsEqualTo(1);
    }

    [Test]
    public async Task Projection_Stops_Measuring_When_The_Whole_Wave_Has_Completed()
    {
        var projection = new TestMemoryProjection();
        projection.Observe(0.1, 0);
        projection.Observe(0.1, 2);
        projection.Observe(0.1, 0);

        await Assert.That(projection.Observe(0.7, 0)).IsEqualTo(int.MaxValue);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Cap_During_A_Raise_On_Trial_Puts_The_Whole_Raise_Back(bool memory)
    {
        var simulation = new Simulation(new ParallelismLimits(8, 1, 32));
        simulation.RunUntilChange();
        var raised = simulation.Policy.Limit;
        await Assert.That(simulation.Policy.IsProbing).IsTrue();
        await Assert.That(raised).IsGreaterThan(9);

        // Room for part of the raise only.
        if (memory)
        {
            simulation.MemoryCeiling = raised - 1;
        }
        else
        {
            simulation.SharedCeiling = raised - 1;
        }
        simulation.Step();

        await Assert.That(simulation.Policy.Limit).IsEqualTo(8);
        await Assert.That(simulation.Policy.IsProbing).IsFalse();
        await Assert.That(simulation.Changes[^1].Change)
            .IsEqualTo(memory ? AdaptiveLimitChange.ProjectedMemoryCap : AdaptiveLimitChange.SharedBudgetCap);
    }

    [Test]
    public async Task Projection_Needs_A_Measured_Increase_And_A_Current_Reading()
    {
        var projection = new TestMemoryProjection();
        await Assert.That(projection.Observe(0.6, 2)).IsEqualTo(int.MaxValue);
        await Assert.That(projection.Observe(0.5, 3)).IsEqualTo(int.MaxValue);
        await Assert.That(projection.Observe(0.8, 3)).IsEqualTo(3);
        await Assert.That(projection.Observe(null, 4)).IsEqualTo(int.MaxValue);
        await Assert.That(projection.Observe(0.5, 4)).IsEqualTo(6);
    }

    [Test]
    public async Task Raises_To_The_Maximum_While_Throughput_Follows_The_Limit()
    {
        var simulation = new Simulation(Limits);

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(Limits.Maximum);
        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.ProbeReverted);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task One_Pooled_Trial_For_Noisy_Io(bool scales)
    {
        var simulation = new Simulation(Limits);
        for (var second = 0; second < 30; second++)
        {
            var rate = second % 2 == 0 ? 80 : 160;
            simulation.Throughput = limit => scales ? rate * limit / Limits.Initial : rate;
            simulation.Run(TimeSpan.FromSeconds(1));
        }

        await Assert.That(simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.NoisyProbe)).IsEqualTo(1);
        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.Probe);
        await Assert.That(simulation.Policy.Limit).IsEqualTo(scales ? 24 : Limits.Initial);
    }

    [Test]
    public async Task Noisy_Baseline_Does_Not_Span_A_Demand_Gap()
    {
        var simulation = new Simulation(Limits);
        for (var second = 0; second < 30; second++)
        {
            simulation.LimitReached = second % 5 != 0;
            var rate = second % 2 == 0 ? 80 : 160;
            simulation.Throughput = _ => rate;
            simulation.Run(TimeSpan.FromSeconds(1));
        }

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Reverts_A_Raise_That_Brings_No_Throughput()
    {
        // Something outside the process serves 16 tests at a time, whatever the limit.
        var simulation = new Simulation(Limits)
        {
            Throughput = limit => Math.Min(limit, 16) * TestsPerSecondPerSlot,
        };

        simulation.Run(TimeSpan.FromSeconds(8));

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(24, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(16, AdaptiveLimitChange.ProbeReverted),
        ]);
    }

    [Test]
    public async Task Waits_Longer_Before_Each_Probe_After_A_Failed_One()
    {
        var simulation = new Simulation(Limits)
        {
            Throughput = limit => Math.Min(limit, 16) * TestsPerSecondPerSlot,
        };

        simulation.Run(TimeSpan.FromSeconds(60));

        // Probes at about 2 s, 20 s and 40 s. Each one that is put back took 2 s, and those
        // may add up to a tenth of the run so far, which outlasts the wait after a failed
        // probe (5 s, then 10 s).
        await Assert.That(simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.Probe)).IsEqualTo(3);
        await Assert.That(simulation.Changes.Max(x => x.Limit)).IsEqualTo(24);
    }

    [Test]
    public async Task Doubles_The_Next_Raise_After_One_That_Brought_Most_Of_Itself()
    {
        // The Redis client report in #7915 took a minute and a half to get from 8 to 18.
        var simulation = new Simulation(Limits);

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(24, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(48, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(64, AdaptiveLimitChange.Probe),
        ]);
    }

    [Test]
    public async Task A_Lowering_That_Is_Kept_Ends_The_Doubling_Of_Raises()
    {
        // 16 to 24 with a strong gain, so the next raise would double. Then the CPUs
        // saturate and a lowering to 18 is kept. With headroom again, the next raise goes to
        // 27: doubled, it would go to 36, well past where the CPUs had just saturated.
        var simulation = new Simulation(new ParallelismLimits(Initial: 16, Minimum: 4, Maximum: 64));

        simulation.RunUntilChange();
        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(24, AdaptiveLimitChange.Probe));

        simulation.TrialsBlocked = true;
        simulation.Run(TimeSpan.FromSeconds(6));
        simulation.TrialsBlocked = false;

        // The CPUs are what bounds the tests now: as many finish with fewer of them at once.
        simulation.CpuUtilization = 0.99;
        simulation.Throughput = _ => 24 * TestsPerSecondPerSlot;
        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(18, AdaptiveLimitChange.CpuSaturation));

        // Long enough for the lowering to be kept, then headroom and a throughput that
        // follows the limit again.
        simulation.TrialsBlocked = true;
        simulation.Run(TimeSpan.FromSeconds(8));
        simulation.TrialsBlocked = false;

        simulation.CpuUtilization = 0.2;
        simulation.Throughput = limit => limit * TestsPerSecondPerSlot;
        simulation.Run(TimeSpan.FromMinutes(2));

        var nextRaise = simulation.Changes.Skip(2).First(x => x.Change == AdaptiveLimitChange.Probe);

        await Assert.That(nextRaise.Limit).IsEqualTo(27);
    }

    [Test]
    public async Task A_Raise_That_Brought_Only_A_Fair_Share_Is_Followed_By_One_Of_A_Half()
    {
        // Half of each raise arrives as throughput: enough to keep it, not enough to double.
        var simulation = new Simulation(Limits)
        {
            Throughput = limit => (16 + (limit - 16) * 0.5) * TestsPerSecondPerSlot,
        };

        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(24, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(36, AdaptiveLimitChange.Probe),
        ]);
    }

    [Test]
    public async Task Gives_The_Limit_Not_The_Machine_As_The_Reason_When_No_Test_Waits_For_It()
    {
        // Reports in #7915 of "the CPUs have no headroom" from runs where one test ran at
        // a time: busy CPUs are a reason only while tests wait for the limit.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            MemoryLoad = 0.9,
            LimitReached = false,
            Throughput = _ => 1,
        };

        simulation.Run(TimeSpan.FromSeconds(31));

        await Assert.That(simulation.Changes).IsEmpty();
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.LimitNotReached);
    }

    [Test]
    public async Task One_Slow_Thread_Pool_Hand_Over_In_A_Window_Does_Not_Hold_A_Raise_Back()
    {
        var simulation = new Simulation(Limits);

        // One sample in eight: a hiccup, where a quarter of them would be a busy machine.
        for (var i = 0; i < 32 && simulation.Changes.Count == 0; i++)
        {
            simulation.QueueDelay = i % 8 == 0 ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero;
            simulation.Step();
        }

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(24, AdaptiveLimitChange.Probe)]);
    }

    [Test]
    public async Task Undoes_A_Raise_At_Once_When_Tests_Start_Failing_And_Never_Raises_Past_It_Again()
    {
        // What the limit protects rejects the work of more than 16 tests at once.
        var simulation = new Simulation(Limits) { FailuresPerSample = limit => limit > 16 ? 1 : 0 };

        simulation.Run(TimeSpan.FromMinutes(10));

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(24, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(16, AdaptiveLimitChange.ProbeRevertedForFailures),
        ]);
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.PinnedAfterFailures);
    }

    [Test]
    public async Task Failures_That_Were_There_Before_A_Raise_Do_Not_Undo_It()
    {
        // The suite has tests that fail at any limit.
        var simulation = new Simulation(new ParallelismLimits(Initial: 16, Minimum: 4, Maximum: 24)) { FailuresPerSample = _ => 1 };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(24, AdaptiveLimitChange.Probe)]);
    }

    [Test]
    public async Task Abandoning_A_Raise_That_Tests_Failed_During_Still_Caps_The_Limit()
    {
        var simulation = new Simulation(Limits);

        simulation.RunUntilChange();

        var decision = simulation.Policy.Abandon(TimeSpan.FromMilliseconds(250), failedTests: 1);

        await Assert.That(decision).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.ProbeRevertedForFailures));

        simulation.Run(TimeSpan.FromMinutes(10));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(16);
    }

    [Test]
    public async Task Returns_To_The_Starting_Limit_From_A_Share_Of_A_Budget_Once_There_Is_Headroom()
    {
        // The limit was set from outside, to this process's part of a shared budget.
        var simulation = new Simulation(Limits);
        simulation.Policy.Rebase(TimeSpan.Zero, 8);

        await Assert.That(simulation.Policy.Limit).IsEqualTo(8);

        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(12, AdaptiveLimitChange.Recovery),
            new AdaptiveDecision(16, AdaptiveLimitChange.Recovery),
        ]);
    }

    [Test]
    public async Task Stays_At_A_Share_Of_A_Budget_While_Other_Processes_Keep_The_Cpus_Busy()
    {
        // Two CPU-bound test processes on one machine: each at its part, the CPUs are full,
        // and more tests in either would only take CPU time from the other.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            ProcessCpuUtilization = 0.5,
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };

        simulation.Policy.Rebase(TimeSpan.Zero, 8);
        simulation.Run(TimeSpan.FromMinutes(2));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task A_Limit_Set_From_Outside_During_A_Trial_Is_Not_Put_Back()
    {
        var simulation = new Simulation(Limits);

        simulation.RunUntilChange();
        await Assert.That(simulation.Policy.Limit).IsEqualTo(24);

        // Another process joined the budget, and this one's part is now 8.
        simulation.Policy.Rebase(TimeSpan.FromMilliseconds(250), 8);

        await Assert.That(simulation.Policy.Limit).IsEqualTo(8);
        await Assert.That(simulation.Policy.IsBusy).IsTrue();

        simulation.RunUntilChange();

        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.Recovery));
    }

    [Test]
    public async Task Does_Not_Lower_For_Saturated_Cpus_While_The_Run_Starts_Up()
    {
        // The Kevlar report in #7915: a cut a few seconds into a run of under ten, with no
        // time left to put it back. The first seconds are compilation and fixtures.
        var simulation = new Simulation(Limits, startupHold: true)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };

        simulation.Run(AdaptiveParallelismPolicy.StartupLowerHold - TimeSpan.FromMilliseconds(250));
        await Assert.That(simulation.Changes).IsEmpty();

        simulation.Run(TimeSpan.FromSeconds(1));
        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);
    }

    [Test]
    public async Task Memory_Pressure_Is_Not_Held_Back_While_The_Run_Starts_Up()
    {
        var simulation = new Simulation(Limits, startupHold: true) { MemoryLoad = 1.1 };

        simulation.Step();

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(8, AdaptiveLimitChange.MemoryPressure)]);
    }

    [Test]
    public async Task A_Limit_That_Does_Not_Relieve_Memory_Pressure_Stays_Where_It_Is_Under_It()
    {
        // The limit of a [ParallelLimiter]: the session-wide limit is the one that comes down.
        var simulation = new Simulation(Limits, relievesMemoryPressure: false) { MemoryLoad = 1.1 };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Saturated_Cpus_That_Another_Limit_Admits_The_Load_For_Do_Not_Lower_This_One()
    {
        // The Reservoir report in #7915: the session-wide limit went from 8 to 6 and back
        // while the tests that saturated the CPUs were all behind a [ParallelLimiter].
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
            PressureElsewhere = true,
        };

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task A_Limit_Above_Where_It_Started_Comes_Back_Down_Although_Another_Limit_Admits_The_Load()
    {
        // The session-wide limit starts at 16, and a raise to 24 is kept. Later most of the
        // running tests are inside a [ParallelLimiter] and the CPUs saturate. The limiter is
        // lowered, and the slots it frees go to the extra tests the raised limit admits, so
        // the CPUs stay oversubscribed unless this limit comes back as well.
        var simulation = new Simulation(new ParallelismLimits(Initial: 16, Minimum: 4, Maximum: 24));

        simulation.RunUntilChange();
        simulation.Run(TimeSpan.FromSeconds(10));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(24);

        simulation.CpuUtilization = 0.99;
        simulation.PressureElsewhere = true;
        simulation.Throughput = _ => 16 * TestsPerSecondPerSlot;
        simulation.RunUntilChanges(2);

        // A quarter down, as for any lowering.
        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(18, AdaptiveLimitChange.CpuSaturation));

        // And on down to where it started. There the pressure is the other limit's again,
        // so it goes no further.
        simulation.Run(TimeSpan.FromMinutes(2));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(16);
        await Assert.That(simulation.Changes.Min(x => x.Limit)).IsEqualTo(16);
    }

    [Test]
    public async Task Slow_Tests_That_Saturate_The_Cpus_Lower_The_Limit_While_Cpu_Time_Holds()
    {
        // The Reservoir report in #7915: 22 tests that each run a child process for up to
        // 25 seconds. Too few finish to compare throughput, so the limit never moved, and
        // four at once on four processors took twice as long as two.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,

            // The processors are all busy, however many tests share them.
            OwnCores = _ => 4,
        };

        simulation.Run(TimeSpan.FromMinutes(5));

        await Assert.That(simulation.Changes.Where(x => x.Change is AdaptiveLimitChange.LowerReverted or AdaptiveLimitChange.LowerRevertedForCpuTime)).IsEmpty();
        await Assert.That(simulation.Changes.Select(x => x.Change)).Contains(AdaptiveLimitChange.CpuSaturation);

        // One test per processor: below that, fewer tests would leave processors unused.
        await Assert.That(simulation.Policy.Limit).IsEqualTo(4);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Compares_Pooled_Completions_With_Constant_Cpu_Use(bool lowerLimitCostsThroughput)
    {
        var simulation = new Simulation(new ParallelismLimits(8, 6, 8))
        {
            CpuUtilization = 1, CpuStalled = true, OwnCores = _ => 4,
        };
        for (var second = 0; second < 20; second++)
        {
            var rate = second % 2 == 0 ? 80 : 160;
            simulation.Throughput = limit => limit < 8 && lowerLimitCostsThroughput ? rate / 2 : rate;
            simulation.Run(TimeSpan.FromSeconds(1));
        }

        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation));
        await Assert.That(simulation.Policy.Limit).IsEqualTo(lowerLimitCostsThroughput ? 8 : 6);
        if (lowerLimitCostsThroughput)
        {
            var rollback = simulation.Changes[1].Change;
            await Assert.That(rollback).IsEqualTo(AdaptiveLimitChange.LowerReverted);
            await Assert.That(AdaptiveParallelismSummary.DescribeMeasurement(rollback, simulation.Policy))
                .Contains("Baseline 120 tests/s over 2s, observed 60 tests/s over 2s");
        }
    }

    [Test]
    public async Task Unequal_Windows_Are_Weighted_By_Their_Durations()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 4, 8), 4, startupLowerHold: TimeSpan.Zero);
        AdaptiveDecision Sample(int seconds, int completions) => policy.OnSample(new AdaptiveSample(
            TimeSpan.FromSeconds(seconds), 1, 1, 0.3, TimeSpan.Zero, completions, true, CpuStalled: true));

        Sample(2, 16);
        Sample(3, 96);
        await Assert.That(Sample(1, 0).Limit).IsEqualTo(6);
        Sample(1, 0); // Let the new limit take effect.
        Sample(2, 12);
        var rollback = Sample(1, 24);

        await Assert.That(rollback.Change).IsEqualTo(AdaptiveLimitChange.LowerReverted);
        await Assert.That(AdaptiveParallelismSummary.DescribeMeasurement(rollback.Change, policy))
            .Contains("Baseline 22.4 tests/s over 5s, observed 12 tests/s over 3s");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Smaller_Retry_Holds_Until_The_Workload_Changes(bool sevenSlotsSuffice)
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true,
            Throughput = limit => limit >= (sevenSlotsSuffice ? 7 : 8) ? 100 : 50,
        };
        simulation.Run(TimeSpan.FromMinutes(5));

        var limits = simulation.Changes.Where(change => change.Change is AdaptiveLimitChange.CpuSaturation or AdaptiveLimitChange.LowerReverted)
            .Select(change => change.Limit).ToArray();
        await Assert.That(limits).IsEquivalentTo(sevenSlotsSuffice ? new[] { 6, 8, 7 } : new[] { 6, 8, 7, 8 });

        await Assert.That(simulation.Policy.Limit).IsEqualTo(sevenSlotsSuffice ? 7 : 8);

        // A new workload sustains its rate even at four slots.
        simulation.Throughput = _ => 200;
        simulation.Run(TimeSpan.FromMinutes(1));
        await Assert.That(simulation.Policy.Limit).IsEqualTo(4);
    }

    [Test]
    public async Task Recurring_Bursts_Do_Not_Restart_Rejected_Reductions()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8)) { CpuUtilization = 1, CpuStalled = true };
        for (var second = 0; second < 180; second++)
        {
            var rate = second % 4 is 1 or 2 ? 160 : 80;
            simulation.Throughput = limit => limit == 8 ? rate : rate / 4;
            simulation.Run(TimeSpan.FromSeconds(1));
        }

        await Assert.That(simulation.Changes.Select(x => x.Limit).ToArray()).IsEquivalentTo(new[] { 6, 8, 7, 8 });
    }

    [Test]
    public async Task Readiness_Changes_On_The_Window_That_Confirms_A_Workload_Shift()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8)) { CpuUtilization = 1, CpuStalled = true };
        simulation.RunUntilChanges(4);
        simulation.Run(TimeSpan.FromMinutes(2));
        await Assert.That(simulation.Policy.IsReadyToLowerForCpu).IsFalse();

        simulation.Throughput = _ => 200;
        simulation.Run(TimeSpan.FromSeconds(2));
        await Assert.That(simulation.Policy.IsReadyToLowerForCpu).IsFalse();
        simulation.Run(TimeSpan.FromSeconds(1));
        await Assert.That(simulation.Policy.IsReadyToLowerForCpu).IsTrue();
        simulation.Step();
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task Sparse_Cpu_Measurements_Cannot_Invalidate_A_Throughput_Rejection()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true, OwnCores = _ => 4,
        };
        simulation.RunUntilChanges(2);
        await Assert.That(simulation.Changes[1].Change).IsEqualTo(AdaptiveLimitChange.LowerReverted);
        simulation.Throughput = _ => 0.2;
        simulation.RunUntilChanges(3);
        await Assert.That(simulation.Changes[2].Limit).IsEqualTo(7);
    }

    [Test]
    public async Task Counting_Children_Does_Not_Reopen_A_Rejected_Cpu_Time_Trial()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true, Throughput = _ => 0.2,
            OwnCores = limit => limit == 8 ? 2 : 1,
        };
        simulation.RunUntilChanges(4);
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(8, AdaptiveLimitChange.LowerRevertedForCpuTime));

        simulation.OwnCores = _ => 4;
        simulation.OwnCoresChangedBasis = true;
        simulation.Step();
        simulation.OwnCoresChangedBasis = false;
        simulation.Run(TimeSpan.FromMinutes(2));
        await Assert.That(simulation.Changes.Count).IsEqualTo(4);

        // A sustained change on the new basis can reopen the trial.
        simulation.OwnCores = _ => 3;
        simulation.Run(TimeSpan.FromMinutes(1));
        await Assert.That(simulation.Policy.Limit).IsEqualTo(4);
    }

    [Test]
    public async Task Sustained_Queued_Throughput_Reopens_A_Cpu_Time_Rejection()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true, Throughput = _ => 0.2,
            OwnCores = limit => limit == 8 ? 4 : 2,
        };
        simulation.RunUntilChanges(4);
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(8, AdaptiveLimitChange.LowerRevertedForCpuTime));
        simulation.Run(TimeSpan.FromMinutes(2));

        // CPU use stays at four cores. Short bursts separated by missing demand
        // cannot reopen the trial, even though completions are frequent.
        simulation.OwnCores = _ => 4;
        simulation.Throughput = _ => 100;
        for (var burst = 0; burst < 3; burst++)
        {
            simulation.LimitReached = false;
            simulation.Run(TimeSpan.FromSeconds(2));
            simulation.LimitReached = true;
            simulation.Run(TimeSpan.FromSeconds(2));
        }

        await Assert.That(simulation.Changes.Count).IsEqualTo(4);
        simulation.Throughput = limit => limit == 8 ? 100 : 50;
        simulation.RunUntilChanges(6);
        await Assert.That(simulation.Changes.Skip(4).ToArray()).IsEquivalentTo(new[]
        {
            new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(8, AdaptiveLimitChange.LowerReverted),
        });
    }

    [Test]
    public async Task A_Competing_Trial_Interrupts_The_Cpu_Shift_Even_If_The_Last_Sample_Is_Clear()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true, Throughput = _ => 0.2,
            OwnCores = limit => limit == 8 ? 4 : 2,
        };
        simulation.RunUntilChanges(4);
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(8, AdaptiveLimitChange.LowerRevertedForCpuTime));

        // Let the restored limit settle and the cooldown expire, then supply two clean
        // windows of changed CPU use. A third consecutive clean window would allow a retry.
        simulation.Run(AdaptiveParallelismPolicy.MinimumWindow + TimeSpan.FromMinutes(2));
        simulation.OwnCores = _ => 3;
        var window = AdaptiveParallelismPolicy.WorkWindow;
        simulation.Run(window + window);
        simulation.TrialsBlocked = true;
        simulation.Run(TimeSpan.FromSeconds(1));
        simulation.TrialsBlocked = false;
        simulation.Run(window - TimeSpan.FromSeconds(1));
        simulation.Run(window + window);

        await Assert.That(simulation.Policy.IsReadyToLowerForCpu).IsFalse();
        await Assert.That(simulation.Changes.Count).IsEqualTo(4);
        simulation.Run(window);
        await Assert.That(simulation.Policy.IsReadyToLowerForCpu).IsTrue();
        simulation.Step();
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task Cpu_Use_Can_Shift_While_Completions_Are_Frequent()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true, Throughput = _ => 0.2,
            OwnCores = limit => limit == 8 ? 4 : 2,
        };
        simulation.RunUntilChanges(4);
        await Assert.That(simulation.Changes[^1].Change).IsEqualTo(AdaptiveLimitChange.LowerRevertedForCpuTime);

        // The CPU windows remain comparable while no queued throughput can be measured.
        simulation.LimitReached = false;
        simulation.OwnCores = _ => 3;
        simulation.Throughput = _ => 100;
        simulation.Run(TimeSpan.FromMinutes(2));
        await Assert.That(simulation.Changes.Count).IsEqualTo(4);
        simulation.LimitReached = true;
        simulation.Run(TimeSpan.FromSeconds(2));
        await Assert.That(simulation.Policy.IsReadyToLowerForCpu).IsTrue();
    }

    [Test]
    public async Task A_Changed_Workload_Below_The_Start_Retains_The_Original_Baseline()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8))
        {
            CpuUtilization = 1, CpuStalled = true,
            Throughput = limit => limit switch { 8 => 100, 7 => 95, _ => 75 },
        };
        simulation.RunUntilChanges(3);
        simulation.Run(TimeSpan.FromSeconds(5));
        await Assert.That(simulation.Policy.Limit).IsEqualTo(7);

        // This phase looks just as fast at five slots as at seven, but both have lost
        // a quarter of the throughput that justified leaving eight slots.
        simulation.Throughput = _ => 75;
        simulation.RunUntilChanges(5);
        await Assert.That(simulation.Changes[3]).IsEqualTo(new AdaptiveDecision(5, AdaptiveLimitChange.CpuSaturation));
        await Assert.That(simulation.Changes[4]).IsEqualTo(new AdaptiveDecision(7, AdaptiveLimitChange.LowerReverted));
        await Assert.That(simulation.Policy.LastRejectedMeasurement.Baseline).IsEqualTo(100);
    }

    [Test]
    public async Task Losing_Queued_Demand_Does_Not_Count_As_A_Measured_Loss()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8)) { CpuUtilization = 1, CpuStalled = true };
        simulation.RunUntilChange();
        simulation.LimitReached = false;
        simulation.RunUntilChanges(2);
        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(8, AdaptiveLimitChange.LowerLostMeasurement));

        simulation.LimitReached = true;
        simulation.RunUntilChanges(3);
        await Assert.That(simulation.Changes[2]).IsEqualTo(new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task Sustained_Relief_Allows_A_Fresh_Quarter_Step()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 4, 8)) { CpuUtilization = 1, CpuStalled = true };
        simulation.Run(TimeSpan.FromMinutes(2));
        simulation.CpuStalled = false;
        simulation.CpuUtilization = 0.2;
        simulation.Run(AdaptiveParallelismPolicy.WorkWindow);
        simulation.CpuStalled = true;
        simulation.CpuUtilization = 1;
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task Memory_Pressure_Overrides_Rejected_Cpu_Reductions()
    {
        var simulation = new Simulation(new ParallelismLimits(8, 1, 8)) { CpuUtilization = 1, CpuStalled = true };
        simulation.Run(TimeSpan.FromMinutes(2));
        simulation.MemoryLoad = 1.1;
        simulation.Step();
        await Assert.That(simulation.Changes[^1]).IsEqualTo(new AdaptiveDecision(4, AdaptiveLimitChange.MemoryPressure));
    }

    [Test]
    public async Task Saturation_Duration_Spans_A_Cpu_Trial_Until_Pressure_Eases()
    {
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 1, CpuStalled = true, OwnCores = _ => 4,
        };
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes.Single().Change).IsEqualTo(AdaptiveLimitChange.CpuSaturation);
        var before = simulation.Policy.SaturationDuration;
        simulation.Run(TimeSpan.FromSeconds(1));
        await Assert.That(simulation.Policy.SaturationDuration).IsEqualTo(before + TimeSpan.FromSeconds(1));
        simulation.CpuStalled = false;
        simulation.CpuUtilization = 0.1;
        simulation.Step();
        await Assert.That(simulation.Policy.SaturationDuration).IsEqualTo(TimeSpan.Zero);
    }

    [Test]
    public async Task Puts_Back_A_Lowering_Of_Slow_Tests_That_Leaves_Cpu_Time_Unused()
    {
        // Each test uses a quarter of a processor, so every test fewer is CPU time given away.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,
            OwnCores = limit => limit * 0.25,
        };

        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(16, AdaptiveLimitChange.LowerRevertedForCpuTime),
        ]);
        await Assert.That(AdaptiveParallelismSummary.DescribeMeasurement(simulation.Changes[1].Change, simulation.Policy))
            .Contains("Baseline 4 cores over 5s, observed 3 cores over 5s");
    }

    [Test]
    public async Task Steps_Down_Judged_By_Cpu_Time_Are_All_Held_To_The_Cpu_Time_Before_The_First()
    {
        // Each step down gives 5% of the CPU time away: within the allowance of 7.5% alone,
        // beyond it together. The baseline has to outlast a step that is put back, or every
        // retry starts from a lower one and the run loses far more than the allowance.
        var simulation = new Simulation(new ParallelismLimits(Initial: 32, Minimum: 1, Maximum: 64))
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,
            OwnCores = limit => limit switch
            {
                >= 32 => 4.0,
                >= 24 => 3.8,
                >= 18 => 3.6,
                _ => 3.4,
            },
        };

        simulation.Run(TimeSpan.FromMinutes(20));

        // 32 to 24 is kept (5%). 24 to 18 is 10% against the 4.0 it began with, and is put
        // back every time it is tried.
        await Assert.That(simulation.Changes.Take(3)).IsEquivalentTo(
        [
            new AdaptiveDecision(24, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(18, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(24, AdaptiveLimitChange.LowerRevertedForCpuTime),
        ]);
        await Assert.That(simulation.Changes.Min(x => x.Limit)).IsEqualTo(18);
        await Assert.That(simulation.Policy.Limit).IsGreaterThanOrEqualTo(24);
    }

    [Test]
    public async Task A_Raise_That_Was_Put_Back_Does_Not_Hold_A_Lowering_For_Saturated_Cpus_Back()
    {
        // The allowance for trials is spent on a raise that brought nothing. Then the suite
        // saturates the CPUs: the limit has to come down all the same, not minutes later.
        var simulation = new Simulation(Limits) { Throughput = _ => 16 * TestsPerSecondPerSlot };

        simulation.RunUntilChanges(2);
        await Assert.That(simulation.Changes[1].Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);

        simulation.CpuUtilization = 0.99;
        simulation.QueueDelay = TimeSpan.FromMilliseconds(150);
        simulation.Run(TimeSpan.FromSeconds(5));

        await Assert.That(simulation.Changes[2]).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task A_Lowering_Judged_By_Cpu_Time_Does_Not_Record_Throughput_From_Another_Limit()
    {
        // Steady at 32 with 320 tests a second. Memory pressure takes the limit to 16, and
        // the tests that follow are slow ones that saturate the CPUs.
        var simulation = new Simulation(new ParallelismLimits(Initial: 32, Minimum: 1, Maximum: 32));

        simulation.Run(TimeSpan.FromSeconds(4));
        simulation.MemoryLoad = 1.1;
        simulation.RunUntilChange();
        simulation.MemoryLoad = 0.3;

        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.MemoryPressure));

        simulation.CpuUtilization = 1.0;
        simulation.QueueDelay = TimeSpan.FromMilliseconds(150);
        simulation.Throughput = _ => 0.2;
        simulation.OwnCores = _ => 4;
        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation));

        // The suite turns to quick tests whose throughput does not depend on the limit, so
        // the next step down is judged by throughput. Compared with the 320 a second from
        // the limit of 32, it would be put back, and its wait would double.
        simulation.Throughput = _ => 40;
        simulation.Run(TimeSpan.FromMinutes(2));

        await Assert.That(simulation.Changes.Where(x => x.Change is AdaptiveLimitChange.LowerReverted or AdaptiveLimitChange.LowerRevertedForCpuTime)).IsEmpty();
        await Assert.That(simulation.Policy.Limit).IsLessThan(12);
    }

    [Test]
    public async Task Slow_Tests_Are_Never_Raised_For_Without_A_Measured_Gain()
    {
        // Idle CPUs and a full limit, with tests too slow to measure: nothing says more of
        // them would finish sooner, so the limit stays where a fixed one would be.
        var simulation = new Simulation(Limits) { Throughput = _ => 0.2 };

        simulation.Run(TimeSpan.FromMinutes(5));

        await Assert.That(simulation.Changes).IsEmpty();
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.TooFewTests);
    }

    [Test]
    public async Task No_Trial_Starts_While_Trials_That_Were_Put_Back_Exceed_A_Tenth_Of_The_Run()
    {
        // Slow tests make a trial long: 15 s to settle and a window after it. What keeps
        // adaptive parallelism from costing much against a fixed limit is that no new trial
        // starts while the time spent at limits that did not help is over a tenth of the run.
        // That is a rule for starting a trial, not a cap on the time: the trial that takes
        // the total over the tenth runs to its end.
        var simulation = new Simulation(Limits)
        {
            // One test a second at any limit: each slot takes 16 s, and no raise helps.
            Throughput = _ => 1,
        };

        var onTrial = TimeSpan.Zero;
        var total = TimeSpan.FromMinutes(30);

        for (var elapsed = TimeSpan.Zero; elapsed < total; elapsed += TimeSpan.FromMilliseconds(250))
        {
            simulation.Step();

            if (simulation.Policy.Limit != Limits.Initial)
            {
                onTrial += TimeSpan.FromMilliseconds(250);
            }
        }

        await Assert.That(simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.Probe)).IsGreaterThan(1);

        // Each trial started while the total was within a tenth and added its own length,
        // so the total stays within a tenth plus one trial.
        await Assert.That(onTrial).IsLessThan(TimeSpan.FromTicks((long) (total.Ticks * 0.15)));
    }

    [Test]
    public async Task Trials_Of_Different_Limits_Share_One_Allowance()
    {
        // The session-wide limit and a [ParallelLimiter] each put a trial back. Counted
        // apart, each would see half of what the two cost the run together.
        var budget = new AdaptiveExplorationBudget();
        var sample = new AdaptiveSample(TimeSpan.FromMilliseconds(250), 0.2, 0.2, 0.3, TimeSpan.Zero, CompletedTests: 40, LimitReached: true);

        // Sixteen tests' worth of throughput whatever the limit, so its raise is put back.
        var first = new AdaptiveParallelismPolicy(Limits, processorCount: 4, startupLowerHold: TimeSpan.Zero, explorationBudget: budget);
        var putBack = false;

        for (var i = 0; i < 400 && !putBack; i++)
        {
            budget.Advance(sample.Elapsed);
            putBack = first.OnSample(sample).Change == AdaptiveLimitChange.ProbeReverted;
        }

        await Assert.That(putBack).IsTrue();
        await Assert.That(budget.IsSpent).IsTrue();

        // Another limit, with a steady throughput and room to rise: its first trial has to
        // wait for the allowance the other limit used.
        var second = new AdaptiveParallelismPolicy(Limits, processorCount: 4, startupLowerHold: TimeSpan.Zero, explorationBudget: budget);

        for (var i = 0; i < 12; i++)
        {
            budget.Advance(sample.Elapsed);
            await Assert.That(second.OnSample(sample).Change).IsEqualTo(AdaptiveLimitChange.None);
        }

        await Assert.That(second.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.ExplorationBudget);
    }

    [Test]
    public async Task A_Lowering_Of_Slow_Tests_Is_Not_Judged_Before_The_Lower_Limit_Is_In_Effect()
    {
        // Tests that run for a minute: the limit goes from 16 to 12, and all 16 are still
        // running. CPU time measured now is that of the limit the lowering came from, and
        // would keep it without having seen what it costs.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,
            OwnCores = _ => 4,
        };

        simulation.RunUntilChange();
        await Assert.That(simulation.Policy.Limit).IsEqualTo(12);

        simulation.OverLimit = true;
        simulation.Run(TimeSpan.FromSeconds(20));

        // Still waiting, where two windows of 5 s would have kept the lowering.
        await Assert.That(simulation.Changes.Count).IsEqualTo(1);
        await Assert.That(simulation.Policy.IsBusy).IsTrue();

        // The tests outlast the trial, so nothing was learned and the limit goes back.
        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.LowerNotJudged));
    }

    [Test]
    public async Task A_Lowering_That_Could_Not_Be_Judged_Is_Not_Held_Against_Later_Trials()
    {
        // Nothing spoke against it: the tests only ran longer than the measurement. Charged
        // as a trial that was put back, about 45 s of it would block every raise for minutes.
        var budget = new AdaptiveExplorationBudget();
        var policy = new AdaptiveParallelismPolicy(Limits, processorCount: 4, startupLowerHold: TimeSpan.Zero, explorationBudget: budget);
        var saturated = new AdaptiveSample(TimeSpan.FromMilliseconds(250), 1.0, 1.0, 0.3, TimeSpan.FromMilliseconds(150), CompletedTests: 0, LimitReached: true, OwnCores: 4);
        var changes = new List<AdaptiveDecision>();

        for (var i = 0; i < 2400 && changes.Count < 2; i++)
        {
            budget.Advance(saturated.Elapsed);

            // Over the limit from the moment it is lowered: the tests never finish.
            var decision = policy.OnSample(saturated with { OverLimit = changes.Count == 1 });

            if (decision.Change != AdaptiveLimitChange.None)
            {
                changes.Add(decision);
            }
        }

        await Assert.That(changes.Select(x => x.Change)).IsEquivalentTo([AdaptiveLimitChange.CpuSaturation, AdaptiveLimitChange.LowerNotJudged]);
        await Assert.That(budget.IsSpent).IsFalse();
    }

    [Test]
    public async Task Cpu_Time_From_Before_Child_Processes_Were_Counted_Is_Not_A_Baseline_For_A_Lowering()
    {
        // Browser tests: the test process alone uses under one processor. Child processes
        // are read only from the moment the CPUs are saturated, which is when a lowering
        // can start. Judged against a window from before, any lowering would be kept:
        // six processors' worth against less than one.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,
            OwnCores = _ => 0.8,
        };

        // A whole window of this process alone, and a lowering starts on it.
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation));

        // The reading of the child processes starts. Every test fewer is CPU time given up.
        simulation.OwnCoresChangedBasis = true;
        simulation.OwnCores = limit => limit * 0.375;
        simulation.Step();
        simulation.OwnCoresChangedBasis = false;

        // The lowering in progress is given up: its baseline no longer means anything.
        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.LowerCpuMeasurementChanged));

        simulation.Run(TimeSpan.FromMinutes(5));

        // Measured alike, 4.5 processors' worth at 12 is less than the 6 at 16, so every
        // later lowering is put back, where the 0.8 from before would have kept it.
        await Assert.That(simulation.Changes.Skip(2).Select(x => x.Change)).Contains(AdaptiveLimitChange.LowerRevertedForCpuTime);
        await Assert.That(simulation.Changes.Min(x => x.Limit)).IsEqualTo(12);
        await Assert.That(simulation.Policy.Limit).IsGreaterThanOrEqualTo(12);
    }

    [Test]
    public async Task A_Lowering_Of_Slow_Tests_Is_Judged_Once_The_Tests_That_Were_Running_Have_Finished()
    {
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,
            OwnCores = _ => 4,
        };

        simulation.RunUntilChange();

        simulation.OverLimit = true;
        simulation.Run(TimeSpan.FromSeconds(20));
        simulation.OverLimit = false;

        // Two windows of CPU time at the lower limit, then the next step down.
        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(9, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task Memory_Pressure_Ends_A_Run_Of_Lowerings_Judged_By_Cpu_Time()
    {
        // A lowering judged by CPU time is in progress, against four processors' worth.
        var simulation = new Simulation(new ParallelismLimits(Initial: 32, Minimum: 1, Maximum: 64))
        {
            CpuUtilization = 1.0,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 0.2,
            OwnCores = _ => 4,
        };

        simulation.RunUntilChange();
        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(24, AdaptiveLimitChange.CpuSaturation));

        simulation.MemoryLoad = 1.1;
        simulation.RunUntilChanges(2);
        await Assert.That(simulation.Changes[1].Change).IsEqualTo(AdaptiveLimitChange.MemoryPressure);
        simulation.MemoryLoad = 0.3;

        // A later phase uses two processors' worth, and keeps using them with fewer tests.
        // Judged against the four from before the memory pressure, the lowering would be put back.
        simulation.OwnCores = _ => 2;
        simulation.Run(TimeSpan.FromMinutes(3));

        await Assert.That(simulation.Changes.Where(x => x.Change is AdaptiveLimitChange.LowerReverted or AdaptiveLimitChange.LowerRevertedForCpuTime)).IsEmpty();
    }

    [Test]
    public async Task Starts_No_Trial_While_A_Limiter_Is_On_Trial()
    {
        var simulation = new Simulation(Limits) { TrialsBlocked = true };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.LimiterTrial);

        // Saturated CPUs start no lowering either.
        simulation.CpuUtilization = 1.0;
        simulation.QueueDelay = TimeSpan.FromSeconds(1);
        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();

        simulation.TrialsBlocked = false;
        simulation.RunUntilChange();

        await Assert.That(simulation.Changes.Select(x => x.Change)).IsEquivalentTo([AdaptiveLimitChange.CpuSaturation]);
    }

    [Test]
    public async Task Abandoning_A_Trial_Puts_The_Limit_Back_Without_A_Longer_Wait()
    {
        var simulation = new Simulation(Limits);

        simulation.RunUntilChange();
        await Assert.That(simulation.Policy.Limit).IsEqualTo(24);

        var decision = simulation.Policy.Abandon(TimeSpan.FromMilliseconds(250));

        await Assert.That(decision).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.TrialAbandoned));
        await Assert.That(simulation.Policy.IsBusy).IsTrue();

        // Nothing was learned, so the raise is tried again as soon as two windows agree.
        simulation.Run(TimeSpan.FromSeconds(4));

        await Assert.That(simulation.Changes.Select(x => x.Change)).IsEquivalentTo([AdaptiveLimitChange.Probe, AdaptiveLimitChange.Probe]);
    }

    [Test]
    public async Task Abandoning_Without_A_Trial_Only_Starts_The_Measurements_Over()
    {
        var simulation = new Simulation(Limits);

        // One window in, one short of the two that have to agree.
        simulation.Run(TimeSpan.FromSeconds(1));

        var decision = simulation.Policy.Abandon(TimeSpan.FromMilliseconds(250));

        await Assert.That(decision).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.None));

        // The window before the change no longer counts toward the two.
        simulation.Run(TimeSpan.FromSeconds(1));
        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Does_Not_Raise_Before_Two_Windows_Agree()
    {
        var simulation = new Simulation(Limits);

        // One window is not enough: the first raise waits for a second that agrees with it.
        simulation.Run(TimeSpan.FromSeconds(1.75));
        await Assert.That(simulation.Changes).IsEmpty();

        simulation.Step();
        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(24, AdaptiveLimitChange.Probe)]);
    }

    [Test]
    public async Task Does_Not_Raise_While_Tests_Wait_On_A_Shared_Fixture_Then_Finish_Together()
    {
        // Quick tests first. Then every slot holds a test waiting for one fixture, and nothing
        // completes. Then the fixture is ready and they all finish at once. The CPUs are idle
        // throughout, and every slot is in use.
        var simulation = new Simulation(Limits);
        simulation.Run(TimeSpan.FromSeconds(1));

        simulation.Throughput = _ => 2;
        simulation.Run(TimeSpan.FromSeconds(6));

        simulation.Throughput = _ => 400;
        simulation.Run(TimeSpan.FromSeconds(1));

        await Assert.That(simulation.Changes).IsEmpty();

        // With tests completing again, the pooled baseline can support an exploratory raise.
        simulation.Throughput = limit => limit * TestsPerSecondPerSlot;
        simulation.Run(TimeSpan.FromSeconds(4));

        await Assert.That(simulation.Changes.Select(x => x.Change)).Contains(AdaptiveLimitChange.NoisyProbe);
    }

    [Test]
    [Arguments(120, false)]
    [Arguments(150, true)]
    public async Task Above_Idle_Cpu_Raises_Only_When_Consecutive_Windows_Are_Within_The_Gain_A_Raise_Must_Show(int otherWindowThroughput, bool raises)
    {
        // One-second windows that alternate between 160 tests per second and the other figure:
        // 25% apart, or 6%. A raise has to show 15%.
        var simulation = new Simulation(Limits) { CpuUtilization = 0.6 };

        for (var second = 0; second < 20 && simulation.Changes.Count == 0; second++)
        {
            var throughput = second % 2 == 0 ? 160 : otherWindowThroughput;
            simulation.Throughput = _ => throughput;
            simulation.Run(TimeSpan.FromSeconds(1));
        }

        await Assert.That(simulation.Changes.Any(x => x.Change == AdaptiveLimitChange.Probe)).IsEqualTo(raises);
    }

    [Test]
    public async Task Undoes_A_Raise_As_Soon_As_It_Leaves_The_Cpus_Busy()
    {
        var simulation = new Simulation(Limits);
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(24, AdaptiveLimitChange.Probe));

        // The extra tests are CPU-bound. One busy sample can be a burst; the second undoes it.
        simulation.CpuUtilization = 0.97;
        simulation.Step();
        await Assert.That(simulation.Changes.Count).IsEqualTo(1);

        simulation.Step();
        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.ProbeAborted));
    }

    [Test]
    public async Task Does_Not_Keep_A_Raise_That_Leaves_The_Cpus_Busy_On_Average()
    {
        var simulation = new Simulation(Limits);
        simulation.RunUntilChange();

        // Never busy two samples in a row, so the raise reaches its verdict, and throughput
        // followed the limit. The window still averages 92% CPU.
        for (var i = 0; simulation.Changes.Count == 1 && i < 100; i++)
        {
            simulation.CpuUtilization = i % 2 == 0 ? 0.99 : 0.85;
            simulation.Step();
        }

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.ProbeReverted));
    }

    [Test]
    public async Task Busy_Cpus_Do_Not_Undo_A_Raise_Back_Toward_The_Starting_Limit()
    {
        var simulation = new Simulation(Limits) { MemoryLoad = 1.05 };
        simulation.Run(TimeSpan.FromSeconds(1));

        // Other processes keep the CPUs busy. Below the starting limit that is no evidence
        // against this process, so the way back is judged on throughput alone.
        simulation.MemoryLoad = 0.3;
        simulation.CpuUtilization = 0.97;
        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.ProbeAborted);
        await Assert.That(simulation.Policy.Limit).IsEqualTo(Limits.Initial);
    }

    [Test]
    public async Task Busy_Cpus_Alone_Lower_A_Limit_Above_The_Starting_One()
    {
        var simulation = new Simulation(Limits);
        simulation.Run(TimeSpan.FromSeconds(8));
        await Assert.That(simulation.Policy.Limit).IsGreaterThan(Limits.Initial);

        // The tests turn CPU-bound: sixteen at once now do as much as any higher number. No
        // work queues for a thread and the system reports no waiting tasks.
        simulation.Throughput = _ => 16 * TestsPerSecondPerSlot;
        simulation.CpuUtilization = 0.99;
        simulation.Run(TimeSpan.FromSeconds(60));

        // Back down to the starting limit, and no further: there, busy CPUs alone prove nothing.
        await Assert.That(simulation.Policy.Limit).IsEqualTo(Limits.Initial);
        await Assert.That(simulation.Changes.Where(x => x.Change is AdaptiveLimitChange.LowerReverted or AdaptiveLimitChange.LowerRevertedForCpuTime)).IsEmpty();
    }

    [Test]
    public async Task Failed_Raises_Are_Never_More_Than_Half_A_Minute_Apart()
    {
        var simulation = new Simulation(Limits)
        {
            Throughput = limit => Math.Min(limit, 16) * TestsPerSecondPerSlot,
        };

        simulation.Run(TimeSpan.FromMinutes(10));
        var probesBefore = simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.Probe);

        // Each failed raise is followed by a 30 s hold, the raise itself and its verdict.
        simulation.Run(TimeSpan.FromMinutes(5));
        var probes = simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.Probe) - probesBefore;

        await Assert.That(probes).IsBetween(7, 10);
    }

    [Test]
    public async Task Does_Not_Raise_Without_Cpu_Headroom()
    {
        var simulation = new Simulation(Limits) { CpuUtilization = 0.9 };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Does_Not_Raise_Without_Memory_Headroom()
    {
        var simulation = new Simulation(Limits) { MemoryLoad = 0.9 };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Does_Not_Raise_While_Work_Queues_For_A_Thread()
    {
        var simulation = new Simulation(Limits) { QueueDelay = TimeSpan.FromMilliseconds(200) };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Does_Not_Raise_When_The_Limit_Is_Not_What_Holds_Tests_Back()
    {
        var simulation = new Simulation(Limits) { LimitReached = false };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Does_Not_Raise_When_Tests_Are_Too_Slow_To_Measure()
    {
        // One test every ten seconds: three in the longest window.
        var simulation = new Simulation(Limits) { Throughput = _ => 0.1 };

        simulation.Run(TimeSpan.FromMinutes(2));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Memory_Pressure_Halves_The_Limit_Then_Waits_For_It_To_Take_Effect()
    {
        var simulation = new Simulation(Limits) { MemoryLoad = 1.05 };

        simulation.Run(TimeSpan.FromSeconds(2));

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(8, AdaptiveLimitChange.MemoryPressure)]);
    }

    [Test]
    public async Task Failed_Raises_Do_Not_Lengthen_The_Wait_After_Memory_Pressure()
    {
        // A minute of failed raises: the next one would wait 30 s.
        var simulation = new Simulation(Limits)
        {
            Throughput = limit => Math.Min(limit, 16) * TestsPerSecondPerSlot,
        };
        simulation.Run(TimeSpan.FromSeconds(60));

        // Let a raise that is on trial be put back first.
        for (var i = 0; i < 100 && simulation.Policy.Limit != Limits.Initial; i++)
        {
            simulation.Step();
        }

        simulation.MemoryLoad = 1.05;
        simulation.Step();
        await Assert.That(simulation.Policy.Limit).IsEqualTo(8);

        // The limit that caused the pressure is off limits for 15 s, as after any first pressure.
        simulation.MemoryLoad = 0.3;
        simulation.Run(TimeSpan.FromSeconds(19));

        // Back at the starting limit, or already trying a raise from it.
        await Assert.That(simulation.Policy.Limit).IsGreaterThanOrEqualTo(Limits.Initial);
    }

    [Test]
    public async Task Sustained_Memory_Pressure_Stops_At_The_Minimum()
    {
        var simulation = new Simulation(Limits) { MemoryLoad = 1.05 };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(8, AdaptiveLimitChange.MemoryPressure),
            new AdaptiveDecision(4, AdaptiveLimitChange.MemoryPressure),
        ]);
    }

    [Test]
    public async Task Returns_To_The_Starting_Limit_In_Steps_After_Pressure_Eases()
    {
        var simulation = new Simulation(Limits) { MemoryLoad = 1.05 };
        simulation.Run(TimeSpan.FromSeconds(1));

        simulation.MemoryLoad = 0.3;
        simulation.Run(TimeSpan.FromSeconds(10));

        // Halfway back at first: the limit that caused pressure is off limits while it is recent.
        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(8, AdaptiveLimitChange.MemoryPressure),
            new AdaptiveDecision(12, AdaptiveLimitChange.Recovery),
        ]);

        simulation.Run(TimeSpan.FromSeconds(10));

        await Assert.That(simulation.Changes[2]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.Recovery));
    }

    [Test]
    public async Task Cpu_Lowering_Requires_Five_Continuous_Seconds_Of_Saturation()
    {
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
        };

        // Enough completions to judge a lowering, but neither burst lasts five seconds.
        simulation.Run(TimeSpan.FromSeconds(4.75));
        simulation.QueueDelay = TimeSpan.Zero;
        simulation.Step();
        simulation.QueueDelay = TimeSpan.FromMilliseconds(150);
        simulation.Run(TimeSpan.FromSeconds(4.75));
        await Assert.That(simulation.Changes).IsEmpty();

        simulation.Step();
        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);
    }

    [Test]
    public async Task One_Delayed_Saturated_Sample_Cannot_Start_A_Lowering()
    {
        var simulation = new Simulation(Limits) { CpuUtilization = 0.85 };
        simulation.Run(TimeSpan.FromSeconds(3));

        var sample = new AdaptiveSample(TimeSpan.FromSeconds(5), 1, 1, 0.3,
            TimeSpan.FromMilliseconds(150), CompletedTests: 800, LimitReached: true);
        var first = simulation.Policy.OnSample(sample);
        await Assert.That(first.Change).IsEqualTo(AdaptiveLimitChange.None);

        var second = simulation.Policy.OnSample(sample with { Elapsed = TimeSpan.FromMilliseconds(250), CompletedTests = 40 });
        await Assert.That(second).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation));
    }

    [Test]
    public async Task Keeps_Lowering_For_Cpu_Saturation_While_Throughput_Holds()
    {
        // Four CPUs' worth of work, whatever the limit: fewer tests at once lose nothing.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };

        simulation.Run(TimeSpan.FromSeconds(20));

        await Assert.That(simulation.Changes.Where(x => x.Change is AdaptiveLimitChange.LowerReverted or AdaptiveLimitChange.LowerRevertedForCpuTime)).IsEmpty();
        await Assert.That(simulation.Policy.Limit).IsEqualTo(Limits.Minimum);
    }

    [Test]
    public async Task Does_Not_Lower_For_Cpu_Saturation_Below_The_Processor_Count()
    {
        // Twelve processors: with twelve tests running, this process no longer oversubscribes them.
        var simulation = new Simulation(Limits, processorCount: 12)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            CpuStalled = true,
            Throughput = _ => 12 * TestsPerSecondPerSlot,
        };

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Changes.Min(x => x.Limit)).IsEqualTo(12);
    }

    [Test]
    public async Task Reverts_A_Lowering_For_Cpu_Saturation_That_Costs_Throughput()
    {
        // The CPUs are saturated, but every slot taken away is throughput lost all the same.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
        };

        simulation.Run(TimeSpan.FromSeconds(10));

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(16, AdaptiveLimitChange.LowerReverted),
        ]);
    }

    [Test]
    public async Task A_Loss_In_The_Second_Window_Can_Reject_A_Lowering()
    {
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);

        // The first window after the lowering loses nothing, so the trial goes on.
        simulation.Run(TimeSpan.FromSeconds(2));
        await Assert.That(simulation.Changes.Count).IsEqualTo(1);

        // The second shows a loss: the first was luck, and the lowering is put back.
        simulation.Throughput = _ => 2 * TestsPerSecondPerSlot;
        simulation.Run(TimeSpan.FromSeconds(2));

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.LowerReverted));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Holds_The_Limit_While_Other_Processes_Saturate_The_Cpus(bool cpuStalled)
    {
        // Regression test for #7894: three test processes share a runner. The CPUs are
        // saturated and work queues for them, but this process uses under a third. Throughput
        // does not depend on the limit, so a lowering would have been kept.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            ProcessCpuUtilization = 0.3,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            CpuStalled = cpuStalled,
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };

        simulation.Run(TimeSpan.FromMinutes(5));

        await Assert.That(simulation.Changes).IsEmpty();
        await Assert.That(simulation.Policy.HeldForOutsideLoad).IsTrue();
    }

    [Test]
    public async Task Lowers_Once_This_Process_Is_What_Saturates_The_Cpus()
    {
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            ProcessCpuUtilization = 0.3,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.Run(TimeSpan.FromSeconds(30));
        await Assert.That(simulation.Changes).IsEmpty();

        // The other processes finish, and this one takes the CPUs they leave.
        simulation.ProcessCpuUtilization = AdaptiveParallelismPolicy.OwnSaturationShare;
        simulation.RunUntilChange();

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);
        await Assert.That(simulation.Policy.HeldForOutsideLoad).IsFalse();
    }

    [Test]
    public async Task Other_Processes_Saturating_The_Cpus_Still_Lower_A_Limit_Above_The_Starting_One()
    {
        var simulation = new Simulation(Limits);
        simulation.Run(TimeSpan.FromSeconds(60));
        await Assert.That(simulation.Policy.Limit).IsGreaterThan(Limits.Initial);

        // A limit above the starting one has to prove itself, whoever keeps the CPUs busy.
        simulation.CpuUtilization = 0.99;
        simulation.ProcessCpuUtilization = 0.2;
        simulation.Throughput = _ => 4 * TestsPerSecondPerSlot;
        simulation.Run(TimeSpan.FromMinutes(2));

        // And it stops at the starting limit, which other processes' load does not lower.
        await Assert.That(simulation.Policy.Limit).IsEqualTo(Limits.Initial);
    }

    [Test]
    public async Task Waits_Longer_Before_Each_Lowering_After_A_Failed_One()
    {
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
        };

        simulation.Run(TimeSpan.FromSeconds(60));

        // Each rejected lowering doubles the hold, first to 15 seconds and then to 30.
        await Assert.That(simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.CpuSaturation)).IsEqualTo(3);
        await Assert.That(simulation.Changes.Min(x => x.Limit)).IsEqualTo(12);
    }

    [Test]
    public async Task Stalled_Tasks_Lower_The_Limit_Whatever_The_Utilization()
    {
        // A container that its CPU quota throttles before its CPUs read as saturated.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.6,
            CpuStalled = true,
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };

        simulation.RunUntilChange();

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);
    }

    [Test]
    public async Task Does_Not_Raise_While_Tasks_Are_Stalled()
    {
        // Lowering is put back because throughput follows the limit, and nothing is raised.
        var simulation = new Simulation(Limits) { CpuUtilization = 0.6, CpuStalled = true };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.Probe);
        await Assert.That(simulation.Changes.Max(x => x.Limit)).IsEqualTo(Limits.Initial);
    }

    [Test]
    public async Task Several_Lowerings_Cannot_Each_Give_A_Little_Throughput_Away()
    {
        // Each step down costs 5%: within the allowance alone, beyond it together.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = limit => limit switch
            {
                >= 16 => 100,
                >= 12 => 95,
                _ => 90,
            },
        };

        simulation.RunUntilChanges(3);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(9, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(12, AdaptiveLimitChange.LowerReverted),
        ]);

        // Retries of the rejected step, and raises that are tried and put back in between,
        // are still judged against the throughput before the first lowering.
        simulation.Run(TimeSpan.FromMinutes(10));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(12);
        await Assert.That(simulation.Changes.Count(x => x.Limit == 9)).IsEqualTo(1);
        await Assert.That(simulation.Changes.Count(x => x.Limit == 11)).IsEqualTo(1);
        await Assert.That(simulation.Changes.Count(x => x.Change == AdaptiveLimitChange.LowerReverted)).IsEqualTo(2);
    }

    [Test]
    public async Task Tries_The_Way_Back_To_The_Starting_Limit_Without_Cpu_Headroom()
    {
        var simulation = new Simulation(Limits) { MemoryLoad = 1.05 };
        simulation.Run(TimeSpan.FromSeconds(1));

        // Memory has eased, but other processes keep the CPUs busy.
        simulation.MemoryLoad = 0.3;
        simulation.CpuUtilization = 0.9;
        simulation.Run(TimeSpan.FromSeconds(40));

        // No free recovery without headroom: each step back is a trial, kept because
        // throughput follows the limit. The first waits for the hold after the pressure.
        await Assert.That(simulation.Changes.Take(3)).IsEquivalentTo(
        [
            new AdaptiveDecision(8, AdaptiveLimitChange.MemoryPressure),
            new AdaptiveDecision(12, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(16, AdaptiveLimitChange.Probe),
        ]);
        await Assert.That(simulation.Policy.Limit).IsEqualTo(16);
    }

    [Test]
    public async Task Keeps_A_Lowering_Through_An_Idle_Window()
    {
        // Four CPUs' worth of work, whatever the limit.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);

        // The CPUs go idle while the lowering is on trial, and stay idle after it is kept.
        simulation.CpuUtilization = 0.2;
        simulation.QueueDelay = TimeSpan.Zero;
        simulation.Run(TimeSpan.FromSeconds(10));

        await Assert.That(simulation.Changes.Count).IsEqualTo(1);
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.KeepingLowerLimit);

        // Once they have been idle for InitialRecoveryHold, the limit returns.
        simulation.Run(TimeSpan.FromSeconds(10));

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.Recovery));
    }

    [Test]
    public async Task Undoes_A_Kept_Lowering_Early_When_It_Starts_To_Cost_Throughput_On_Idle_Cpus()
    {
        // The Dekaf unit test report in #7915: lowered while the CPUs were busy, then the
        // slots filled with tests that wait on timeouts. For ten seconds 30 tests started
        // where thousands had, at 2% CPU, and the limit stayed down for the whole wait.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveDecision(12, AdaptiveLimitChange.CpuSaturation)]);

        // The lowering costs nothing and is kept.
        simulation.CpuUtilization = 0.02;
        simulation.QueueDelay = TimeSpan.Zero;
        simulation.Run(TimeSpan.FromSeconds(3));
        await Assert.That(simulation.Changes.Count).IsEqualTo(1);
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.KeepingLowerLimit);

        // Now slow tests hold the slots: a quarter of the throughput, with tests waiting.
        simulation.Throughput = _ => TestsPerSecondPerSlot;
        simulation.Run(TimeSpan.FromSeconds(5));

        // Back up well inside InitialRecoveryHold, which idle CPUs alone must wait out.
        await Assert.That(simulation.Changes.Count).IsEqualTo(2);
        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(16, AdaptiveLimitChange.Recovery));
    }

    [Test]
    public async Task Leaves_Its_Part_Of_A_Shared_Budget_When_The_Busy_Cpus_Are_Not_The_Members_Doing()
    {
        // The shared budget report in #7915: two I/O-bound test processes on a runner that
        // containers kept at 92% CPU. Each used 12% of it, started at a part of 4, and
        // stayed there because no raise could show a gain. Without a budget they ran at 8
        // and finished 20 to 50 seconds sooner.
        var simulation = new Simulation(new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32))
        {
            CpuUtilization = 0.92,
            ProcessCpuUtilization = 0.12,
            BudgetMembers = 2,
        };
        simulation.Policy.Rebase(TimeSpan.Zero, 4);

        simulation.Run(TimeSpan.FromSeconds(30));

        // Back to where it would be without a budget, and no further: above that a raise
        // needs headroom and a measured gain, as for any process.
        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(6, AdaptiveLimitChange.PartOutgrown),
            new AdaptiveDecision(8, AdaptiveLimitChange.PartOutgrown),
        ]);
    }

    [Test]
    public async Task Still_Leaves_Its_Part_After_A_Raise_To_The_Starting_Limit_Was_Put_Back()
    {
        // The members keep the CPUs busy, so the way up from the part is a trial. It
        // reaches the starting limit, brings nothing, and is put back.
        var simulation = new Simulation(new ParallelismLimits(Initial: 6, Minimum: 2, Maximum: 32))
        {
            CpuUtilization = 0.97,
            ProcessCpuUtilization = 0.45,
            BudgetMembers = 2,
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.Policy.Rebase(TimeSpan.Zero, 4);
        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(6, AdaptiveLimitChange.Probe),
            new AdaptiveDecision(4, AdaptiveLimitChange.ProbeReverted),
        ]);

        // The limit is still where the part put it. When the load turns out to be someone
        // else's, it leaves the part as it would have before the trial.
        simulation.ProcessCpuUtilization = 0.12;
        simulation.RunUntilChanges(3);

        await Assert.That(simulation.Changes[2]).IsEqualTo(new AdaptiveDecision(6, AdaptiveLimitChange.PartOutgrown));
    }

    [Test]
    public async Task Still_Leaves_Its_Part_After_A_Lowering_From_It_Was_Put_Back()
    {
        // A part of 8 of a starting limit of 16. The process saturates the CPUs, so a
        // lowering to 6 is tried. It costs throughput and is put back.
        var simulation = new Simulation(Limits)
        {
            CpuUtilization = 0.99,
            QueueDelay = TimeSpan.FromMilliseconds(150),
            BudgetMembers = 2,

            // Too little free memory to try a raise, which would otherwise come first.
            MemoryLoad = 0.9,
        };
        simulation.Policy.Rebase(TimeSpan.Zero, 8);
        simulation.RunUntilChanges(2);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveDecision(6, AdaptiveLimitChange.CpuSaturation),
            new AdaptiveDecision(8, AdaptiveLimitChange.LowerReverted),
        ]);

        // Back at the part, and still there because of the part: when other load is what
        // keeps the CPUs busy, the limit leaves it.
        simulation.CpuUtilization = 0.92;
        simulation.QueueDelay = TimeSpan.Zero;
        simulation.ProcessCpuUtilization = 0.12;
        simulation.MemoryLoad = 0.3;
        simulation.RunUntilChanges(3);

        await Assert.That(simulation.Changes[2]).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.PartOutgrown));
    }

    [Test]
    public async Task Does_Not_Leave_Its_Part_On_A_Cpu_Share_From_Before_Child_Processes_Were_Counted()
    {
        // Tests that drive browsers: the test process alone uses 2% of the CPUs, and with
        // its child processes 45%. Their reading starts partway through a window, and the
        // average over the whole window would pass for a process that causes little load.
        var simulation = new Simulation(new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32))
        {
            CpuUtilization = 0.97,
            ProcessCpuUtilization = 0.02,
            BudgetMembers = 2,

            // Slow enough that a window lasts several samples, and the same at every
            // limit, so a raise that is tried brings nothing and is put back.
            Throughput = _ => 8,
        };
        simulation.Policy.Rebase(TimeSpan.Zero, 4);

        // Past the settling time and into the first window, then the child processes are read.
        simulation.Run(TimeSpan.FromSeconds(1.5));
        simulation.ProcessCpuUtilization = 0.45;
        simulation.OwnCoresChangedBasis = true;
        simulation.Step();
        simulation.OwnCoresChangedBasis = false;

        simulation.Run(TimeSpan.FromSeconds(30));

        // Raises may be tried, as for any limit. The part is not left on the mixed figure.
        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.PartOutgrown);
    }

    [Test]
    public async Task Does_Not_Leave_Its_Part_Before_Its_Child_Processes_Have_Been_Read()
    {
        // The CPUs are 85% busy and the test process alone uses 2% of them. Whether its
        // browsers use the rest is not known yet, so the part holds.
        var simulation = new Simulation(new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32))
        {
            CpuUtilization = 0.85,
            ProcessCpuUtilization = 0.02,
            ProcessShareCountsChildProcesses = false,
            BudgetMembers = 2,
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.Policy.Rebase(TimeSpan.Zero, 4);
        simulation.Run(TimeSpan.FromSeconds(20));

        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.PartOutgrown);

        // Read, and they turn out to use little: the load is someone else's.
        simulation.ProcessShareCountsChildProcesses = true;
        simulation.OwnCoresChangedBasis = true;
        simulation.Step();
        simulation.OwnCoresChangedBasis = false;
        simulation.Run(TimeSpan.FromSeconds(20));

        await Assert.That(simulation.Changes.Select(x => x.Change)).Contains(AdaptiveLimitChange.PartOutgrown);
    }

    [Test]
    public async Task Stays_At_Its_Part_Of_A_Shared_Budget_When_The_Members_Keep_The_Cpus_Busy()
    {
        // What the budget is for: two CPU-bound test processes that would oversubscribe the
        // machine between them. More tests bring nothing, so the part holds.
        var simulation = new Simulation(new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32))
        {
            CpuUtilization = 0.97,
            ProcessCpuUtilization = 0.45,
            BudgetMembers = 2,
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };
        simulation.Policy.Rebase(TimeSpan.Zero, 4);

        // The first window that ends says why: the CPUs, not "throughput kept changing".
        for (var i = 0; i < 40 && simulation.Policy.RaiseBlocker == AdaptiveRaiseBlocker.None; i++)
        {
            simulation.Step();
        }

        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.CpuBusy);

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Changes.Select(x => x.Change)).DoesNotContain(AdaptiveLimitChange.PartOutgrown);
        await Assert.That(simulation.Policy.Limit).IsLessThanOrEqualTo(6);
    }

    [Test]
    public async Task Settles_When_The_Cpus_Alternate_Between_Busy_And_Idle()
    {
        // Regression test for #7889: tests that alternate between CPU-bound work and waiting,
        // five seconds of each, at a throughput the limit does not change.
        var simulation = new Simulation(Limits)
        {
            Throughput = _ => 4 * TestsPerSecondPerSlot,
        };

        var changesByMinute = new List<int>();

        for (var minute = 0; minute < 8; minute++)
        {
            var before = simulation.Changes.Count;

            for (var phase = 0; phase < 12; phase++)
            {
                var busy = phase % 2 == 0;
                simulation.CpuUtilization = busy ? 0.99 : 0.2;
                simulation.QueueDelay = busy ? TimeSpan.FromMilliseconds(150) : TimeSpan.Zero;
                simulation.Run(TimeSpan.FromSeconds(5));
            }

            changesByMinute.Add(simulation.Changes.Count - before);
        }

        // The limit goes down in the first minute and stays there, apart from a trial of the
        // way back every two minutes (a raise and its undoing). Without the wait before
        // returning it moved 7 or 8 times in every minute.
        await Assert.That(simulation.Policy.Limit).IsEqualTo(Limits.Minimum);
        await Assert.That(changesByMinute.Skip(4).Sum()).IsLessThanOrEqualTo(4);
    }

    [Test]
    public async Task Reports_Why_It_Does_Not_Raise()
    {
        var simulation = new Simulation(Limits) { LimitReached = false };
        simulation.Run(TimeSpan.FromSeconds(3));
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.LimitNotReached);

        simulation = new Simulation(Limits) { CpuUtilization = 0.85 };
        simulation.Run(TimeSpan.FromSeconds(3));
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.CpuBusy);

        simulation = new Simulation(Limits) { MemoryLoad = 0.9 };
        simulation.Run(TimeSpan.FromSeconds(3));
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.MemoryBusy);

        simulation = new Simulation(new ParallelismLimits(Initial: 16, Minimum: 4, Maximum: 16));
        simulation.Run(TimeSpan.FromSeconds(3));
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.AtMaximum);

        // A raise that brought nothing has just been put back.
        simulation = new Simulation(Limits) { Throughput = limit => Math.Min(limit, 16) * TestsPerSecondPerSlot };
        simulation.Run(TimeSpan.FromSeconds(8));
        await Assert.That(simulation.Policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.WaitingAfterFailedRaise);
    }

    [Test]
    public async Task Busy_Cpus_Alone_Do_Not_Lower_The_Limit()
    {
        var simulation = new Simulation(Limits) { CpuUtilization = 0.99 };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Memory_Pressure_During_A_Probe_Lowers_From_The_Probed_Limit()
    {
        var simulation = new Simulation(Limits);
        simulation.RunUntilChange();
        await Assert.That(simulation.Changes[0]).IsEqualTo(new AdaptiveDecision(24, AdaptiveLimitChange.Probe));

        simulation.MemoryLoad = 1.05;
        simulation.Step();

        await Assert.That(simulation.Changes[1]).IsEqualTo(new AdaptiveDecision(12, AdaptiveLimitChange.MemoryPressure));
    }

    [Test]
    public async Task Limit_Stays_Within_Its_Bounds_Under_Changing_Load()
    {
        var simulation = new Simulation(Limits);
        var random = new Random(7871);

        for (var i = 0; i < 2000; i++)
        {
            simulation.CpuUtilization = random.NextDouble();
            simulation.MemoryLoad = random.NextDouble() * 1.2;
            simulation.QueueDelay = TimeSpan.FromMilliseconds(random.Next(0, 300));
            simulation.LimitReached = random.Next(4) != 0;
            simulation.CpuStalled = random.Next(5) == 0;
            simulation.Step();

            await Assert.That(simulation.Policy.Limit).IsBetween(Limits.Minimum, Limits.Maximum);
        }
    }

    /// <param name="limits">The limits to move between.</param>
    /// <param name="processorCount">The number of processors the process may use.</param>
    /// <param name="relievesMemoryPressure">Whether the limit comes down under memory pressure.</param>
    /// <param name="startupHold">
    /// Whether lowerings for saturated CPUs wait as long as at the start of a run. Off unless
    /// asked for, so a test can saturate the CPUs from its first sample.
    /// </param>
    private sealed class Simulation(ParallelismLimits limits, int processorCount = 4, bool relievesMemoryPressure = true, bool startupHold = false)
    {
        private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);
        private double _partialTests;

        public AdaptiveParallelismPolicy Policy { get; } = new(limits, processorCount, relievesMemoryPressure, startupHold ? null : TimeSpan.Zero);

        public List<AdaptiveDecision> Changes { get; } = [];

        public Func<int, double> Throughput { get; set; } = limit => limit * TestsPerSecondPerSlot;

        public double CpuUtilization { get; set; } = 0.2;

        // Unset, this process is the only load on the machine.
        public double? ProcessCpuUtilization { get; set; }

        public int MemoryCeiling { get; set; } = int.MaxValue;

        public int SharedCeiling { get; set; } = int.MaxValue;

        public double MemoryLoad { get; set; } = 0.3;

        public TimeSpan QueueDelay { get; set; }

        public bool LimitReached { get; set; } = true;

        public bool CpuStalled { get; set; }

        public bool TrialsBlocked { get; set; }

        public bool PressureElsewhere { get; set; }

        public bool OverLimit { get; set; }

        public bool OwnCoresChangedBasis { get; set; }

        public int BudgetMembers { get; set; }

        public bool ProcessShareCountsChildProcesses { get; set; } = true;

        public Func<int, long> FailuresPerSample { get; set; } = _ => 0;

        // Processors' worth of CPU time the process and its child processes use at a limit.
        public Func<int, double> OwnCores { get; set; } = _ => 0;

        public bool Step()
        {
            _partialTests += Throughput(Policy.Limit) * SampleInterval.TotalSeconds;
            var completed = (long) _partialTests;
            _partialTests -= completed;

            var decision = Policy.OnSample(new AdaptiveSample(
                SampleInterval,
                CpuUtilization,
                ProcessCpuUtilization ?? CpuUtilization,
                MemoryLoad,
                QueueDelay,
                completed,
                LimitReached,
                CpuStalled,
                TrialsBlocked,
                FailuresPerSample(Policy.Limit),
                OwnCores(Policy.Limit),
                PressureElsewhere,
                OverLimit,
                OwnCoresChangedBasis,
                BudgetMembers,
                ProcessShareCountsChildProcesses,
                SharedCeiling: SharedCeiling,
                MemoryCeiling: MemoryCeiling));

            if (decision.Change == AdaptiveLimitChange.None)
            {
                return false;
            }

            Changes.Add(decision);
            return true;
        }

        public void Run(TimeSpan duration)
        {
            for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += SampleInterval)
            {
                Step();
            }
        }

        public void RunUntilChange()
        {
            for (var i = 0; i < 1000 && !Step(); i++)
            {
            }
        }

        // Simulated time, so the bound is on steps: ten simulated minutes.
        public void RunUntilChanges(int count)
        {
            for (var i = 0; i < 2400 && Changes.Count < count; i++)
            {
                Step();
            }
        }
    }
}
