#if NET
using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using TUnit.Assertions.Enums;
using TUnit.Core;
using TUnit.Core.Enums;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveParallelismV2Tests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    private static AdaptiveDecision Step(AdaptiveParallelismPolicy policy, AdaptiveSample sample, int count)
    {
        AdaptiveDecision last = default;
        for (var i = 0; i < count; i++)
        {
            last = policy.OnSample(sample);
            if (last.Change != AdaptiveLimitChange.None)
            {
                return last;
            }
        }

        return last;
    }

    [Test]
    public async Task Physics_Probe_Raises_Heterogeneous_Io_Suite_Within_Seconds_And_Keeps_When_Latency_Steady()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Noisy completions (1, 15, 0, 22...) with idle CPU, queued demand, and steady latency ratio ~1.0.
        var raised = default(AdaptiveDecision);
        var noisyCompletions = new long[] { 1, 15, 0, 22, 2, 0, 19, 3, 1, 12 };
        for (var i = 0; i < noisyCompletions.Length; i++)
        {
            raised = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.20,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.30,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: noisyCompletions[i],
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 8,
                LatencyRatio: 1.0));

            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Settle + verify over 3s with steady latency ratio ~1.04: should keep the raise (and mark strong gain).
        var verdict = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.28,
            ProcessCpuUtilization: 0.22,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.9,
            ActiveSlots: 10,
            LatencyRatio: 1.04), 24);

        // Limit should stay at 10 (or step up further), never revert back to 8.
        await Assert.That(policy.Limit).IsGreaterThanOrEqualTo(10);
        await Assert.That(verdict.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
    }

    [Test]
    public async Task Physics_Probe_Reverts_On_Latency_Inflation_From_Downstream_Bottleneck()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // 2s of headroom triggers PhysicsProbe 8 -> 12.
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 10);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Downstream DB pool queues tests: latency inflates to 1.6x (> 1.0 + 0.25 * 0.65 = 1.1625).
        var reverted = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 10,
            LatencyRatio: 1.6), 30);

        await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(reverted.Limit).IsEqualTo(8);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.LatencyInflation);
    }

    [Test]
    public async Task Hook_Wait_Blocks_Raises_When_BeforeTest_Hooks_Dominate_Slot_Time()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Tests spend 75% of slot time waiting on a SemaphoreSlim inside [Before(Test)] at 10% CPU.
        var decision = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.10,
            ProcessCpuUtilization: 0.08,
            MemoryLoad: 0.20,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            OwnCores: 0.3,
            ActiveSlots: 8,
            HookWaitShare: 0.75), 40);

        await Assert.That(decision.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(8);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.HookWait);
    }

    [Test]
    public async Task Cpu_Lowering_Is_Kept_Without_Thrashing_When_Own_Cores_Remain_Saturated()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        // Establish baseline with 2 windows of saturated CPU (own process burns ~3.9 of 4 cores).
        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.96,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 4,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 3.9,
            ActiveSlots: 8), 30);

        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.CpuSaturation);
        await Assert.That(lowered.Limit).IsLessThan(8);

        // At lower limit, test class changes so completions dip 15% (from 4 to 3/sample),
        // yet own cores remain pinned at 3.85 (98.7% retained) and CPU is 97% busy.
        // Physics CPU-retention must ACCEPT the first lowering (leaving IsBusy == false at
        // lowered.Limit) rather than thrashing back up or leaving the trial pending!
        var firstVerdictAccepted = false;
        for (var i = 0; i < 24; i++)
        {
            var decision = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.97,
                ProcessCpuUtilization: 0.95,
                MemoryLoad: 0.40,
                QueueDelay: TimeSpan.FromMilliseconds(20),
                CompletedTests: 3,
                LimitReached: true,
                OwnCores: 3.85,
                ActiveSlots: lowered.Limit));
            await Assert.That(decision.Change).IsNotEqualTo(AdaptiveLimitChange.LowerReverted);
            await Assert.That(decision.Change).IsNotEqualTo(AdaptiveLimitChange.LowerRevertedForCpuTime);
            if (!policy.IsBusy)
            {
                firstVerdictAccepted = true;
                break;
            }
        }

        await Assert.That(firstVerdictAccepted).IsTrue();
        await Assert.That(policy.IsBusy).IsFalse();
        await Assert.That(policy.Limit).IsEqualTo(lowered.Limit);
    }

    [Test]
    public async Task Idle_Escape_Recovers_Promptly_When_Kept_Cpu_Lowering_Meets_Idle_Tests()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        // Lower for sustained CPU saturation and accept via CPU retention.
        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.96,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 4,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 3.9,
            ActiveSlots: 8), 30);

        await Assert.That(lowered.Limit).IsLessThan(8);

        // Finish settling and accept lowering down to the saturated floor while CPU stays saturated.
        for (var i = 0; i < 40; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.97,
                ProcessCpuUtilization: 0.95,
                MemoryLoad: 0.40,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 4,
                LimitReached: true,
                OwnCores: 3.85,
                ActiveSlots: policy.Limit));
        }

        var settledLimit = policy.Limit;
        await Assert.That(settledLimit).IsLessThan(8);
        await Assert.That(policy.IsBusy).IsFalse();

        // Now slow/sleeping timeout tests fill all slots: 0 completions, CPU drops to 5%, tests queued!
        // Should recover within ~1.5s (6 ticks) via IdleRecovery instead of waiting 15-30s.
        var recovered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.05,
            ProcessCpuUtilization: 0.04,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            LimitReached: true,
            OwnCores: 0.16,
            ActiveSlots: settledLimit), 8);

        await Assert.That(recovered.Change).IsEqualTo(AdaptiveLimitChange.IdleRecovery);
        await Assert.That(recovered.Limit).IsGreaterThan(settledLimit);
    }

    [Test]
    public async Task Gc_Pause_Contention_Lowers_Limit_While_Cpus_Are_Busy()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        // High GC pause ratio (24%, above 20% contention threshold) with busy CPU (86%, below 95% CPU saturation threshold).
        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.86,
            ProcessCpuUtilization: 0.82,
            MemoryLoad: 0.65,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 3,
            LimitReached: true,
            OwnCores: 3.3,
            ActiveSlots: 8,
            GcPauseRatio: 0.24), 16);

        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.GcContention);
        await Assert.That(lowered.Limit).IsLessThan(8);
    }

    [Test]
    public async Task Contention_Failure_Backs_Off_Adaptive_Limiter_And_Pins_Failure_Ceiling()
    {
        // Adaptive limiter (relievesMemoryPressure: false) starting at 6, min 2, max 12.
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(6, 2, 12),
            processorCount: 4,
            relievesMemoryPressure: false,
            startupLowerHold: TimeSpan.Zero,
            oneTestPerProcessorIsEnough: false,
            judgesLoweringByCpuTime: false);

        var backedOff = policy.OnSample(new AdaptiveSample(
            Tick,
            CpuUtilization: 0.25,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            FailedTests: 1,
            ContentionFailedTests: 1,
            ActiveSlots: 6));

        await Assert.That(backedOff.Change).IsEqualTo(AdaptiveLimitChange.ContentionFailureBackoff);
        await Assert.That(backedOff.Limit).IsLessThan(6);
        await Assert.That(backedOff.Limit).IsGreaterThanOrEqualTo(2);

        // Even with idle headroom afterwards, policy must not raise past the failure ceiling.
        var after = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 4,
            LimitReached: true,
            ActiveSlots: backedOff.Limit,
            LatencyRatio: 1.0), 40);

        await Assert.That(policy.Limit).IsLessThanOrEqualTo(backedOff.Limit);
        await Assert.That(after.Change).IsEqualTo(AdaptiveLimitChange.None);
    }

    [Test]
    public async Task Collective_Budget_Cpu_Share_Counts_As_Own_Saturation()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        // This process uses only 24% (< 50%), but 4 sibling TUnit processes collectively use 92%!
        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.24,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 4,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 0.96,
            ActiveSlots: 8,
            BudgetMembers: 4,
            CollectiveBudgetCpuShare: 0.92), 30);

        await Assert.That(policy.HeldForOutsideLoad).IsFalse();
        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.CpuSaturation);
        await Assert.That(lowered.Limit).IsLessThan(8);
    }

    [Test]
    public async Task Physics_Probe_Tolerates_Brief_Cpu_Spike_Before_Aborting()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.20,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            OwnCores: 0.6,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 10);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);

        // 2 samples (500ms) of busy CPU should NOT abort a PhysicsProbe.
        var spike = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.93,
            ProcessCpuUtilization: 0.80,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 3.2,
            ActiveSlots: 10), 2);

        await Assert.That(spike.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(10);

        // 4 consecutive busy samples (1.0s) SHOULD abort it cleanly.
        var aborted = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.93,
            ProcessCpuUtilization: 0.80,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 3.2,
            ActiveSlots: 10), 2);

        await Assert.That(aborted.Change).IsEqualTo(AdaptiveLimitChange.ProbeAborted);
        await Assert.That(aborted.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Linux_ProcessTreeReader_Parses_Reaped_Children_Cpu_Ticks()
    {
        // Fields: 1=pid 2=(comm) 3=state 4=ppid ... 14=utime 15=stime 16=cutime 17=cstime ... 22=starttime
        var stat = Encoding.ASCII.GetBytes("42 (dotnet) S 1 42 42 0 -1 4194304 0 0 0 0 120 30 450 50 20 0 4 0 98765 0\n");

        var ok = LinuxProcessTreeReader.TryParseStat(stat, out var parent, out var selfTicks, out var reapedTicks, out var startTime);

        await Assert.That(ok).IsTrue();
        await Assert.That(parent).IsEqualTo(1);
        await Assert.That(selfTicks).IsEqualTo(150);
        await Assert.That(reapedTicks).IsEqualTo(500);
        await Assert.That(startTime).IsEqualTo(98765);
    }

    [Test]
    public async Task ProcessTreeCpuSampler_Counts_Short_Lived_Reaped_Children_Without_Double_Counting()
    {
        var reader = new FakeProcessTreeReader();
        var sampler = new ProcessTreeCpuSampler(reader);
        var freq = Stopwatch.Frequency;

        // Sample 1: child 100 is live with 0.4s CPU; reaped total is 0.
        reader.Live = new Dictionary<int, ProcessCpuTime>
        {
            [100] = new(StartTime: 10, CpuTicks: TimeSpan.FromMilliseconds(400).Ticks)
        };
        reader.ReapedTicks = 0;
        reader.Now = 100;
        await Assert.That(sampler.Sample(0)).IsNull();

        // Sample 2 (+1s): child 100 ran another 0.2s and exited+reaped (total 0.6s in reaped),
        // AND short-lived child 101 started, burned 0.5s, and exited+reaped between samples!
        // Total reaped delta = 1.1s; subtracting previously-counted 0.4s of child 100 = 0.7s (0.7 cores)!
        reader.Live = new Dictionary<int, ProcessCpuTime>();
        reader.ReapedTicks = TimeSpan.FromMilliseconds(1100).Ticks;
        reader.Now = 200;

        var cores = sampler.Sample(freq);
        await Assert.That(cores).IsNotNull();
        await Assert.That(Math.Abs(cores!.Value - 0.7)).IsLessThan(0.01);
    }

    [Test]
    public async Task ProcessTreeCpuSampler_Uses_Total_Descendant_Fast_Path_When_Available()
    {
        var reader = new FakeProcessTreeReader { TotalDescendantTicks = TimeSpan.FromSeconds(1).Ticks };
        var sampler = new ProcessTreeCpuSampler(reader);
        var freq = Stopwatch.Frequency;

        await Assert.That(sampler.Sample(0)).IsNull();

        reader.TotalDescendantTicks = TimeSpan.FromSeconds(3).Ticks;
        var cores = sampler.Sample(freq);

        await Assert.That(cores).IsNotNull();
        await Assert.That(Math.Abs(cores!.Value - 2.0)).IsLessThan(0.01);
    }

    [Test]
    public async Task Telemetry_Normalizes_Per_Class_Latency_And_Detects_Hook_Wait_And_Contention_Failures()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // Establish baselines: FastClass ~10ms, SlowClass ~500ms.
        for (var i = 0; i < 4; i++)
        {
            telemetry.RecordCompletion($"fast-{i}", "FastClass", 10 * ms, 0, failed: false, isContentionFailure: false);
            telemetry.RecordCompletion($"slow-{i}", "SlowClass", 500 * ms, 0, failed: false, isContentionFailure: false);
        }

        var baselineWindow = telemetry.DrainSample();
        await Assert.That(baselineWindow.LatencyRatio).IsGreaterThan(0.85);
        await Assert.That(baselineWindow.LatencyRatio).IsLessThan(1.15);

        // Now both classes queue 2x slower, and SlowClass waits 400ms inside [Before(Test)].
        telemetry.RecordCompletion("fast-q", "FastClass", 20 * ms, 0, failed: false, isContentionFailure: false);
        telemetry.RecordCompletion("slow-q", "SlowClass", 1000 * ms, 600 * ms, failed: true, isContentionFailure: true);

        var queuedWindow = telemetry.DrainSample();
        await Assert.That(queuedWindow.LatencyRatio).IsGreaterThan(1.7);
        await Assert.That(queuedWindow.HookWaitShare).IsGreaterThan(0.5);
        await Assert.That(queuedWindow.ContentionFailures).IsEqualTo(1);

        var hookSummary = telemetry.GetHookWaitSummary();
        await Assert.That(hookSummary.TopHookClass).IsEqualTo("SlowClass");

        await Assert.That(TestExecutionTelemetry.IsContentionException(new TimeoutException("timed out"))).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(new SocketException())).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(new InvalidOperationException("assertion failed"))).IsFalse();
    }

    [Test]
    public async Task SharedParallelBudget_WaterFilling_Gives_Idle_Slots_To_Demanding_Siblings()
    {
        // Budget 8 shared by Suite A (blocked on ParallelLimiter(2), demand=2) and Suite B (demand=50).
        // Equal split gave 4/4; water-filling gives Suite A = 2 and Suite B = 6!
        int[] demands = [2, 50];
        var partA = SharedParallelBudget.ComputeDemandWeightedPart(8, demands, ownIndex: 0);
        var partB = SharedParallelBudget.ComputeDemandWeightedPart(8, demands, ownIndex: 1);

        await Assert.That(partA).IsEqualTo(2);
        await Assert.That(partB).IsEqualTo(6);

        // Four processes: one in [NotInParallel] (demand 1), one behind limiter (demand 2), two active (demand 20 each).
        int[] fourDemands = [1, 2, 20, 20];
        var p0 = SharedParallelBudget.ComputeDemandWeightedPart(12, fourDemands, 0);
        var p1 = SharedParallelBudget.ComputeDemandWeightedPart(12, fourDemands, 1);
        var p2 = SharedParallelBudget.ComputeDemandWeightedPart(12, fourDemands, 2);
        var p3 = SharedParallelBudget.ComputeDemandWeightedPart(12, fourDemands, 3);

        await Assert.That(p0).IsEqualTo(1);
        await Assert.That(p1).IsEqualTo(2);
        await Assert.That(p2).IsEqualTo(5);
        await Assert.That(p3).IsEqualTo(4);
        await Assert.That(p0 + p1 + p2 + p3).IsEqualTo(12);
    }

    [Test]
    public async Task SharedParallelBudget_DynamicBudget_Expands_For_Io_And_Contracts_For_Cpu()
    {
        // 4 cores, fixed budget 8, max 32, 2 members.
        var ioBudget = SharedParallelBudget.ComputeDynamicBudget(8, 32, processorCount: 4, collectiveOwnCores: 1.0, members: 2, isAdaptive: true);
        var cpuBudget = SharedParallelBudget.ComputeDynamicBudget(8, 32, processorCount: 4, collectiveOwnCores: 3.8, members: 2, isAdaptive: true);
        var fixedBudget = SharedParallelBudget.ComputeDynamicBudget(8, 32, processorCount: 4, collectiveOwnCores: 1.0, members: 2, isAdaptive: false);
        var soloCpuBudget = SharedParallelBudget.ComputeDynamicBudget(8, 32, processorCount: 4, collectiveOwnCores: 3.9, members: 1, isAdaptive: true);
        var soloIoBudget = SharedParallelBudget.ComputeDynamicBudget(8, 32, processorCount: 4, collectiveOwnCores: 0.2, members: 1, isAdaptive: true);

        await Assert.That(ioBudget).IsEqualTo(16);
        await Assert.That(cpuBudget).IsEqualTo(6);
        await Assert.That(fixedBudget).IsEqualTo(8);
        await Assert.That(soloCpuBudget).IsEqualTo(8);
        await Assert.That(soloIoBudget).IsEqualTo(8);
    }

    [Test]
    public async Task SharedParallelBudgetMembership_Publishes_And_Aggregates_Demand_And_Collective_Cpu()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tunit-v2-budget-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var memberA = SharedParallelBudgetMembership.Join(directory);
            using var memberB = SharedParallelBudgetMembership.Join(directory);

            memberA.PublishDemand(demandedSlots: 2, ownCores: 0.4);
            memberB.PublishDemand(demandedSlots: 20, ownCores: 1.6);

            var snapA = memberA.ReadMembersWithDemand(defaultDemand: 8, ownDemand: 2, ownCores: 0.4);
            await Assert.That(snapA.Members).IsEqualTo(2);
            await Assert.That(Math.Abs(snapA.CollectiveOwnCores - 2.0)).IsLessThan(0.02);
            await Assert.That(snapA.Demands.Sum()).IsEqualTo(22);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Test]
    public async Task AdaptiveExecutionProfile_RoundTrips_Ewma_And_Orders_Longest_First_Within_Priority()
    {
        var path = Path.Combine(Path.GetTempPath(), "tunit-profile-test-" + Guid.NewGuid().ToString("N"), "suite.profile");
        try
        {
            var profile = AdaptiveExecutionProfile.Load(path, currentProcessorCount: 4);
            var ms = Stopwatch.Frequency / 1000;
            profile.UpdateAndSave(convergedLimit: 18, new Dictionary<string, long>
            {
                ["fast-test"] = 5 * ms,       // < 50ms: omitted
                ["medium-test"] = 300 * ms,
                ["slow-test"] = 5000 * ms,
            });

            // Reload on same core count -> warm-start limit is preserved.
            var reloaded = AdaptiveExecutionProfile.Load(path, currentProcessorCount: 4);
            await Assert.That(reloaded.OptimalLimit).IsEqualTo(18);
            await Assert.That(reloaded.Runs).IsEqualTo(1);
            await Assert.That(reloaded.TestDurationsMs.ContainsKey("fast-test")).IsFalse();
            await Assert.That(reloaded.GetEstimatedDurationMs("slow-test")).IsEqualTo(5000);

            // Reload on different core count -> optimal limit resets to 0, durations remain usable for LPT!
            var otherCores = AdaptiveExecutionProfile.Load(path, currentProcessorCount: 16);
            await Assert.That(otherCores.OptimalLimit).IsEqualTo(0);
            await Assert.That(otherCores.GetEstimatedDurationMs("slow-test")).IsEqualTo(5000);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Test]
    public async Task Summary_Reports_BeforeTest_Hook_Wait_And_Gc_Contention_Clearly()
    {
        var stats = new AdaptiveRunStatistics(
            MachineCpuUtilization: 0.12,
            ProcessCpuUtilization: 0.08,
            HeldForOutsideLoad: TimeSpan.Zero,
            MostCommonRaiseBlocker: AdaptiveRaiseBlocker.HookWait)
        {
            Sampled = TimeSpan.FromSeconds(120),
            RunTime = TimeSpan.FromSeconds(122),
            WaitedForLimit = TimeSpan.FromSeconds(110),
            CpuUtilizationWhileWaiting = 0.12,
            HookWaitShare = 0.72,
            HookWaitTime = TimeSpan.FromSeconds(85),
            TopHookClass = "ConsumerGroupIntegrationTests",
        };

        var line = AdaptiveParallelismSummary.Format(8, 8, 8, 8, 0, 0, stats, "Dekaf.Tests");
        await Assert.That(line).Contains("ConsumerGroupIntegrationTests");
        await Assert.That(line).Contains("[ParallelLimiter<T>]");

        var gcLine = AdaptiveParallelismSummary.Format(8, 4, 4, 8, 1, 0, stats, "Analyzer.Tests", AdaptiveLimitChange.GcContention);
        await Assert.That(gcLine).Contains("GC pause overhead lowered the limit below its start.");
    }

    [Test]
    public async Task AdaptiveExecutionProfile_OrderLongestFirst_Sorts_Slow_Tests_First_Within_Priority()
    {
        var profile = new AdaptiveExecutionProfile(
            "unused",
            optimalLimit: 8,
            processorCount: 4,
            runs: 1,
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["normal-slow"] = 4000,
                ["normal-med"] = 500,
                ["high-short"] = 100,
                ["high-long"] = 2000,
            });

        var normalFast = SchedulingTestSupport.CreateTest("normal-fast");
        var normalMed = SchedulingTestSupport.CreateTest("normal-med");
        var normalSlow = SchedulingTestSupport.CreateTest("normal-slow");
        var highShort = SchedulingTestSupport.CreateTest("high-short");
        highShort.Context.ExecutionPriority = Priority.High;
        var highLong = SchedulingTestSupport.CreateTest("high-long");
        highLong.Context.ExecutionPriority = Priority.High;

        AbstractExecutableTest[] tests = [highShort, highLong, normalFast, normalMed, normalSlow];
        profile.OrderLongestFirst(tests);

        await Assert.That(tests.Select(t => t.TestId).ToArray()).IsEquivalentTo(
            ["high-long", "high-short", "normal-slow", "normal-med", "normal-fast"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task ConstraintAuditTracker_Strips_Constraints_And_Separates_Keep_From_Candidate()
    {
        var failingKeyTest = SchedulingTestSupport.CreateTest("key-fail");
        ((ITestParallelization) failingKeyTest.Context).AddConstraint(new NotInParallelConstraint(["SharedState"]));
        failingKeyTest.SetResult(TestState.Failed, new InvalidOperationException("race"));

        var passingKeyTest = SchedulingTestSupport.CreateTest("key-pass");
        ((ITestParallelization) passingKeyTest.Context).AddConstraint(new NotInParallelConstraint(["LoadThrottle"]));
        passingKeyTest.SetResult(TestState.Passed);

        var passingLimiterTest = SchedulingTestSupport.CreateTest("limiter-pass");
        passingLimiterTest.Context.ParallelLimiter = new DummyLimit();
        passingLimiterTest.SetResult(TestState.Passed);

        var tracker = new ConstraintAuditTracker();
        tracker.StripConstraints([failingKeyTest, passingKeyTest, passingLimiterTest]);

        await Assert.That(failingKeyTest.Context.ParallelConstraints.Count).IsEqualTo(0);
        await Assert.That(passingKeyTest.Context.ParallelConstraints.Count).IsEqualTo(0);
        await Assert.That(passingLimiterTest.Context.ParallelLimiter).IsNull();

        var report = string.Join("\n", tracker.FormatReport("AuditTests"));
        await Assert.That(report).Contains("KEEP [NotInParallel(\"SharedState\")]: 1 of 1 test(s) failed");
        await Assert.That(report).Contains("CANDIDATE [NotInParallel(\"LoadThrottle\")]: all 1 test(s) passed");
        await Assert.That(report).Contains($"CANDIDATE [ParallelLimiter] {typeof(DummyLimit).FullName}: all 1 test(s) passed");
    }

    private sealed class DummyLimit : IParallelLimit
    {
        public int Limit => 2;
    }

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
    private sealed class LimiterA : IAdaptiveParallelLimit
    {
        public int Limit => 6;
        public int MinimumLimit => 2;
        public int MaximumLimit => 12;
    }

    private sealed class LimiterB : IAdaptiveParallelLimit
    {
        public int Limit => 6;
        public int MinimumLimit => 2;
        public int MaximumLimit => 12;
    }
#pragma warning restore TUNITEXP001

    [Test]
    public async Task Contention_Failure_In_One_Limiter_Does_Not_Back_Off_Unrelated_Limiter()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var lockA = provider.GetLock(new LimiterA());
        var lockB = provider.GetLock(new LimiterB());
        var trials = new AdaptiveLimiterTrials(provider, new TUnit.Core.Logging.NullLogger(), processorCount: 4);

        // Simulate a test entering and timing out inside LimiterA only.
        await lockA.EnterAsync(CancellationToken.None);
        lockA.Exit(testFailed: true, isContentionFailure: true);

        // Pass a machine sample with ContentionFailedTests: 0 (as AdaptiveParallelismController does).
        var machine = new AdaptiveSample(
            Tick,
            CpuUtilization: 0.25,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            LimitReached: false,
            ContentionFailedTests: 0);

        trials.Update(machine, sessionLimitBusy: false, sessionLimitChanged: false);

        // LimiterA backed off from 6, while unrelated LimiterB stayed untouched at 6.
        await Assert.That(lockA.CurrentLimit).IsLessThan(6);
        await Assert.That(lockB.CurrentLimit).IsEqualTo(6);
    }

    [Test]
    public async Task ProcessTreeCpuSampler_Retains_Exited_And_Grandchild_Cpu_Across_Delayed_Reaping()
    {
        var reader = new FakeProcessTreeReader();
        var sampler = new ProcessTreeCpuSampler(reader);
        var freq = Stopwatch.Frequency;

        // Sample 1 (t=0): parent (100, root=100, 300ms) and grandchild (101, root=100, 500ms) are both live.
        reader.Live = new Dictionary<int, ProcessCpuTime>
        {
            [100] = new(StartTime: 10, CpuTicks: TimeSpan.FromMilliseconds(300).Ticks, RootChildPid: 100),
            [101] = new(StartTime: 20, CpuTicks: TimeSpan.FromMilliseconds(500).Ticks, RootChildPid: 100),
        };
        reader.ReapedTicks = 0;
        reader.Now = 100;
        await Assert.That(sampler.Sample(0)).IsNull();

        // Sample 2 (t=1s): grandchild exited and was reaped by parent (not our process yet),
        // while parent stays alive at 300ms. Simultaneously, an unrelated short-lived direct child
        // burned 400ms and was reaped by our process. Because grandchild's 500ms credit is held on
        // still-live root child 100, the unrelated child's 400ms MUST be counted (0.4 cores), not swallowed.
        reader.Live = new Dictionary<int, ProcessCpuTime>
        {
            [100] = new(StartTime: 10, CpuTicks: TimeSpan.FromMilliseconds(300).Ticks, RootChildPid: 100),
        };
        reader.ReapedTicks = TimeSpan.FromMilliseconds(400).Ticks;
        reader.Now = 200;
        var sample2 = sampler.Sample(freq);
        await Assert.That(sample2).IsNotNull();
        await Assert.That(sample2!.Value).IsEqualTo(0.4).Within(0.01);

        // Sample 3 (t=2s): parent exits and is reaped by us; our reaped total jumps by 800ms
        // (300ms parent + 500ms grandchild), all of which was ALREADY counted in Sample 1!
        reader.Live = new Dictionary<int, ProcessCpuTime>();
        reader.ReapedTicks = TimeSpan.FromMilliseconds(1200).Ticks;
        reader.Now = 300;
        var sample3 = sampler.Sample(2 * freq);
        await Assert.That(sample3).IsNotNull();
        await Assert.That(sample3!.Value).IsEqualTo(0);
    }

    [Test]
    public async Task SharedParallelBudget_Does_Not_Double_Count_Limiter_Held_Tests()
    {
        var session = new MaxParallelismLimiter(() => new ParallelismLimits(8, 2, 32, SharedBudget: 8));
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var limiter = provider.GetLock(new DummyLimit()); // Limit = 2

        // 2 tests running inside the limiter also hold 2 session slots; 50 more wait in limiter backlog.
        await Assert.That(session.TryTake()).IsTrue();
        await Assert.That(session.TryTake()).IsTrue();
        await limiter.EnterAsync(CancellationToken.None);
        await limiter.EnterAsync(CancellationToken.None);
        limiter.AddBacklog(50);

        // Full limiter of 2 has 0 free places -> additional limiter demand is 0 -> total demand is 2 (not 4!).
        var freePlaces = Math.Max(0, limiter.CurrentLimit - limiter.HeldPlaces);
        var additional = Math.Min(freePlaces, limiter.Backlog + limiter.Waiting);
        await Assert.That(additional).IsEqualTo(0);
        await Assert.That(session.EstimateDemandedSlots(additional)).IsEqualTo(2);

        limiter.Exit(false);
        limiter.Exit(false);
        session.Release();
        session.Release();
    }

    [Test]
    public async Task ConstraintAuditTracker_Marks_Skipped_Unrun_And_Cancelled_Groups_Incomplete_And_Handles_Dynamic_Batches()
    {
        var skippedTest = SchedulingTestSupport.CreateTest("skipped-1");
        ((ITestParallelization) skippedTest.Context).AddConstraint(new NotInParallelConstraint(["SkippedKey"]));
        skippedTest.SetResult(TestState.Skipped);

        var unstartedTest = SchedulingTestSupport.CreateTest("unstarted-1");
        ((ITestParallelization) unstartedTest.Context).AddConstraint(new NotInParallelConstraint(["UnstartedKey"]));

        var dynamicPassing = SchedulingTestSupport.CreateTest("dynamic-pass");
        ((ITestParallelization) dynamicPassing.Context).AddConstraint(new NotInParallelConstraint(["DynamicKey"]));
        dynamicPassing.SetResult(TestState.Passed);

        var tracker = new ConstraintAuditTracker();
        tracker.StripConstraints([skippedTest, unstartedTest]);
        // Simulate dynamic batch added mid-run.
        tracker.StripConstraints([dynamicPassing]);

        await Assert.That(dynamicPassing.Context.ParallelConstraints.Count).IsEqualTo(0);

        var report = string.Join("\n", tracker.FormatReport("AuditTests", runCancelled: false));
        await Assert.That(report).Contains("INCOMPLETE [NotInParallel(\"SkippedKey\")]");
        await Assert.That(report).Contains("INCOMPLETE [NotInParallel(\"UnstartedKey\")]");
        await Assert.That(report).Contains("CANDIDATE [NotInParallel(\"DynamicKey\")]: all 1 test(s) passed");

        var cancelledReport = string.Join("\n", tracker.FormatReport("AuditTests", runCancelled: true));
        await Assert.That(cancelledReport).Contains("INCOMPLETE [NotInParallel(\"DynamicKey\")]");
        await Assert.That(cancelledReport).DoesNotContain("CANDIDATE");
    }

    [Test]
    public async Task Limiter_Policy_Does_Not_Accept_Lowering_Via_Process_Cpu_Retention()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero,
            judgesLoweringByCpuTime: false);

        // Saturate CPU and trigger lowering (8 -> 6).
        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.96,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 4,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 3.9,
            ActiveSlots: 8), 30);

        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.CpuSaturation);
        await Assert.That(lowered.Limit).IsLessThan(8);

        // Unrelated tests keep process CPU at 97% (3.85 cores), while this limiter's throughput
        // drops 25% (4 -> 3). Because judgesLoweringByCpuTime is false, CPU retention MUST NOT
        // override the throughput drop — lowering must be rejected back to 8.
        var rejected = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.97,
            ProcessCpuUtilization: 0.95,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 3,
            LimitReached: true,
            OwnCores: 3.85,
            ActiveSlots: lowered.Limit), 40);

        await Assert.That(rejected.Change).IsEqualTo(AdaptiveLimitChange.LowerReverted);
        await Assert.That(rejected.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Cpu_Retention_Still_Rejects_Severe_Throughput_Collapse_On_First_Measurable_Trial()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.96,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 10,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 3.9,
            ActiveSlots: 8), 30);

        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.CpuSaturation);

        // Severe throughput collapse (10 -> 4, i.e., 40% < 70% guard) even though CPU stays 97%:
        // must NOT accept on the first window and must reject once pooled.
        var rejected = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.97,
            ProcessCpuUtilization: 0.95,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 4,
            LimitReached: true,
            OwnCores: 3.85,
            ActiveSlots: lowered.Limit), 40);

        await Assert.That(rejected.Change).IsEqualTo(AdaptiveLimitChange.LowerReverted);
        await Assert.That(rejected.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task ProcessTreeCpuSampler_Rebaselines_When_Switching_Between_Aggregate_And_TreeWalk()
    {
        var reader = new FakeProcessTreeReader();
        var sampler = new ProcessTreeCpuSampler(reader);
        var freq = Stopwatch.Frequency;

        // Sample 1 (t=0): aggregate returns 1s CPU -> establishes aggregate baseline.
        reader.TotalDescendantTicks = TimeSpan.FromSeconds(1).Ticks;
        await Assert.That(sampler.Sample(0)).IsNull();

        // Sample 2 (t=1s): aggregate temporarily returns null -> falls back to tree walk with a
        // long-lived child that already accumulated 10s of CPU. Switching sources must re-baseline
        // (return null) instead of charging 10s lifetime CPU or polluting aggregate timestamps.
        reader.TotalDescendantTicks = null;
        reader.Live = new Dictionary<int, ProcessCpuTime>
        {
            [200] = new(StartTime: 5, CpuTicks: TimeSpan.FromSeconds(10).Ticks),
        };
        reader.Now = 100;
        await Assert.That(sampler.Sample(freq)).IsNull();

        // Sample 3 (t=2s): aggregate returns 3s CPU -> switched back to aggregate, so it must
        // establish a fresh aggregate baseline (null) rather than computing (3s-1s)/1s = 2 cores!
        reader.TotalDescendantTicks = TimeSpan.FromSeconds(3).Ticks;
        await Assert.That(sampler.Sample(2 * freq)).IsNull();

        // Sample 4 (t=3s): aggregate returns 4s CPU -> now cleanly measures (4s-3s)/1s = 1.0 core.
        reader.TotalDescendantTicks = TimeSpan.FromSeconds(4).Ticks;
        var sample4 = sampler.Sample(3 * freq);
        await Assert.That(sample4).IsNotNull();
        await Assert.That(sample4!.Value).IsEqualTo(1.0).Within(0.01);
    }

    [Test]
    public async Task ConstraintAuditTracker_Deduplicates_Repeated_Keys_And_Separates_Distinct_Limiter_Types()
    {
        var test1 = SchedulingTestSupport.CreateTest("dup-key");
        ((ITestParallelization) test1.Context).AddConstraint(new NotInParallelConstraint(["Shared"]));
        ((ITestParallelization) test1.Context).AddConstraint(new NotInParallelConstraint(["Shared"]));
        test1.Context.ParallelLimiter = new DummyLimit();
        test1.SetResult(TestState.Passed);

        var test2 = SchedulingTestSupport.CreateTest("other-limiter");
        test2.Context.ParallelLimiter = new OtherNamespaceLimitWrapper.DummyLimit();
        test2.SetResult(TestState.Failed);

        var tracker = new ConstraintAuditTracker();
        tracker.StripConstraints([test1, test2]);

        var report = string.Join("\n", tracker.FormatReport("AuditTests"));
        // Duplicate NotInParallel key on test1 counted once (1 test, not 2).
        await Assert.That(report).Contains("CANDIDATE [NotInParallel(\"Shared\")]: all 1 test(s) passed");
        // Distinct DummyLimit types remain separate rows (one CANDIDATE, one KEEP).
        await Assert.That(report).Contains("CANDIDATE [ParallelLimiter]");
        await Assert.That(report).Contains("KEEP [ParallelLimiter]");
    }

    [Test]
    public async Task AdaptiveExecutionProfile_ResolvePath_Normalizes_Relative_Paths()
    {
        var resolved = AdaptiveExecutionProfile.ResolvePath(Path.Combine("cache", "run.profile"), processorCount: 4);
        await Assert.That(Path.IsPathRooted(resolved)).IsTrue();
        await Assert.That(resolved).EndsWith(Path.Combine("cache", "run.profile"));
    }

    [Test]
    public async Task ParallelLimitLockProvider_Exposes_Fixed_Locks_In_AllLocks_For_Shared_Budget_Demand()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = false };
        var fixedLock = provider.GetLock(new DummyLimit());
        await Assert.That(provider.AdaptiveLocks.Length).IsEqualTo(0);
        await Assert.That(provider.AllLocks.Length).IsEqualTo(1);
        await Assert.That(provider.AllLocks[0]).IsSameReferenceAs(fixedLock);
    }

    [Test]
    public async Task Hook_Wait_And_Latency_Inflation_Are_Scoped_Per_Limiter()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var healthyLock = provider.GetLock(new HealthyAdaptiveLimit());
        var trials = new AdaptiveLimiterTrials(provider, new TUnit.Core.Logging.NullLogger(), processorCount: 4, telemetry: telemetry);

        // Hold all places in healthyLock with queued demand so it wants to grow.
        for (var i = 0; i < healthyLock.Initial; i++)
        {
            await healthyLock.EnterAsync(CancellationToken.None);
        }

        healthyLock.AddBacklog(20);

        var slot10ms = Stopwatch.Frequency / 100;
        var slot50ms = Stopwatch.Frequency / 20;

        // Establish class baseline for unrelated tests, then pump heavy hook wait (90%) and 3x latency inflation
        // from unrelated (non-limiter) tests while healthyLock's own tests have 0% hook wait and steady latency.
        telemetry.RecordCompletion("u1", "UnrelatedClass", slot10ms, 0, false, false, limiterType: null);
        telemetry.RecordCompletion("u2", "UnrelatedClass", slot10ms, 0, false, false, limiterType: null);
        telemetry.RecordCompletion("h1", "HealthyClass", slot10ms, 0, false, false, limiterType: typeof(HealthyAdaptiveLimit));
        telemetry.RecordCompletion("h2", "HealthyClass", slot10ms, 0, false, false, limiterType: typeof(HealthyAdaptiveLimit));
        telemetry.DrainSample();
        telemetry.DrainLimiterSample(typeof(HealthyAdaptiveLimit));

        for (var tick = 0; tick < 12; tick++)
        {
            // Unrelated tests spend 90% in before-hooks and 5x baseline latency.
            telemetry.RecordCompletion($"u-bad-{tick}", "UnrelatedClass", slot50ms, slot50ms * 9 / 10, false, false, limiterType: null);
            // Healthy limiter's own tests have 0 hook wait and steady 1.0x latency.
            telemetry.RecordCompletion($"h-ok-{tick}", "HealthyClass", slot10ms, 0, false, false, limiterType: typeof(HealthyAdaptiveLimit));

            // Session-wide drain reflects unrelated hook wait, but shared machine reading passes 0,0
            // and AdaptiveLimiterTrials drains HealthyAdaptiveLimit's own clean telemetry.
            var sessionWindow = telemetry.DrainSample();
            await Assert.That(sessionWindow.HookWaitShare).IsGreaterThan(0.70);

            var machine = new AdaptiveSample(
                Tick,
                CpuUtilization: 0.15,
                ProcessCpuUtilization: 0.10,
                MemoryLoad: 0.25,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 0,
                LimitReached: false,
                OwnCores: 0.4,
                LatencyRatio: 0,
                HookWaitShare: 0);

            trials.Update(machine, sessionLimitBusy: false, sessionLimitChanged: false);
            if (healthyLock.CurrentLimit > healthyLock.Initial)
            {
                break;
            }
        }

        // Healthy limiter MUST still grow despite unrelated tests' 90% hook wait and latency inflation!
        await Assert.That(healthyLock.CurrentLimit).IsGreaterThan(healthyLock.Initial);

        for (var i = 0; i < healthyLock.Initial; i++)
        {
            healthyLock.Exit(false);
        }
    }

    [Test]
    public async Task LinuxProcessTreeReader_Reads_Self_Reaped_Counter_Before_Descendant_Stats()
    {
        var readOrder = new List<string>();
        const int selfPid = 1000;
        var files = new Dictionary<string, string>
        {
            ["/proc/uptime"] = "12.34 0.00\n",
            ["/proc/1000/stat"] = "1000 (dotnet) S 1 1 1 0 -1 0 0 0 0 0 10 5 40 10 20 0 1 0 100 0 0\n",
            ["/proc/2000/stat"] = "2000 (child) S 1000 1 1 0 -1 0 0 0 0 0 20 5 0 0 20 0 1 0 150 0 0\n",
        };

        var reader = new LinuxProcessTreeReader(
            () => [2000, 1000],
            (path, buffer) =>
            {
                readOrder.Add(path);
                return files.TryGetValue(path, out var text) ? Encoding.ASCII.GetBytes(text, buffer) : -1;
            },
            selfPid,
            clockTicksPerSecond: 100);

        var processes = new Dictionary<int, ProcessCpuTime>();
        await Assert.That(reader.TryRead(processes, out _)).IsTrue();
        await Assert.That(readOrder[0]).IsEqualTo("/proc/1000/stat");
        await Assert.That(reader.TryReadReapedChildrenCpuTicks()).IsEqualTo(TimeSpan.FromMilliseconds(500).Ticks);
    }

    [Test]
    public async Task Abandoned_Session_Resize_Preserves_Limiter_Contention_Evidence()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var limiter = provider.GetLock(new HealthyAdaptiveLimit()); // Initial = 4, Min = 1
        var trials = new AdaptiveLimiterTrials(provider, new TUnit.Core.Logging.NullLogger(), processorCount: 4);

        var machine = new AdaptiveSample(
            Tick,
            CpuUtilization: 0.30,
            ProcessCpuUtilization: 0.25,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            LimitReached: false,
            OwnCores: 1.0);

        // Baseline tick so the limiter is registered with trials.
        trials.Update(machine, sessionLimitBusy: false, sessionLimitChanged: false);

        // Limiter suffers a timeout failure in the same tick that the shared budget resizes.
        await limiter.EnterAsync(CancellationToken.None);
        limiter.Exit(testFailed: true, isContentionFailure: true);

        trials.Update(machine, sessionLimitBusy: false, sessionLimitChanged: true);
        // Next normal sample must still observe the preserved contention delta and back off.
        trials.Update(machine, sessionLimitBusy: false, sessionLimitChanged: false);

        await Assert.That(limiter.CurrentLimit).IsLessThan(limiter.Initial);
    }

    [Test]
    public async Task IsContentionException_Tolerates_Throwing_Message_Getter()
    {
        var ex = new ThrowingMessageException();
        await Assert.That(TestExecutionTelemetry.IsContentionException(ex)).IsFalse();
    }

    [Test]
    public async Task StableMeasuredLimit_Survives_Later_Shared_Budget_Share_Reduction()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(8, 2, 32, SharedBudget: 16));
        await Assert.That(limiter.StableMeasuredLimit).IsNull();

        limiter.RecordStableMeasuredLimit(16);
        // Simulate a late [NotInParallel] phase dropping shared-budget share to 2.
        limiter.SetShare(2, members: 2);

        await Assert.That(limiter.CurrentLimit).IsEqualTo(2);
        await Assert.That(limiter.StableMeasuredLimit).IsEqualTo(16);

        // ReadSlotState exposes changes, slots, and share members from one coherent snapshot.
        var (_, slots, members) = limiter.ReadSlotState();
        await Assert.That(slots).IsEqualTo(2);
        await Assert.That(members).IsEqualTo(2);

        // Memory/pressure lowering caps StableMeasuredLimit even if the run ends while settling.
        limiter.CapStableMeasuredLimit(8);
        await Assert.That(limiter.StableMeasuredLimit).IsEqualTo(8);
    }

    [Test]
    public async Task Rebase_During_Failing_Probe_Reverts_And_Pins_Failure_Ceiling()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Trigger PhysicsProbe 8 -> 10.
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 10);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Shared-budget resize drops limit to 9 in the same sample that timeouts occur during the probe.
        // Rebase must revert to the pre-probe ceiling (8) and pin _failureCeiling so future headroom
        // cannot probe back above 8.
        var rebased = policy.Rebase(Tick, limit: 9, failedTests: 1, contentionFailedTests: 1);
        await Assert.That(rebased.Change).IsEqualTo(AdaptiveLimitChange.ProbeRevertedForFailures);
        await Assert.That(rebased.Limit).IsEqualTo(8);

        // Even with sustained idle headroom afterwards, policy must stay capped at 8.
        var after = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.10,
            ProcessCpuUtilization: 0.08,
            MemoryLoad: 0.20,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 4,
            LimitReached: true,
            OwnCores: 0.3,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 120);

        await Assert.That(policy.Limit).IsLessThanOrEqualTo(8);
        await Assert.That(after.Change).IsEqualTo(AdaptiveLimitChange.None);
    }

    [Test]
    public async Task Completed_Zero_Hook_Samples_Are_Included_In_Window_Hook_Wait_Average()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Trigger PhysicsProbe 8 -> 10.
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 10);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Settle at 10 (1s = 4 ticks), then feed 1 sample with HookWaitShare = 0.8 followed by
        // 11 samples of completed hook-free tests (HookWaitShare = 0.0). The weighted window
        // average is ~0.067 (< 0.45), so the probe MUST NOT revert for HookWait.
        for (var i = 0; i < 4; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.20,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.25,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 10,
                LatencyRatio: 1.0));
        }

        AdaptiveDecision verdict = default;
        for (var i = 0; i < 12; i++)
        {
            verdict = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.20,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.25,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 10,
                LatencyRatio: 1.0,
                HookWaitShare: i == 0 ? 0.8 : 0.0));
            if (verdict.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(verdict.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(policy.Limit).IsGreaterThanOrEqualTo(10);
        await Assert.That(policy.RaiseBlocker).IsNotEqualTo(AdaptiveRaiseBlocker.HookWait);
    }

    [Test]
    public async Task Long_Hook_Wait_Is_Weighted_By_Slot_Ticks_Not_Completion_Count()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // One 10s test with 8s in hooks followed by 100 hook-free 1ms tests = 8000ms / 10100ms = 79.2% hook wait.
        // Weighting by SlotTicks/HookTicks MUST still detect HookWait dominance and block raises.
        var slot10s = TimeSpan.FromSeconds(10).Ticks;
        var hook8s = TimeSpan.FromSeconds(8).Ticks;
        var slot100x1ms = TimeSpan.FromMilliseconds(100).Ticks;

        AdaptiveDecision last = default;
        for (var i = 0; i < 40; i++)
        {
            var isLongHookTick = i % 12 == 0;
            last = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.10,
                ProcessCpuUtilization: 0.08,
                MemoryLoad: 0.20,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: isLongHookTick ? 1 : 100,
                LimitReached: true,
                OwnCores: 0.2,
                ActiveSlots: 8,
                HookWaitShare: isLongHookTick ? 0.8 : 0.0,
                SlotTicks: isLongHookTick ? slot10s : slot100x1ms,
                HookTicks: isLongHookTick ? hook8s : 0));
        }

        await Assert.That(last.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(8);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.HookWait);
    }

    [Test]
    public async Task Slow_E2e_Suite_Never_Probes_During_Startup_And_Never_Accepts_Without_Epoch_Completions()
    {
        // Reproduces #7915 private ASP.NET/Aspire/Postgres/Playwright E2E regression:
        // 8 vCPU runner starting at 16, max 64, where tests take 10-60s.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(16, 4, 64), processorCount: 8);

        // 30s of browser/app startup with idle CPU and 0 completions: MUST NOT probe!
        var duringStartup = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.25,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            LimitReached: true,
            OwnCores: 0.8,
            ActiveSlots: 16), 120);

        await Assert.That(duringStartup.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(16);

        // Once 4 baseline tests finish cleanly at 16, probe steps gently 16 -> 20 (NOT 24 -> 36 -> 54 -> 64).
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.30,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 1.2,
            ActiveSlots: 16,
            LatencyRatio: 1.0), 12);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(20);

        // For 20s only pre-probe tests complete (CurrentEpochCompletions = 0): MUST NOT accept or climb past 20!
        var whileWaiting = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.30,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            CurrentEpochCompletions: 0,
            LimitReached: true,
            OwnCores: 1.2,
            ActiveSlots: 20,
            LatencyRatio: 0), 80);

        await Assert.That(whileWaiting.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(20);

        // If the probe times out without enough epoch-matched completions, it MUST revert to 16 (fail safe).
        var timedOut = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.30,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            CurrentEpochCompletions: 0,
            LimitReached: true,
            OwnCores: 1.2,
            ActiveSlots: 20,
            LatencyRatio: 0), 200);

        await Assert.That(timedOut.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(timedOut.Limit).IsEqualTo(16);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.TooFewTests);
    }

    [Test]
    public async Task Postgres_53300_And_DbException_SqlState_Are_Detected_As_Contention_And_Ignore_Assertions()
    {
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new InvalidOperationException("53300: sorry, too many clients already"))).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new FakeDbException("53300", "FATAL: sorry, too many clients already"))).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new FakeDbException("53200", "out of memory"))).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new FakeDbException("HYT00", "query canceled"))).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new InvalidOperationException("remaining connection slots are reserved for non-replication superuser connections"))).IsTrue();
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new InvalidOperationException("SQLITE_BUSY: database is locked"))).IsTrue();

        // Normal assertion failure whose text mentions "timeout" must NOT be classified as resource contention.
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new FakeAssertionException("Expected status to be 'ok' but found 'timeout'"))).IsFalse();

        // Grouped assertions wrapped in AggregateException (e.g. AssertionScope) must inspect children
        // rather than matching AggregateException.Message.
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new AggregateException(
                new FakeAssertionException("Expected status to be 'ok' but found 'timeout'"),
                new FakeAssertionException("Expected latency < 100ms")))).IsFalse();
        await Assert.That(TestExecutionTelemetry.IsContentionException(
            new AggregateException(
                new FakeAssertionException("other assertion"),
                new FakeDbException("53300", "sorry, too many clients already")))).IsTrue();

        // End-to-end: hitting Postgres 53300 during an E2E probe reverts immediately and pins failure ceiling.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(16, 4, 64), processorCount: 8);
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.25,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.35,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 1.2,
            ActiveSlots: 16,
            LatencyRatio: 1.0), 12);
        await Assert.That(raised.Limit).IsEqualTo(20);

        var reverted = policy.OnSample(new AdaptiveSample(
            Tick,
            CpuUtilization: 0.25,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.35,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            FailedTests: 1,
            ContentionFailedTests: 1,
            LimitReached: true,
            OwnCores: 1.2,
            ActiveSlots: 20));

        await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeRevertedForFailures);
        await Assert.That(reverted.Limit).IsEqualTo(16);

        var later = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.20,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            OwnCores: 0.8,
            ActiveSlots: 16,
            LatencyRatio: 1.0), 200);
        await Assert.That(policy.Limit).IsEqualTo(16);
        await Assert.That(later.Change).IsEqualTo(AdaptiveLimitChange.None);
    }

    [Test]
    public async Task GcPauseWindow_Prevents_Single_Gen2_Pause_Aliasing_And_Detects_Sustained_Storms()
    {
        var window = new GcPauseWindow(TimeSpan.Zero);
        var totalPause = TimeSpan.Zero;

        // First 4 seconds: below MinimumWindow (5s), even a 250ms startup GC reports 0% instead of 100%.
        totalPause += TimeSpan.FromMilliseconds(250);
        for (var i = 0; i < 16; i++)
        {
            var ratio = window.Record(Tick, totalPause);
            await Assert.That(ratio).IsEqualTo(0);
        }

        // Advance to 10s with no further pauses: rolling ratio is 250ms / 10s = 2.5% (well below 8% headroom threshold).
        var steadyRatio = 0d;
        for (var i = 0; i < 24; i++)
        {
            steadyRatio = window.Record(Tick, totalPause);
        }

        await Assert.That(steadyRatio).IsGreaterThan(0.02);
        await Assert.That(steadyRatio).IsLessThan(0.04);

        // Inject a single 250ms Gen2 pause at t=10.25s (previously aliased to 100% on a 250ms tick!).
        totalPause += TimeSpan.FromMilliseconds(250);
        var afterSingleGen2 = window.Record(Tick, totalPause);
        await Assert.That(afterSingleGen2).IsLessThan(AdaptiveParallelismPolicy.GcHeadroomPauseRatio);

        // Now inject a genuine sustained GC storm: 50ms STW every 250ms (20% time in GC) for 10s.
        var stormRatio = 0d;
        for (var i = 0; i < 40; i++)
        {
            totalPause += TimeSpan.FromMilliseconds(50);
            stormRatio = window.Record(Tick, totalPause);
        }

        await Assert.That(stormRatio).IsGreaterThanOrEqualTo(0.18);
        await Assert.That(stormRatio).IsLessThanOrEqualTo(0.22);
    }

    [Test]
    public async Task SharedBudgetPressureGate_Ignores_Solo_And_Io_Siblings_And_Engages_With_Hysteresis_On_Cpu_Saturation()
    {
        var gate = new SharedBudgetPressureGate();
        var poll = TimeSpan.FromMilliseconds(500);

        // Solo process at 100% CPU for 30s: NEVER engages (fixes Dekaf/Reservoir 5 <-> 8 <-> 16 flapping).
        for (var i = 0; i < 60; i++)
        {
            await Assert.That(gate.Update(poll, collectiveCpuUtilization: 1.0, members: 1)).IsFalse();
        }

        // Relayer scenario: 4 I/O siblings using 20% collective CPU with a brief 1.5s 95% spike: NEVER engages.
        for (var i = 0; i < 20; i++)
        {
            await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.20, members: 4)).IsFalse();
        }

        for (var i = 0; i < 3; i++)
        {
            await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.95, members: 4)).IsFalse();
        }

        await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.20, members: 4)).IsFalse();

        // 4 CPU-bound siblings sustaining >= 85% collective CPU for 3s (6 polls): engages cleanly.
        for (var i = 0; i < 5; i++)
        {
            await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.92, members: 4)).IsFalse();
        }

        await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.92, members: 4)).IsTrue();

        // Hysteresis: brief 1s dip to 50% or hovering at 75% keeps it engaged (no 500ms flapping!).
        await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.50, members: 4)).IsTrue();
        await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.50, members: 4)).IsTrue();
        await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.75, members: 4)).IsTrue();

        // Sustained <= 65% for 3s (6 polls): releases cleanly.
        for (var i = 0; i < 5; i++)
        {
            await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.55, members: 4)).IsTrue();
        }

        await Assert.That(gate.Update(poll, collectiveCpuUtilization: 0.55, members: 4)).IsFalse();
    }

    [Test]
    public async Task Policy_Applies_SharedCeiling_Smoothly_And_Recovers_When_Released()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Engage shared ceiling of 3 under collective sibling CPU saturation.
        var capped = policy.OnSample(new AdaptiveSample(
            Tick,
            CpuUtilization: 0.96,
            ProcessCpuUtilization: 0.30,
            CollectiveBudgetCpuShare: 0.92,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            ActiveSlots: 8,
            BudgetMembers: 4,
            SharedCeiling: 3));

        await Assert.That(capped.Change).IsEqualTo(AdaptiveLimitChange.SharedBudgetCap);
        await Assert.That(capped.Limit).IsEqualTo(3);

        // While SharedCeiling stays at 3, policy must not raise above 3 even with headroom.
        var held = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.30,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            ActiveSlots: 3,
            BudgetMembers: 4,
            SharedCeiling: 3,
            LatencyRatio: 1.0), 40);

        await Assert.That(policy.Limit).IsEqualTo(3);
        await Assert.That(held.Change).IsEqualTo(AdaptiveLimitChange.None);

        // Once siblings finish and SharedCeiling releases (int.MaxValue), policy recovers toward 8.
        var recovered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.30,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            ActiveSlots: 3,
            BudgetMembers: 1,
            SharedCeiling: int.MaxValue,
            LatencyRatio: 1.0), 40);

        await Assert.That(recovered.Limit).IsGreaterThan(3);
    }

    [Test]
    public async Task Controller_Tracks_Limit_Changes_During_WarmUp_Without_Contradicting_Headline()
    {
        var logger = new RecordingLogger();
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 4, Minimum: 1, Maximum: 16, SharedBudget: 8));
        var controller = AdaptiveParallelismController.Start(limiter, logger);
        await Assert.That(controller).IsNotNull();

        // Simulate a sibling joining during WarmUp and moving the limit 4 -> 2 before any sample runs.
        limiter.SetShare(2, members: 2);
        controller!.Dispose();

        var summary = logger.Messages.Where(m => m.Level == TUnit.Core.Logging.LogLevel.Information).Select(m => m.Message).Single();
        await Assert.That(summary).Contains("went from 4 to 2 (lowest 2, highest 4)");
    }

    [Test]
    public async Task Policy_Finds_Io_Downstream_Knee_And_Stays_Near_Optimal_Without_Overshooting()
    {
        // Simulates Respire networking suite: 4 vCPU starting at 8, downstream knee at 12 slots.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        var limit = 8;

        for (var i = 0; i < 240; i++)
        {
            var latencyRatio = limit <= 12 ? 1.02 : (double) limit / 12.0;
            var decision = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.30,
                ProcessCpuUtilization: 0.22,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 2,
                LimitReached: true,
                OwnCores: 0.9,
                ActiveSlots: limit,
                LatencyRatio: latencyRatio));

            if (decision.Change != AdaptiveLimitChange.None)
            {
                limit = decision.Limit;
            }
        }

        // Should discover and stay near the 12-slot knee (10..15) rather than camping at 32.
        await Assert.That(policy.Limit).IsGreaterThanOrEqualTo(10);
        await Assert.That(policy.Limit).IsLessThanOrEqualTo(15);
    }

    [Test]
    public async Task TestExecutionTelemetry_Separates_PreEpoch_From_CurrentEpoch_Completions()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // Baseline completions at epoch 0.
        telemetry.RecordCompletion("t1", "MyClass", 10 * ms, 0, false, false, sessionEpoch: 0);
        telemetry.RecordCompletion("t2", "MyClass", 10 * ms, 0, false, false, sessionEpoch: 0);
        var w0 = telemetry.DrainSample();
        await Assert.That(w0.Completions).IsEqualTo(2);
        await Assert.That(w0.CurrentEpochCompletions).IsEqualTo(2);

        // Advance epoch to 1; pre-epoch completion (sessionEpoch: 0) must NOT count as current-epoch.
        telemetry.AdvanceSessionEpoch(1);
        telemetry.RecordCompletion("old-1", "MyClass", 50 * ms, 0, false, false, sessionEpoch: 0);
        var w1 = telemetry.DrainSample();
        await Assert.That(w1.Completions).IsEqualTo(1);
        await Assert.That(w1.CurrentEpochCompletions).IsEqualTo(0);
        await Assert.That(w1.LatencyRatio).IsEqualTo(0);

        // Post-epoch completion (sessionEpoch: 1) counts and contributes its latency ratio.
        telemetry.RecordCompletion("new-1", "MyClass", 10 * ms, 0, false, false, sessionEpoch: 1);
        var w2 = telemetry.DrainSample();
        await Assert.That(w2.Completions).IsEqualTo(1);
        await Assert.That(w2.CurrentEpochCompletions).IsEqualTo(1);
        await Assert.That(w2.LatencyRatio).IsGreaterThan(0.8);

        // Undrained completion arriving right before AdvanceSessionEpoch/AdvanceLimiterEpoch must
        // be cleared so it cannot masquerade as new-epoch evidence on the next drain.
        telemetry.RecordCompletion("stale-race", "MyClass", 10 * ms, 0, false, false, limiterType: typeof(HealthyAdaptiveLimit), sessionEpoch: 1, limiterEpoch: 0);
        telemetry.AdvanceSessionEpoch(2);
        telemetry.AdvanceLimiterEpoch(typeof(HealthyAdaptiveLimit), 1);

        var wAfterAdvance = telemetry.DrainSample();
        await Assert.That(wAfterAdvance.CurrentEpochCompletions).IsEqualTo(0);
        await Assert.That(wAfterAdvance.LatencyRatio).IsEqualTo(0);

        var limiterAfterAdvance = telemetry.DrainLimiterSample(typeof(HealthyAdaptiveLimit));
        await Assert.That(limiterAfterAdvance.CurrentEpochCompletions).IsEqualTo(0);
        await Assert.That(limiterAfterAdvance.LatencyRatio).IsEqualTo(0);
    }

    [Test]
    public async Task First_Physics_Probe_Of_60s_Suite_Uses_Observed_Duration_And_Does_Not_Timeout_At_30s()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(16, 4, 64), processorCount: 8);
        var slot60s = Stopwatch.Frequency * 60L;

        // 4 baseline 60-second tests finish (below the 8-completion measurable throughput window):
        // triggers probe 16 -> 20 with observed test duration = 60s -> deadline = 150s (not 30s).
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.25,
            ProcessCpuUtilization: 0.15,
            MemoryLoad: 0.35,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 1.2,
            ActiveSlots: 16,
            LatencyRatio: 1.0,
            SlotTicks: slot60s), 12);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(20);

        // Wait 60 seconds (240 ticks) while newly admitted 60s tests are still running: MUST NOT time out at 30s!
        var waiting = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.28,
            ProcessCpuUtilization: 0.18,
            MemoryLoad: 0.35,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            CurrentEpochCompletions: 0,
            LimitReached: true,
            OwnCores: 1.4,
            ActiveSlots: 20), 240);

        await Assert.That(waiting.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(20);

        // Once 4 newly admitted 60s tests finish cleanly with steady latency, the probe is accepted!
        var accepted = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.28,
            ProcessCpuUtilization: 0.18,
            MemoryLoad: 0.35,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 4,
            CurrentEpochCompletions: 4,
            LimitReached: true,
            OwnCores: 1.4,
            ActiveSlots: 20,
            LatencyRatio: 1.03,
            SlotTicks: slot60s * 4), 4);

        await Assert.That(accepted.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(policy.Limit).IsGreaterThanOrEqualTo(20);
    }

    [Test]
    [NotInParallel("TUNIT_SHARED_PARALLEL_BUDGET_ENV")]
    public async Task SharedParallelBudget_Explicit_Auto_Enables_Pressure_Coordinated_Mode_In_Adaptive()
    {
        var previous = Environment.GetEnvironmentVariable("TUNIT_SHARED_PARALLEL_BUDGET");
        try
        {
            Environment.SetEnvironmentVariable("TUNIT_SHARED_PARALLEL_BUDGET", "auto");

            var adaptiveName = SharedParallelBudget.GetConfiguredName(isAdaptive: true, out var adaptiveIsAuto);
            await Assert.That(adaptiveName).IsNotNull();
            await Assert.That(adaptiveIsAuto).IsTrue();

            var fixedName = SharedParallelBudget.GetConfiguredName(isAdaptive: false, out var fixedIsAuto);
            await Assert.That(fixedName).IsNotNull();
            await Assert.That(fixedIsAuto).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TUNIT_SHARED_PARALLEL_BUDGET", previous);
        }
    }

    [Test]
    public async Task SharedParallelBudget_Summary_Never_Contradicts_Solo_Process()
    {
        var explicitSolo = SharedParallelBudget.FormatSummary("ci", budget: 8, lowestPart: 8, highestPart: 8, mostMembers: 1, adaptive: true, processName: "Reservoir.Tests, net10.0");
        await Assert.That(explicitSolo).DoesNotContain("grows as other processes finish");
        await Assert.That(explicitSolo).Contains("part of 8 tests in parallel");

        var autoIo = SharedParallelBudget.FormatAutoCoordinatedSummary("ci", mostMembers: 4, everEngagedCap: false, engagedBudget: 0, lowestCap: int.MaxValue, highestCap: 0, processName: "Relayer.Tests, net10.0");
        await Assert.That(autoIo).Contains("up to 4 test processes coordinated");
        await Assert.That(autoIo).Contains("85% shared-cap threshold");
        await Assert.That(autoIo).Contains("no shared cap was applied");

        var autoIoWithPeak = SharedParallelBudget.FormatAutoCoordinatedSummary("ci", mostMembers: 4, everEngagedCap: false, engagedBudget: 0, lowestCap: int.MaxValue, highestCap: 0, processName: "Search.Tests, net10.0", peakCollectiveCpuShare: 0.38);
        await Assert.That(autoIoWithPeak).Contains("measured test-process CPU peaked at 38% of capacity");
        await Assert.That(autoIoWithPeak).Contains("only sampled test-process CPU counts toward this cap");

        // A brief burst above 85% that didn't last EngageDuration (3s) must NOT say "below the 85% threshold".
        var autoBriefBurst = SharedParallelBudget.FormatAutoCoordinatedSummary("ci", mostMembers: 4, everEngagedCap: false, engagedBudget: 0, lowestCap: int.MaxValue, highestCap: 0, processName: "Burst.Tests, net10.0", peakCollectiveCpuShare: 0.92);
        await Assert.That(autoBriefBurst).Contains("briefly peaked at 92% of CPU capacity");
        await Assert.That(autoBriefBurst).Contains("did not sustain 85% for 3s");
        await Assert.That(autoBriefBurst).DoesNotContain("below the 85%");

        var autoCpu = SharedParallelBudget.FormatAutoCoordinatedSummary("ci", mostMembers: 4, everEngagedCap: true, engagedBudget: 6, lowestCap: 1, highestCap: 3, processName: "Cpu.Tests, net10.0");
        await Assert.That(autoCpu).Contains("shared CPU budget 6");
        await Assert.That(autoCpu).Contains("1 to 3 tests in parallel");
    }

    [Test]
    public async Task Telemetry_Separates_Distinct_Methods_In_Same_Class_And_Uses_Symmetric_Baseline()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // Distinct methods in the same class with 100x different durations must not fabricate latency inflation.
        telemetry.RecordCompletion("t1", "OrderTests", 5 * ms, 0, false, false, methodKey: "OrderTests.ValidateFast");
        telemetry.RecordCompletion("t2", "OrderTests", 5 * ms, 0, false, false, methodKey: "OrderTests.ValidateFast");
        telemetry.RecordCompletion("t3", "OrderTests", 500 * ms, 0, false, false, methodKey: "OrderTests.RoundTripKafka");
        telemetry.RecordCompletion("t4", "OrderTests", 800 * ms, 0, false, false, methodKey: "OrderTests.RetryTimeout");
        var uniqueMethodsWindow = telemetry.DrainSample();
        await Assert.That(uniqueMethodsWindow.LatencyRatio).IsEqualTo(0);

        // Parameterized method with alternating fast/slow data rows (50ms / 150ms) stays near ~1.0
        // under symmetric EWMA rather than collapsing to a 50ms lower envelope and reporting ~2.0-3.0.
        for (var i = 0; i < 6; i++)
        {
            var dur = (i % 2 == 0 ? 50 : 150) * ms;
            telemetry.RecordCompletion($"row-{i}", "OrderTests", dur, 0, false, false, methodKey: "OrderTests.ParameterizedRows");
        }

        var alternatingWindow = telemetry.DrainSample();
        await Assert.That(alternatingWindow.LatencyRatio).IsGreaterThan(0.7);
        await Assert.That(alternatingWindow.LatencyRatio).IsLessThan(1.3);

        // Genuine 2.5x downstream queueing on that same method is still clearly detected.
        telemetry.RecordCompletion("row-q1", "OrderTests", 260 * ms, 0, false, false, methodKey: "OrderTests.ParameterizedRows");
        telemetry.RecordCompletion("row-q2", "OrderTests", 260 * ms, 0, false, false, methodKey: "OrderTests.ParameterizedRows");
        var queuedWindow = telemetry.DrainSample();
        await Assert.That(queuedWindow.LatencyRatio).IsGreaterThan(2.0);
        await Assert.That(queuedWindow.LatencyRatioSamples).IsEqualTo(2);
    }

    [Test]
    public async Task Physics_Probe_Scales_Unique_Method_Io_Suite_Using_PreTrial_Throughput_And_Reverts_At_Bottleneck()
    {
        // Simulates Relayer / Dekaf integration suites: unique test methods (LatencyRatio == 0),
        // ~2.4 completions/sec at limit 8 (~0.6 per 250ms tick), 30% CPU.
        var scalingPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        var raised = default(AdaptiveDecision);
        var frac = 0d;

        for (var i = 0; i < 20; i++)
        {
            frac += 2.4 * Tick.TotalSeconds;
            var done = (long) frac;
            frac -= done;
            raised = scalingPolicy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.30,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 8,
                LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // At limit 10, throughput scales proportionally (2.4 -> 3.0/s) with unique methods (LatencyRatio == 0).
        // Must wait for the full 10s throughput window and ACCEPT 10 instead of false-reverting.
        frac = 0;
        for (var i = 0; i < 48; i++)
        {
            frac += 3.0 * Tick.TotalSeconds;
            var done = (long) frac;
            frac -= done;
            var verdict = scalingPolicy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.35,
                ProcessCpuUtilization: 0.18,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                CurrentEpochCompletions: done,
                LimitReached: true,
                OwnCores: 0.72,
                ActiveSlots: scalingPolicy.Limit,
                LatencyRatio: 0));
            await Assert.That(verdict.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
            if (!scalingPolicy.IsBusy)
            {
                break;
            }
        }

        await Assert.That(scalingPolicy.IsBusy).IsFalse();
        await Assert.That(scalingPolicy.Limit).IsGreaterThanOrEqualTo(10);

        // Now verify a downstream bottleneck: throughput stays flat at 2.4/s at limit 10 -> MUST revert to 8.
        var cappedPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        frac = 0;
        for (var i = 0; i < 20; i++)
        {
            frac += 2.4 * Tick.TotalSeconds;
            var done = (long) frac;
            frac -= done;
            var decision = cappedPolicy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.30,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 8,
                LatencyRatio: 0));
            if (decision.Change == AdaptiveLimitChange.PhysicsProbe)
            {
                break;
            }
        }

        await Assert.That(cappedPolicy.Limit).IsEqualTo(10);

        var reverted = default(AdaptiveDecision);
        frac = 0;
        for (var i = 0; i < 48; i++)
        {
            frac += 2.4 * Tick.TotalSeconds;
            var done = (long) frac;
            frac -= done;
            reverted = cappedPolicy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.30,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                CurrentEpochCompletions: done,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 10,
                LatencyRatio: 0));
            if (reverted.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(reverted.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Physics_Probe_Tolerates_Cpu_Jitter_Around_60_Percent_Like_Reservoir()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        // Reservoir shape: ~60% average CPU with every 4th 250ms tick spiking to 74%.
        // Previously any single tick >= 65% reset _physicsHeadroomTime to 0, starving probes.
        var raised = default(AdaptiveDecision);
        for (var i = 0; i < 32; i++)
        {
            var cpu = i % 4 == 3 ? 0.74 : 0.56;
            raised = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: cpu,
                ProcessCpuUtilization: cpu * 0.8,
                MemoryLoad: 0.40,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                LimitReached: true,
                OwnCores: cpu * 3.2,
                ActiveSlots: 8,
                LatencyRatio: 1.0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);
    }

    [Test]
    public async Task Idle_Escape_Backs_Off_Exponentially_To_Prevent_E2e_YoYo_Oscillation()
    {
        // Reproduces Private App E2E smoke suite (8 vCPU, start 16, floor 8) with brief 2s
        // browser/navigation lulls between heavy CPU waves.
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(16, 4, 64),
            processorCount: 8,
            startupLowerHold: TimeSpan.Zero);

        var cpuLowerings = 0;
        var idleRecoveries = 0;
        var history = new List<string>();

        // Simulate 12 waves: each wave has 25s of CPU saturation followed by a brief 2.5s idle lull.
        for (var wave = 0; wave < 12; wave++)
        {
            for (var i = 0; i < 100; i++)
            {
                var decision = policy.OnSample(new AdaptiveSample(
                    Tick,
                    CpuUtilization: 0.98,
                    ProcessCpuUtilization: 0.92,
                    MemoryLoad: 0.50,
                    QueueDelay: TimeSpan.FromMilliseconds(150),
                    CompletedTests: 2,
                    LimitReached: true,
                    CpuStalled: true,
                    OwnCores: 7.5,
                    ActiveSlots: policy.Limit));
                if (decision.Change != AdaptiveLimitChange.None)
                {
                    history.Add($"w{wave}s{i}:{decision.Change}->{decision.Limit}");
                }
                if (decision.Change == AdaptiveLimitChange.CpuSaturation)
                {
                    cpuLowerings++;
                }
            }

            for (var i = 0; i < 10; i++)
            {
                var decision = policy.OnSample(new AdaptiveSample(
                    Tick,
                    CpuUtilization: 0.15,
                    ProcessCpuUtilization: 0.10,
                    MemoryLoad: 0.50,
                    QueueDelay: TimeSpan.Zero,
                    CompletedTests: 0,
                    LimitReached: true,
                    OwnCores: 0.8,
                    ActiveSlots: policy.Limit));
                if (decision.Change != AdaptiveLimitChange.None)
                {
                    history.Add($"w{wave}l{i}:{decision.Change}->{decision.Limit}");
                }
                if (decision.Change == AdaptiveLimitChange.IdleRecovery)
                {
                    idleRecoveries++;
                }
            }
        }

        // First wave may escape once, then exponential backoff must stop brief 2.5s lulls from
        // triggering repeated IdleRecovery -> CpuSaturation yo-yo cycles.
        await Assert.That(idleRecoveries).IsLessThanOrEqualTo(2).Because(string.Join(", ", history));
        await Assert.That(cpuLowerings).IsLessThanOrEqualTo(5).Because(string.Join(", ", history));
        await Assert.That(policy.Limit).IsLessThanOrEqualTo(9).Because(string.Join(", ", history));
    }

    [Test]
    public async Task Sustained_Own_Cpu_Oversubscription_Lowers_Without_Linux_Psi_Or_Queue_Delay()
    {
        // Reproduces Windows/macOS CPU-bound Roslyn suite (4 cores, start 8, no Linux PSI CpuStalled,
        // no thread-pool QueueDelay, own process burning 3.85/4.0 cores with 18% GC pause overhead).
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        var reverted = 0;
        for (var i = 0; i < 160; i++)
        {
            var decision = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.96,
                ProcessCpuUtilization: 0.94,
                MemoryLoad: 0.45,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 3,
                LimitReached: true,
                CpuStalled: false,
                OwnCores: 3.85,
                ActiveSlots: policy.Limit,
                GcPauseRatio: 0.16));
            if (decision.Change is AdaptiveLimitChange.LowerReverted or AdaptiveLimitChange.LowerRevertedForCpuTime)
            {
                reverted++;
            }
        }

        await Assert.That(policy.Limit).IsEqualTo(4);
        await Assert.That(reverted).IsEqualTo(0);
    }

    [Test]
    public async Task Knee_Damping_Reduces_Repeated_Probes_Above_Initial_And_Resets_On_Workload_Shift()
    {
        // Simulates Respire networking suite: scales 8 -> 12 cleanly, then hits a downstream knee at 12.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Scale up above Initial (8 -> 10 -> 12) and finish any in-flight probe so we observe
        // the settled working limit at the downstream knee.
        for (var i = 0; i < 160; i++)
        {
            var throughputPerTick = Math.Min(policy.Limit, 12) >= 12 ? 3 : (policy.Limit >= 10 ? 2 : 1);
            var latency = policy.Limit <= 12 ? 1.02 : (double) policy.Limit / 12.0;
            policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.30,
                ProcessCpuUtilization: 0.20,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: throughputPerTick,
                CurrentEpochCompletions: throughputPerTick,
                LimitReached: true,
                OwnCores: 0.8,
                ActiveSlots: policy.Limit,
                LatencyRatio: latency));
            if (i >= 100 && !policy.IsBusy)
            {
                break;
            }
        }

        var workingLimit = policy.Limit;
        await Assert.That(workingLimit).IsGreaterThanOrEqualTo(10);
        await Assert.That(workingLimit).IsLessThanOrEqualTo(15);

        // Run 6 more minutes at the confirmed knee: backoff grows 5s -> 10s -> 20s -> 40s -> 80s -> 120s
        // (<= 6 retries across 6 minutes instead of ~12 retries at the uncapped 30s cadence).
        var retriesDuring6Minutes = 0;
        for (var i = 0; i < 1440; i++)
        {
            var latency = policy.Limit <= workingLimit ? 1.02 : 1.6;
            var decision = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.30,
                ProcessCpuUtilization: 0.20,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 3,
                CurrentEpochCompletions: 3,
                LimitReached: true,
                OwnCores: 0.8,
                ActiveSlots: policy.Limit,
                LatencyRatio: latency));
            if (decision.Change is AdaptiveLimitChange.Probe or AdaptiveLimitChange.PhysicsProbe)
            {
                retriesDuring6Minutes++;
            }
        }

        await Assert.That(retriesDuring6Minutes).IsLessThanOrEqualTo(6);

        // Now workload shifts to faster, uncontended tests (3 -> 8 completions/tick, steady latency 1.0):
        // knee damping lifts and the policy scales higher cleanly.
        for (var i = 0; i < 360; i++)
        {
            var completions = (long) Math.Round(policy.Limit * 0.75);
            policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.25,
                ProcessCpuUtilization: 0.18,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: completions,
                CurrentEpochCompletions: completions,
                LimitReached: true,
                OwnCores: 0.7,
                ActiveSlots: policy.Limit,
                LatencyRatio: 1.0));
        }

        await Assert.That(policy.Limit).IsGreaterThan(workingLimit);
    }

    [Test]
    public async Task Gc_Blocker_Precedence_Thresholds_And_Inline_Headline_Figure()
    {
        // 1. At 99% CPU + 18% GC, CpuBusy MUST win over GcPressure (fixes Relayer / Private App / Respire).
        var busyPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        Step(busyPolicy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.99,
            ProcessCpuUtilization: 0.40,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 3,
            LimitReached: true,
            OwnCores: 1.6,
            ActiveSlots: 8,
            GcPauseRatio: 0.18), 40);
        await Assert.That(busyPolicy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.CpuBusy);

        // 2. Normal 13% GC peak (below 15% GcHeadroomPauseRatio) at 35% CPU must NOT block raises.
        var normalGcPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        var raised = Step(normalGcPolicy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.35,
            ProcessCpuUtilization: 0.25,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 2,
            LimitReached: true,
            OwnCores: 1.0,
            ActiveSlots: 8,
            GcPauseRatio: 0.13,
            LatencyRatio: 1.0), 16);
        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // 3. Genuine high GC (28%) while CPUs have headroom reports GcPressure AND carries peak inline in headline.
        var gcPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        Step(gcPolicy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.35,
            ProcessCpuUtilization: 0.25,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 3,
            LimitReached: true,
            OwnCores: 1.0,
            ActiveSlots: 8,
            GcPauseRatio: 0.28), 40);
        await Assert.That(gcPolicy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.GcPressure);

        var gcStats = new AdaptiveRunStatistics(0.35, 0.25, TimeSpan.Zero, AdaptiveRaiseBlocker.GcPressure)
        {
            Sampled = TimeSpan.FromSeconds(40),
            RunTime = TimeSpan.FromSeconds(42),
            WaitedForLimit = TimeSpan.FromSeconds(30),
            CpuUtilizationWhileWaiting = 0.35,
            PeakGcPauseRatio = 0.28,
            PeakGcPauseWindow = TimeSpan.FromSeconds(7),
        };
        var stayedHeadline = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, gcStats, "Messaging.Tests");
        await Assert.That(stayedHeadline).Contains("GC pause overhead was high (peak 28% over 7s).");

        // When window span is unset, omit the fixed duration rather than fabricating "over 10s".
        var noSpanHeadline = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, gcStats with { PeakGcPauseWindow = TimeSpan.Zero }, "Messaging.Tests");
        await Assert.That(noSpanHeadline).Contains("GC pause overhead was high (peak 28%).");
    }

    [Test]
    public async Task Summary_Reports_Modal_Limit_And_Explains_Busy_Settling_Wait()
    {
        // Dekaf unit suite: 8 for 5s, 9 for 20s, 12 for 63s (70% at 12, ended at 9).
        var timeAtLimit = new Dictionary<int, TimeSpan>
        {
            [8] = TimeSpan.FromSeconds(5),
            [9] = TimeSpan.FromSeconds(20),
            [12] = TimeSpan.FromSeconds(63),
        };
        var modal = AdaptiveParallelismController.ComputeModalLimit(timeAtLimit, finalLimit: 9);
        await Assert.That(modal).IsEqualTo(12);

        // When final limit already matches modal limit or ties the longest duration, return null.
        await Assert.That(AdaptiveParallelismController.ComputeModalLimit(timeAtLimit, finalLimit: 12)).IsNull();
        var tied = new Dictionary<int, TimeSpan>
        {
            [8] = TimeSpan.FromSeconds(10),
            [12] = TimeSpan.FromSeconds(10),
        };
        await Assert.That(AdaptiveParallelismController.ComputeModalLimit(tied, finalLimit: 12)).IsNull();

        // Intermittent demand (LimitNotReached) must not falsely blame completion count.
        var intermittentTotals = new AdaptiveRunTotals();
        intermittentTotals.Add(TimeSpan.FromSeconds(20), 0.30, 0.20, AdaptiveRaiseBlocker.LimitNotReached, heldForOutsideLoad: false, cpuBusy: false, policyBusy: false);
        var intermittentHeadline = AdaptiveParallelismSummary.Format(8, 8, 8, 8, changes: 0, changesPutBack: 0, intermittentTotals.ToStatistics());
        await Assert.That(intermittentHeadline).Contains("demand was too intermittent across measurement windows to try a raise.");
        await Assert.That(intermittentHeadline).DoesNotContain("too few completions");

        var totals = new AdaptiveRunTotals();
        totals.Add(TimeSpan.FromSeconds(20), 0.55, 0.40, AdaptiveRaiseBlocker.None, heldForOutsideLoad: false, cpuBusy: false, policyBusy: true);
        var stats = totals.ToStatistics()!.Value with
        {
            RunTime = TimeSpan.FromSeconds(88),
            ModalLimit = modal,
        };

        var headline = AdaptiveParallelismSummary.Format(8, 9, 8, 12, changes: 4, changesPutBack: 1, stats, "Dekaf.Tests.Unit");
        await Assert.That(headline).Contains("went from 8 to 9 (mostly at 12, lowest 8, highest 12, 4 changes, 1 put back).");
        await Assert.That(headline).Contains("the controller was settling or measuring a limit change during most of this wait.");
    }

    [Test]
    public async Task Physics_Probe_Accepts_SubMeasurable_Unique_Method_Throughput_Gain_With_Flat_Cpu()
    {
        // Specifically covers the 4-7 completion window (below MinimumWindowCompletions = 8)
        // with LatencyRatio == 0 and flat OwnCores: must accept when epoch completions met
        // _physicsProbeRequiredCompletions and throughput grew over the pre-trial baseline.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Pre-trial at limit 8: 4 completions over 8s = 0.5 test/s (1 completion every 8 ticks).
        var raised = default(AdaptiveDecision);
        for (var i = 0; i < 40; i++)
        {
            var done = i % 8 == 7 ? 1 : 0;
            raised = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.25,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.30,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 8,
                LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Settle (1s = 4 ticks), then complete 7 epoch tests evenly over the 10s WorkWindow
        // (0.7 tests/s vs 0.5625 corrected baseline -> (7-0.5)/10 = 0.65 >= 0.6047), still
        // below MinimumWindowCompletions (8), with LatencyRatio == 0 and flat OwnCores == 0.6.
        for (var i = 0; i < 4; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.25,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.30,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 0,
                CurrentEpochCompletions: 0,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 10,
                LatencyRatio: 0));
        }

        for (var i = 0; i < 44; i++)
        {
            var done = ((i + 1) * 7 / 40) - (i * 7 / 40); // 7 completions over 40 ticks (10s, < MinimumWindowCompletions = 8)
            var decision = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.25,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.30,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                CurrentEpochCompletions: done,
                LimitReached: true,
                OwnCores: 0.6,
                ActiveSlots: 10,
                LatencyRatio: 0));
            await Assert.That(decision.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
            if (!policy.IsBusy)
            {
                break;
            }
        }

        await Assert.That(policy.Limit).IsEqualTo(10);
        await Assert.That(policy.IsBusy).IsFalse();
    }

    [Test]
    public async Task Telemetry_Freezes_Latency_Baseline_During_Active_Probe_So_Settling_Rows_Do_Not_Mask_Inflation()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // Warm method baseline at 100ms.
        for (var i = 0; i < 6; i++)
        {
            telemetry.RecordCompletion($"warm-{i}", "ProbeClass", 100 * ms, 0, false, false, methodKey: "ProbeClass.SlowRow");
        }
        telemetry.DrainSample();

        // Freeze baseline during raise probe (settling + scored window), then run 8 settling rows
        // and 8 scored rows all inflated 1.5x (150ms). Baseline must stay pinned near 100ms so
        // the scored window reports ~1.50x inflation (well above 1.1625 cutoff) instead of drifting.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"settle-{i}", "ProbeClass", 150 * ms, 0, false, false, methodKey: "ProbeClass.SlowRow");
        }
        telemetry.DrainSample();

        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"score-{i}", "ProbeClass", 150 * ms, 0, false, false, methodKey: "ProbeClass.SlowRow");
        }
        var scored = telemetry.DrainSample();
        await Assert.That(scored.LatencyRatio).IsGreaterThan(1.40);

        // Once unfrozen, EWMA resumes adapting normally.
        telemetry.SetSessionLatencyBaselineFrozen(false);
        for (var i = 0; i < 20; i++)
        {
            telemetry.RecordCompletion($"after-{i}", "ProbeClass", 150 * ms, 0, false, false, methodKey: "ProbeClass.SlowRow");
        }
        var adapted = telemetry.DrainSample();
        await Assert.That(adapted.LatencyRatio).IsLessThan(1.30);
    }

    [Test]
    public async Task Physics_Probe_Ignores_Settle_Completions_And_Rejects_Unchanged_Burst_Cadence()
    {
        // Verifies both #4 (settle completions do not satisfy the scored epoch gate) and #5
        // (3 completions every 2s burst cadence does not falsely accept over a 3s window).
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // 3 completions every 2s (every 8 ticks) -> 1.5 tests/s cadence.
        var raised = default(AdaptiveDecision);
        var tick = 0;
        for (; tick < 48; tick++)
        {
            var done = tick % 8 == 7 ? 3 : 0;
            raised = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: done, LimitReached: true, OwnCores: 0.6, ActiveSlots: 8, LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);

        // Continue the exact same 3-per-2s burst cadence (zero throughput gain): must revert to 8!
        var reverted = default(AdaptiveDecision);
        for (var i = 0; i < 60; i++)
        {
            tick++;
            var done = tick % 8 == 7 ? 3 : 0;
            reverted = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: done, CurrentEpochCompletions: done,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
            if (reverted.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(reverted.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Physics_Probe_Discards_Settle_Completions_And_Rejects_Old_Epoch_Only_Throughput()
    {
        // Covers CodeRabbit #6 and #13:
        // 1) Completions during settling (meeting required epoch count) are discarded when settling ends.
        // 2) Old-epoch completions during the scored window (CurrentEpochCompletions == 0) cannot
        //    satisfy either the epoch gate or the throughput check on their own.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Smooth 2/s baseline at limit 8 -> probes 8 -> 10 after 4s.
        var raised = default(AdaptiveDecision);
        for (var i = 0; i < 24; i++)
        {
            var done = i % 2 == 1 ? 1 : 0;
            raised = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: done, LimitReached: true, OwnCores: 0.6, ActiveSlots: 8, LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // During settling (4 ticks = 1s), feed 4 current-epoch completions (well above required = 2).
        // These MUST be discarded when settling finishes.
        for (var i = 0; i < 4; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: 1,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
        }

        // During the 10s scored window, feed high total throughput (4/s = 1/tick) with ONLY 1 new-epoch
        // completion (< required 2), then 2 new-epoch completions + 38 old-epoch completions:
        // Case A: zero current-epoch completions in scored window -> must revert (not accept via settle leak).
        var verdictA = default(AdaptiveDecision);
        for (var i = 0; i < 160; i++)
        {
            verdictA = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: 0,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
            if (verdictA.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(verdictA.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(verdictA.Limit).IsEqualTo(8);

        // Case B: 2 new-epoch completions (satisfies epoch gate) + 38 old-epoch completions (4/s total
        // vs 2/s baseline, but only 0.2/s from new-epoch tests): must revert because throughput uses
        // the same current-epoch population as the epoch gate.
        var policyB = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        for (var i = 0; i < 24; i++)
        {
            var done = i % 2 == 1 ? 1 : 0;
            var d = policyB.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: done, LimitReached: true, OwnCores: 0.6, ActiveSlots: 8, LatencyRatio: 0));
            if (d.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(policyB.Limit).IsEqualTo(10);

        for (var i = 0; i < 4; i++)
        {
            policyB.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 0, CurrentEpochCompletions: 0,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
        }

        var verdictB = default(AdaptiveDecision);
        for (var i = 0; i < 60; i++)
        {
            var epochDone = i < 2 ? 1 : 0; // only 2 new-epoch completions, 38+ old-epoch completions
            verdictB = policyB.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: epochDone,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
            if (verdictB.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(verdictB.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(verdictB.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Physics_Probe_Rejects_Unchanged_Periodic_Burst_Cadences_And_Accepts_Real_Burst_Scaling()
    {
        // Regressions for Codex P2, Greptile P1, and CodeRabbit burst-aliasing findings:
        // flat burst cadences (8 every 2s, 8 every 3s, 8 every 3.5s, 12 every 3s) must ALL revert.
        var flatCadences = new (int BurstSize, int PeriodTicks)[]
        {
            (8, 8),   // 8 every 2.0s (4.0/s)
            (8, 12),  // 8 every 3.0s (2.67/s)
            (8, 14),  // 8 every 3.5s (2.29/s)
            (12, 12), // 12 every 3.0s (4.0/s)
        };

        foreach (var (burstSize, periodTicks) in flatCadences)
        {
            var flatPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
            var raised = default(AdaptiveDecision);
            var tick = 0;
            for (; tick < 60; tick++)
            {
                var done = tick % periodTicks == periodTicks - 1 ? burstSize : 0;
                raised = flatPolicy.OnSample(new AdaptiveSample(
                    Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                    CompletedTests: done, LimitReached: true, OwnCores: 0.6, ActiveSlots: 8, LatencyRatio: 0));
                if (raised.Change != AdaptiveLimitChange.None)
                {
                    break;
                }
            }
            await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
            await Assert.That(raised.Limit).IsEqualTo(10);
            // Must wait for at least a multi-burst window (never a single 2s burst at tick 7).
            await Assert.That(tick).IsGreaterThanOrEqualTo(15);

            var reverted = default(AdaptiveDecision);
            for (var i = 0; i < 60; i++)
            {
                tick++;
                var done = tick % periodTicks == periodTicks - 1 ? burstSize : 0;
                reverted = flatPolicy.OnSample(new AdaptiveSample(
                    Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                    CompletedTests: done, CurrentEpochCompletions: done,
                    LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
                if (reverted.Change != AdaptiveLimitChange.None)
                {
                    break;
                }
            }
            await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
            await Assert.That(reverted.Limit).IsEqualTo(8);
        }

        // Conversely, when bursts genuinely scale +25% (8 every 2s -> 10 every 2s), it must accept
        // both at limit 8 -> 10 (steady baseline) AND at limit 16 -> 20 (sub-window baseline where
        // extending past 10s resolves burst-guard ambiguity, Greptile P1).
        foreach (var (initialLimit, expectedRaisedLimit) in new[] { (8, 10), (16, 20) })
        {
            var scalingPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(initialLimit, 2, 32), processorCount: 4);
            var scaleTick = 0;
            for (; scaleTick < 48; scaleTick++)
            {
                var done = scaleTick % 8 == 7 ? 8 : 0;
                var d = scalingPolicy.OnSample(new AdaptiveSample(
                    Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                    CompletedTests: done, LimitReached: true, OwnCores: 0.6, ActiveSlots: initialLimit, LatencyRatio: 0));
                if (d.Change != AdaptiveLimitChange.None)
                {
                    break;
                }
            }
            await Assert.That(scalingPolicy.Limit).IsEqualTo(expectedRaisedLimit);

            for (var i = 0; i < 120; i++)
            {
                scaleTick++;
                var done = scaleTick % 8 == 7 ? 10 : 0; // +25% proportional burst scaling
                var d = scalingPolicy.OnSample(new AdaptiveSample(
                    Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                    CompletedTests: done, CurrentEpochCompletions: done,
                    LimitReached: true, OwnCores: 0.6, ActiveSlots: expectedRaisedLimit, LatencyRatio: 0));
                await Assert.That(d.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
                if (!scalingPolicy.IsBusy)
                {
                    break;
                }
            }
            await Assert.That(scalingPolicy.IsBusy).IsFalse();
            await Assert.That(scalingPolicy.Limit).IsEqualTo(expectedRaisedLimit);
        }
    }

    [Test]
    public async Task Shared_Budget_PartOutgrown_Still_Respects_Gc_Headroom_Guard()
    {
        // Regression for CodeRabbit #7: after a shared-budget rebase below Initial, a queued window
        // with high GC pause overhead (>= 15%) must NOT bypass the GC guard via PartOutgrown.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        policy.Rebase(Tick, limit: 4);
        await Assert.That(policy.Limit).IsEqualTo(4);

        var decision = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.35,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 4,
            GcPauseRatio: 0.28,
            BudgetMembers: 2,
            ProcessShareCountsChildProcesses: true), 32);

        await Assert.That(decision.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(4);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.GcPressure);

        // Regression for CodeRabbit PRRT_kwDOLJDcx87DLHYg: when BOTH CPUs are busy (85%) AND GC
        // pause overhead is high (28%), below-start busy-CPU recovery trials must ALSO be blocked
        // (and report CpuBusy rather than starting a trial under GC pressure).
        var busyGcPolicy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);
        busyGcPolicy.Rebase(Tick, limit: 4);
        await Assert.That(busyGcPolicy.Limit).IsEqualTo(4);

        var busyGcDecision = Step(busyGcPolicy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.85,
            ProcessCpuUtilization: 0.60,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 2.4,
            ActiveSlots: 4,
            GcPauseRatio: 0.28,
            BudgetMembers: 2,
            ProcessShareCountsChildProcesses: true), 40);

        await Assert.That(busyGcDecision.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(busyGcPolicy.Limit).IsEqualTo(4);
        await Assert.That(busyGcPolicy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.CpuBusy);
    }

    [Test]
    public async Task Telemetry_Isolates_Limiter_Baselines_Skips_Frozen_Cold_Methods_And_Ignores_Reverted_Epoch_Rows()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // 1) Reverted-epoch row must not train restored session baseline (#4).
        telemetry.AdvanceSessionEpoch(1);
        for (var i = 0; i < 4; i++)
        {
            telemetry.RecordCompletion($"s-{i}", "SessionClass", 100 * ms, 0, false, false, sessionEpoch: 1, methodKey: "SessionClass.Work");
        }
        telemetry.DrainSample();

        // Simulate probe raise (epoch 2, frozen) followed by rollback (epoch 3, unfrozen), then a
        // late inflated row from reverted epoch 2 finishes after rollback.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.AdvanceSessionEpoch(2);
        telemetry.AdvanceSessionEpoch(3);
        telemetry.SetSessionLatencyBaselineFrozen(false);
        for (var i = 0; i < 10; i++)
        {
            telemetry.RecordCompletion($"late-{i}", "SessionClass", 300 * ms, 0, false, false, sessionEpoch: 2, methodKey: "SessionClass.Work");
        }
        telemetry.DrainSample();

        // Next current-epoch (3) row at 150ms must still measure ~1.5x against the untouched 100ms baseline.
        telemetry.RecordCompletion("cur-1", "SessionClass", 150 * ms, 0, false, false, sessionEpoch: 3, methodKey: "SessionClass.Work");
        var afterRollback = telemetry.DrainSample();
        await Assert.That(afterRollback.LatencyRatio).IsGreaterThan(1.40);

        // 2) Frozen cold method must not seed a baseline entry while frozen (#11): once unfrozen,
        // its first 2 rows establish a clean baseline (ratio 0) rather than comparing against frozen rows.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        for (var i = 0; i < 5; i++)
        {
            telemetry.RecordCompletion($"cold-{i}", "ColdClass", 500 * ms, 0, false, false, sessionEpoch: 3, methodKey: "ColdClass.New");
        }
        var whileFrozen = telemetry.DrainSample();
        await Assert.That(whileFrozen.LatencyRatio).IsEqualTo(0);

        telemetry.SetSessionLatencyBaselineFrozen(false);
        telemetry.RecordCompletion("cold-seed-1", "ColdClass", 100 * ms, 0, false, false, sessionEpoch: 3, methodKey: "ColdClass.New");
        telemetry.RecordCompletion("cold-seed-2", "ColdClass", 100 * ms, 0, false, false, sessionEpoch: 3, methodKey: "ColdClass.New");
        var seeded = telemetry.DrainSample();
        await Assert.That(seeded.LatencyRatio).IsEqualTo(0);
        telemetry.RecordCompletion("cold-real", "ColdClass", 100 * ms, 0, false, false, sessionEpoch: 3, methodKey: "ColdClass.New");
        var realRatio = telemetry.DrainSample();
        await Assert.That(realRatio.LatencyRatio).IsBetween(0.95, 1.05);

        // 3) Limiter A and Limiter B sharing one methodKey keep isolated baselines (#10).
        var limiterA = typeof(HealthyAdaptiveLimit);
        var limiterB = typeof(OtherNamespaceLimitWrapper.DummyLimit);
        for (var i = 0; i < 4; i++)
        {
            telemetry.RecordCompletion($"a-warm-{i}", "SharedClass", 100 * ms, 0, false, false, limiterType: limiterA, methodKey: "SharedClass.Row");
            telemetry.RecordCompletion($"b-warm-{i}", "SharedClass", 100 * ms, 0, false, false, limiterType: limiterB, methodKey: "SharedClass.Row");
        }
        telemetry.DrainLimiterSample(limiterA);
        telemetry.DrainLimiterSample(limiterB);

        telemetry.SetLimiterLatencyBaselineFrozen(limiterA, true);
        // 10 inflated 150ms rows in limiter B must NOT shift limiter A's baseline.
        for (var i = 0; i < 10; i++)
        {
            telemetry.RecordCompletion($"b-inf-{i}", "SharedClass", 150 * ms, 0, false, false, limiterType: limiterB, methodKey: "SharedClass.Row");
        }
        telemetry.RecordCompletion("a-probe", "SharedClass", 150 * ms, 0, false, false, limiterType: limiterA, methodKey: "SharedClass.Row");
        var sampleA = telemetry.DrainLimiterSample(limiterA);
        await Assert.That(sampleA.LatencyRatio).IsGreaterThan(1.40);
    }

    [Test]
    public async Task Below_Start_Recovery_Still_Respects_Hook_Wait_Guard_When_Cpu_Is_Idle()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Trigger memory pressure lowering 8 -> 4.
        var lowered = policy.OnSample(new AdaptiveSample(
            Tick, 0.25, 0.15, MemoryLoad: 1.05, TimeSpan.Zero,
            CompletedTests: 2, LimitReached: true, OwnCores: 0.6, ActiveSlots: 8));
        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.MemoryPressure);
        await Assert.That(lowered.Limit).IsEqualTo(4);

        // Memory recovers, CPUs are idle (25%), but tests spend 75% of slot time in [Before(Test)] hooks.
        // HookWait guard must block below-start recovery rather than raising without a trial.
        var after = Step(policy, new AdaptiveSample(
            Tick, 0.25, 0.15, MemoryLoad: 0.30, TimeSpan.Zero,
            CompletedTests: 2, LimitReached: true, OwnCores: 0.6, ActiveSlots: 4, HookWaitShare: 0.75), 60);
        await Assert.That(after.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(4);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.HookWait);
    }

    [Test]
    public async Task Knee_Damping_Workload_Shift_Reset_Allows_Subsequent_Knee_And_Second_Shift_Reset()
    {
        // Verifies that clearing _kneeLimit alongside _kneeThroughput on a workload shift lets a
        // subsequent knee at the same limit record a fresh baseline so a second shift can lift it too.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Scale to 10 (initial 8 -> 10).
        for (var i = 0; i < 60 && policy.Limit < 10; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: 1.0));
        }

        // Wait for settle at 10.
        for (var i = 0; i < 20 && policy.IsBusy; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: 1.0));
        }

        var workingLimit = policy.Limit;
        await Assert.That(workingLimit).IsGreaterThan(8);

        // Trigger 2 reverts at workingLimit (establishing knee 1 at rate 2/tick = 8/s).
        var reverts = 0;
        for (var i = 0; i < 200 && reverts < 2; i++)
        {
            var latency = policy.Limit <= workingLimit ? 1.0 : 1.8;
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: latency));
            if (d.Change == AdaptiveLimitChange.ProbeReverted)
            {
                reverts++;
            }
        }
        await Assert.That(reverts).IsEqualTo(2);

        // Shift 1 (rate 2 -> 5/tick): lifts knee 1, then hits knee 2 at the same limit (2 more reverts).
        var reverts2 = 0;
        for (var i = 0; i < 600 && reverts2 < 2; i++)
        {
            var latency = policy.Limit <= workingLimit ? 1.0 : 1.8;
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 5, CurrentEpochCompletions: 5,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: latency));
            if (d.Change == AdaptiveLimitChange.ProbeReverted)
            {
                reverts2++;
            }
        }
        await Assert.That(reverts2).IsEqualTo(2);

        // Let exploration budget replenish without exceeding the 120s knee hold, then apply Shift 2.
        for (var i = 0; i < 120; i++)
        {
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 5, CurrentEpochCompletions: 5,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: 1.0));
        }

        // Shift 2 (rate 5 -> 12/tick, healthy latency 1.0): must lift knee 2 immediately and scale up
        // well within 20s (instead of waiting out the remaining 120s knee hold).
        var raisedOnSecondShift = false;
        for (var i = 0; i < 80; i++)
        {
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 12, CurrentEpochCompletions: 12,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: 1.0));
            if (d.Change is AdaptiveLimitChange.Probe or AdaptiveLimitChange.PhysicsProbe && d.Limit > workingLimit)
            {
                raisedOnSecondShift = true;
                break;
            }
        }

        await Assert.That(raisedOnSecondShift).IsTrue();
    }

    [Test]
    public async Task Physics_Probe_Does_Not_Reuse_Stale_LastThroughput_From_Prior_Limit()
    {
        // Regression for CodeRabbit #8 and #14:
        // Close a measurable window at limit 10 (2.0/s, 20 completions over 10s) with TrialsBlocked=true
        // so _lastLimit = 10 and _lastThroughput = 2.0/s. Then change limit to 12 via Rebase (which clears
        // _lastLimit = 0 while retaining _lastThroughput = 2.0/s). Before a measurable window (24 completions)
        // closes at 12, run at 4.0/s (1/tick) so a probe 12 -> 15 fires at 4s (16 completions) and stays flat:
        // - With the _lastLimit == _limit guard, baseline is ~4.125/s and flat 4.0/s REVERTS to 12.
        // - Without the guard, stale _lastThroughput = 2.0/s would falsely ACCEPT 4.0/s as a 2x gain!
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(10, 2, 32), processorCount: 4);
        // Close measurable window at limit 10: 20 completions in 10s = 2.0/s (TrialsBlocked=true).
        for (var i = 0; i < 40; i++)
        {
            var done = i % 2 == 1 ? 1 : 0;
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: done, LimitReached: true, TrialsBlocked: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
        }

        // Rebase to 12 (clears _lastLimit = 0 while retaining _lastThroughput = 2.0/s from limit 10).
        policy.Rebase(Tick, limit: 12);
        await Assert.That(policy.Limit).IsEqualTo(12);

        // Settle (_averageSlotTime = 5s = 20 ticks), then run at 4.0/s (1/tick): at 4s (16 completions < 2*12 = 24),
        // no window has closed at 12, so TryPhysicsProbe fires 12 -> 15 with _lastLimit == 0 and
        // stale _lastThroughput == 2.0/s!
        var probe = default(AdaptiveDecision);
        for (var i = 0; i < 48; i++)
        {
            probe = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: 1,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 12, LatencyRatio: 0));
            if (probe.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(probe.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(probe.Limit).IsEqualTo(15);

        // Hold flat at 4.0/s at limit 15: must REVERT to 12 (stale 2.0/s would have falsely accepted!).
        var verdict = default(AdaptiveDecision);
        for (var i = 0; i < 60; i++)
        {
            verdict = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: 1,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 15, LatencyRatio: 0));
            if (verdict.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(verdict.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(verdict.Limit).IsEqualTo(12);
    }

    [Test]
    public async Task Method_Latency_Key_Distinguishes_Overloads_Erased_Generics_And_Reflection_Generics()
    {
        static TestMetadata<AdaptiveParallelismV2Tests> MakeMetadata(
            ParameterMetadata[] parameters,
            int genericCount = 0,
            string? genericIdentity = null,
            Type[]? closedGenericArgs = null)
        {
            var classMetadata = new ClassMetadata
            {
                Type = typeof(AdaptiveParallelismV2Tests),
                TypeInfo = new ConcreteType(typeof(AdaptiveParallelismV2Tests)),
                Name = nameof(AdaptiveParallelismV2Tests),
                Namespace = typeof(AdaptiveParallelismV2Tests).Namespace ?? string.Empty,
                Assembly = new AssemblyMetadata { Name = typeof(AdaptiveParallelismV2Tests).Assembly.GetName().Name ?? string.Empty },
                Parent = null,
                Parameters = [],
                Properties = []
            };
            return new TestMetadata<AdaptiveParallelismV2Tests>
            {
                TestClassType = typeof(AdaptiveParallelismV2Tests),
                TestMethodName = "Overloaded",
                TestName = "Overloaded",
                FilePath = "Test.cs",
                LineNumber = 1,
                AttributeFactory = () => [],
                MethodTypeArgumentsIdentity = genericIdentity,
                GenericMethodTypeArguments = closedGenericArgs,
                MethodMetadata = new MethodMetadata
                {
                    Type = typeof(AdaptiveParallelismV2Tests),
                    TypeInfo = new ConcreteType(typeof(AdaptiveParallelismV2Tests)),
                    Name = "Overloaded",
                    GenericTypeCount = genericCount,
                    ReturnType = typeof(Task),
                    ReturnTypeInfo = new ConcreteType(typeof(Task)),
                    Parameters = parameters,
                    Class = classMetadata,
                },
                DataSources = [],
                ClassDataSources = [],
                PropertyDataSources = []
            };
        }

        static ParameterMetadata Param(Type runtimeType, TypeInfo typeInfo) => new(runtimeType)
        {
            Name = "p0",
            TypeInfo = typeInfo,
            ReflectionInfo = null!,
        };

        var intOverload = MakeMetadata([Param(typeof(int), new ConcreteType(typeof(int)))]);
        var stringOverload = MakeMetadata([Param(typeof(string), new ConcreteType(typeof(string)))]);
        // Source-gen generic-method identity
        var genericInt = MakeMetadata([Param(typeof(int), new ConcreteType(typeof(int)))], genericCount: 1, genericIdentity: "<System.Int32>");
        var genericString = MakeMetadata([Param(typeof(string), new ConcreteType(typeof(string)))], genericCount: 1, genericIdentity: "<System.String>");
        // Reflection-mode closed generic methods (GenericTypeCount == 0, MethodTypeArgumentsIdentity == null) (#12)
        var reflectionGenericInt = MakeMetadata([], genericCount: 0, closedGenericArgs: [typeof(int)]);
        var reflectionGenericString = MakeMetadata([], genericCount: 0, closedGenericArgs: [typeof(string)]);
        // Erased source-gen parameter types: T[] vs object both have runtime Type == typeof(object) (PRRT_kwDOLJDcx87DKdCY)
        var erasedArrayOverload = MakeMetadata([Param(typeof(object), new ArrayType(new GenericParameter(0, false, "T")))]);
        var erasedObjectOverload = MakeMetadata([Param(typeof(object), new ConcreteType(typeof(object)))]);

        var className = typeof(AdaptiveParallelismV2Tests).FullName!;
        var keyInt1 = TestRunner.GetOrCreateMethodLatencyKey(intOverload, className);
        var keyInt2 = TestRunner.GetOrCreateMethodLatencyKey(intOverload, className);
        var keyString = TestRunner.GetOrCreateMethodLatencyKey(stringOverload, className);
        var keyGenericInt = TestRunner.GetOrCreateMethodLatencyKey(genericInt, className);
        var keyGenericString = TestRunner.GetOrCreateMethodLatencyKey(genericString, className);
        var keyReflectionInt = TestRunner.GetOrCreateMethodLatencyKey(reflectionGenericInt, className);
        var keyReflectionString = TestRunner.GetOrCreateMethodLatencyKey(reflectionGenericString, className);
        var keyErasedArray = TestRunner.GetOrCreateMethodLatencyKey(erasedArrayOverload, className);
        var keyErasedObject = TestRunner.GetOrCreateMethodLatencyKey(erasedObjectOverload, className);

        await Assert.That(ReferenceEquals(keyInt1, keyInt2)).IsTrue();
        await Assert.That(keyInt1).IsNotEqualTo(keyString);
        await Assert.That(keyInt1).IsNotEqualTo(keyGenericInt);
        await Assert.That(keyGenericInt).IsNotEqualTo(keyGenericString);
        await Assert.That(keyReflectionInt).IsNotEqualTo(keyReflectionString);
        await Assert.That(keyErasedArray).IsNotEqualTo(keyErasedObject);
    }

    private sealed class FakeDbException(string sqlState, string message) : DbException(message)
    {
        public override string? SqlState => sqlState;
    }

    private sealed class FakeAssertionException(string message) : Exception(message);

    private sealed class RecordingLogger : ILogger
    {
        public List<(TUnit.Core.Logging.LogLevel Level, string Message)> Messages { get; } = [];
        public bool IsEnabled(TUnit.Core.Logging.LogLevel logLevel) => true;
        public void Log<TState>(TUnit.Core.Logging.LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add((logLevel, formatter(state, exception)));
        public ValueTask LogAsync<TState>(TUnit.Core.Logging.LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Log(logLevel, state, exception, formatter);
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task Physics_Probe_Does_Not_Fast_Abort_On_External_Container_Cpu_Spike_And_Keeps_When_Throughput_Gains()
    {
        // Reproduces Dekaf / Relayer container suites (#8003): test process uses 5% CPU while
        // co-located containers hold host CPU at 78-85% and spike to 93% during an 8 -> 10 probe.
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        var raised = default(AdaptiveDecision);
        for (var i = 0; i < 32; i++)
        {
            raised = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.80,
                ProcessCpuUtilization: 0.05,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                CurrentEpochCompletions: 1,
                LimitReached: true,
                OwnCores: 0.2,
                ActiveSlots: 8,
                LatencyRatio: 1.0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Containers spike host CPU to 93% for 2s (8 ticks) while own process remains at 5%
        // and throughput scales cleanly (+25%, steady latency). Must NOT fast-abort and must keep 10.
        for (var i = 0; i < 24; i++)
        {
            var hostCpu = i < 8 ? 0.93 : 0.82;
            var d = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: hostCpu,
                ProcessCpuUtilization: 0.06,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 2,
                CurrentEpochCompletions: 2,
                LimitReached: true,
                OwnCores: 0.24,
                ActiveSlots: 10,
                LatencyRatio: 1.04));

            await Assert.That(d.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeAborted);
            await Assert.That(d.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeAbortedForExternalCpu);
            await Assert.That(d.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
            if (!policy.IsBusy)
            {
                break;
            }
        }

        await Assert.That(policy.IsBusy).IsFalse();
        await Assert.That(policy.Limit).IsGreaterThanOrEqualTo(10);
    }

    [Test]
    public async Task Physics_Probe_Reverts_For_No_Gain_Rather_Than_Cpu_Abort_When_External_Container_Caps_Throughput()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        var raised = default(AdaptiveDecision);
        for (var i = 0; i < 32; i++)
        {
            raised = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.82,
                ProcessCpuUtilization: 0.05,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                CurrentEpochCompletions: 1,
                LimitReached: true,
                OwnCores: 0.2,
                ActiveSlots: 8,
                LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // Container stays noisy at 92% CPU while throughput stays flat at 1/tick (no gain).
        // Must judge honestly via ProbeReverted rather than fast-aborting as own CPU overload.
        var verdict = default(AdaptiveDecision);
        for (var i = 0; i < 60; i++)
        {
            verdict = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.92,
                ProcessCpuUtilization: 0.05,
                MemoryLoad: 0.35,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                CurrentEpochCompletions: 1,
                LimitReached: true,
                OwnCores: 0.2,
                ActiveSlots: 10,
                LatencyRatio: 0));
            if (verdict.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(verdict.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(verdict.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Physics_Probe_Aborts_For_External_Cpu_When_Raise_Pushes_Host_From_Idle_Into_Sustained_Saturation()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Pre-probe host CPU is 55% (plenty of headroom), own process 5%.
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.55,
            ProcessCpuUtilization: 0.05,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            CurrentEpochCompletions: 1,
            LimitReached: true,
            OwnCores: 0.2,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 20);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // After raising 8 -> 10, a co-located container jumps host CPU to 97% (+42% jump >= 15%)
        // and sustains >= 95% for 2s (8 samples). Must abort with ProbeAbortedForExternalCpu.
        var aborted = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.97,
            ProcessCpuUtilization: 0.06,
            MemoryLoad: 0.30,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 0,
            CurrentEpochCompletions: 0,
            LimitReached: true,
            OwnCores: 0.24,
            ActiveSlots: 10,
            LatencyRatio: 0), 10);

        await Assert.That(aborted.Change).IsEqualTo(AdaptiveLimitChange.ProbeAbortedForExternalCpu);
        await Assert.That(aborted.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Smooth_Idle_Io_Stream_Confirms_Moderate_Gain_Without_Burst_Guard_Penalty()
    {
        // Smooth stream of 1 completion/tick (4.0/s) at idle CPU with unique methods (LatencyRatio=0).
        // Must start the first probe after the ordinary 4s baseline and confirm a smooth +25% gain
        // (~5.0/s) in ~5s without artificial burst-guard rejection (#8003).
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        var startTicks = 0;
        var raised = default(AdaptiveDecision);
        for (; startTicks < 24; startTicks++)
        {
            raised = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.20,
                ProcessCpuUtilization: 0.12,
                MemoryLoad: 0.30,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: 1,
                CurrentEpochCompletions: 1,
                LimitReached: true,
                OwnCores: 0.48,
                ActiveSlots: 8,
                LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);
        // A shorter baseline could catch only the slow phase of a periodic stream, so a smooth
        // stream waits for the ordinary 4s (16 tick) baseline.
        await Assert.That(startTicks).IsLessThanOrEqualTo(17);

        // At limit 10, throughput rises smoothly to 5.0/s (alternating 1 and 2 completions/tick,
        // maxSampleCompletions < 3): settles 1s (4 ticks) and confirms in 5s (20 ticks) = 24 ticks.
        var verifyTicks = 0;
        var frac = 0.0;
        for (; verifyTicks < 32; verifyTicks++)
        {
            frac += 5.0 * Tick.TotalSeconds;
            var done = (long) frac;
            frac -= done;
            var d = policy.OnSample(new AdaptiveSample(
                Tick,
                CpuUtilization: 0.25,
                ProcessCpuUtilization: 0.15,
                MemoryLoad: 0.30,
                QueueDelay: TimeSpan.Zero,
                CompletedTests: done,
                CurrentEpochCompletions: done,
                LimitReached: true,
                OwnCores: 0.60,
                ActiveSlots: 10,
                LatencyRatio: 0));
            await Assert.That(d.Change).IsNotEqualTo(AdaptiveLimitChange.ProbeReverted);
            if (!policy.IsBusy)
            {
                break;
            }
        }

        await Assert.That(policy.IsBusy).IsFalse();
        await Assert.That(policy.Limit).IsEqualTo(10);
        // Confirmed in ~6s (1s settle + 5s smooth window) rather than 11s.
        await Assert.That(verifyTicks).IsLessThanOrEqualTo(28);
    }

    [Test]
    public async Task Confirmed_Knee_Ignores_Single_Heterogeneous_Window_And_Lifts_After_Three_Shifted_Windows()
    {
        // Pre-advance the exploration budget so only knee hold (_raiseHoldUntil) gates raises.
        var budget = new AdaptiveExplorationBudget();
        budget.Advance(TimeSpan.FromMinutes(10));
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            explorationBudget: budget);

        // Scale 8 -> 10 with steady latency.
        for (var i = 0; i < 60 && policy.Limit < 10; i++)
        {
            budget.Advance(Tick);
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: 1.0));
        }

        for (var i = 0; i < 20 && policy.IsBusy; i++)
        {
            budget.Advance(Tick);
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: 1.0));
        }

        var workingLimit = policy.Limit;
        await Assert.That(workingLimit).IsEqualTo(10);

        // Establish confirmed knee (4 reverts -> 40s knee hold at workingLimit = 10, baseline ~8/s).
        var reverts = 0;
        for (var i = 0; i < 600 && reverts < 4; i++)
        {
            budget.Advance(Tick);
            var latency = policy.Limit <= workingLimit ? 1.0 : 1.8;
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: policy.Limit, LatencyRatio: latency));
            if (d.Change == AdaptiveLimitChange.ProbeReverted)
            {
                reverts++;
            }
        }
        await Assert.That(reverts).IsEqualTo(4);

        // Settle back at 10 (only ~1s of the 40s knee hold elapsed).
        for (var i = 0; i < 20 && policy.IsBusy; i++)
        {
            budget.Advance(Tick);
            policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: workingLimit, LatencyRatio: 1.0));
        }

        // Feed 1 noisy fast window (5/tick = 20/s for 1s = 4 ticks -> 1 window shifted >30%)
        // followed by normal 2/tick windows: knee must NOT lift on a single noisy window!
        for (var i = 0; i < 4; i++)
        {
            budget.Advance(Tick);
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 5, CurrentEpochCompletions: 5,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: workingLimit, LatencyRatio: 1.0));
            await Assert.That(d.Change).IsEqualTo(AdaptiveLimitChange.None);
        }

        for (var i = 0; i < 20; i++)
        {
            budget.Advance(Tick);
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 2, CurrentEpochCompletions: 2,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: workingLimit, LatencyRatio: 1.0));
            await Assert.That(d.Change).IsEqualTo(AdaptiveLimitChange.None);
        }

        // Now feed 3 consecutive shifted windows (6/tick = 24/s): knee must lift well inside
        // the remaining ~33s knee hold and raise above 10!
        var raisedAfterThreeWindows = false;
        for (var i = 0; i < 40; i++)
        {
            budget.Advance(Tick);
            var d = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 6, CurrentEpochCompletions: 6,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: workingLimit, LatencyRatio: 1.0));
            if (d.Change is AdaptiveLimitChange.Probe or AdaptiveLimitChange.PhysicsProbe && d.Limit > workingLimit)
            {
                raisedAfterThreeWindows = true;
                break;
            }
        }

        await Assert.That(raisedAfterThreeWindows).IsTrue();
    }

    [Test]
    public async Task Heavy_Gc_Contention_Steps_Directly_To_Processor_Count()
    {
        // Roslyn generator suite shape: 4 cores, Initial=8, heavy GC pause overhead (28%)
        // while oversubscribed. Should step directly 8 -> 4 instead of crawling 8 -> 6 -> 4 (#8003).
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        var lowered = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.90,
            ProcessCpuUtilization: 0.85,
            MemoryLoad: 0.60,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 4,
            LimitReached: true,
            OwnCores: 3.4,
            ActiveSlots: 8,
            GcPauseRatio: 0.28), 20);

        await Assert.That(lowered.Change).IsEqualTo(AdaptiveLimitChange.GcContention);
        await Assert.That(lowered.Limit).IsEqualTo(4);
    }

    [Test]
    public async Task Multi_Core_Tests_Can_Trial_Lower_Below_Processor_Count_While_Single_Threaded_Stay_Floored()
    {
        // Single-threaded tests at ProcessorCount (4 slots, 3.6 cores = 0.9/slot): stay floored at 4.
        var singleThreaded = new AdaptiveParallelismPolicy(
            new ParallelismLimits(4, 2, 16),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        var stDecision = Step(singleThreaded, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.95,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 2,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 3.6,
            ActiveSlots: 4), 40);

        await Assert.That(singleThreaded.CanLowerForCpu).IsFalse();
        await Assert.That(stDecision.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(singleThreaded.Limit).IsEqualTo(4);

        // Multi-core child-process tests (e.g. Playwright browsers or dotnet build): 4 slots burning
        // 6.0 cores across host (= 1.5 cores/slot >= 1.15) can trial below ProcessorCount (4 -> 2).
        var multiCore = new AdaptiveParallelismPolicy(
            new ParallelismLimits(4, 2, 16),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        var mcDecision = Step(multiCore, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.98,
            ProcessCpuUtilization: 0.95,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(150),
            CompletedTests: 2,
            LimitReached: true,
            CpuStalled: true,
            OwnCores: 6.0,
            ActiveSlots: 4), 40);

        await Assert.That(mcDecision.Change).IsEqualTo(AdaptiveLimitChange.CpuSaturation);
        await Assert.That(mcDecision.Limit).IsEqualTo(2);
    }

    [Test]
    public async Task Memory_Stall_Is_Gated_On_Memory_Utilization_To_Prevent_False_Halving()
    {
        // Relayer GooglePubSub scenario (#8003): 64% RAM with brief Linux PSI page-cache reclaim
        // must NOT trigger memory pressure halving.
        var at64 = new MachineLoad(0.5, MemoryUsed: 0.64, CpuStalled: false, MemoryStalled: true);
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at64, consecutiveStalledSamples: 2)).IsFalse();
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at64, consecutiveStalledSamples: 10)).IsFalse();

        // At 74% RAM: ignore brief 2-sample reclaim, trigger only after 8 sustained samples (2s).
        var at74 = new MachineLoad(0.5, MemoryUsed: 0.74, CpuStalled: false, MemoryStalled: true);
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at74, consecutiveStalledSamples: 2)).IsFalse();
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at74, consecutiveStalledSamples: 7)).IsFalse();
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at74, consecutiveStalledSamples: 8)).IsTrue();

        // At 82% RAM: fast 2-sample trigger protects against OOM/thrashing.
        var at82 = new MachineLoad(0.5, MemoryUsed: 0.82, CpuStalled: false, MemoryStalled: true);
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at82, consecutiveStalledSamples: 1)).IsFalse();
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(at82, consecutiveStalledSamples: 2)).IsTrue();

        // When MemoryUsed is unavailable (null): fall back to 2-sample trigger.
        var unknownMemory = new MachineLoad(0.5, MemoryUsed: null, CpuStalled: false, MemoryStalled: true);
        await Assert.That(AdaptiveParallelismController.IsMemoryPressureStall(unknownMemory, consecutiveStalledSamples: 2)).IsTrue();
    }

    [Test]
    public async Task Telemetry_Reports_Hook_Latency_For_Unique_Methods_As_Reject_Only_Evidence()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // Unique test methods sharing a [Before(Test)] hook in one class:
        // the first 2 unique methods seed the class hook baseline (~20ms).
        telemetry.RecordCompletion("t1", "DbFixtureClass", 80 * ms, 20 * ms, false, false, methodKey: "DbFixtureClass.UniqueTest1");
        telemetry.RecordCompletion("t2", "DbFixtureClass", 150 * ms, 20 * ms, false, false, methodKey: "DbFixtureClass.UniqueTest2");
        telemetry.DrainSample();

        // During a frozen raise probe, a 3rd unique test method sees its hook wait inflate 2.5x (50ms).
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.RecordCompletion("t3", "DbFixtureClass", 120 * ms, 50 * ms, false, false, methodKey: "DbFixtureClass.UniqueTest3");
        var inflated = telemetry.DrainSample();

        // A steady hook covers only part of the test, so it must not read as whole-test latency.
        telemetry.RecordCompletion("t4", "DbFixtureClass", 300 * ms, 20 * ms, false, false, methodKey: "DbFixtureClass.UniqueTest4");
        var steadyHook = telemetry.DrainSample();
        telemetry.SetSessionLatencyBaselineFrozen(false);

        await Assert.That(inflated.LatencyRatioSamples).IsEqualTo(0);
        await Assert.That(inflated.RejectOnlyLatencyRatioSamples).IsEqualTo(1);
        await Assert.That(inflated.RejectOnlyLatencyRatio).IsGreaterThanOrEqualTo(2.4);
        await Assert.That(steadyHook.LatencyRatio).IsEqualTo(0);
        await Assert.That(steadyHook.RejectOnlyLatencyRatio).IsBetween(0.9, 1.1);
    }

    [Test]
    public async Task Telemetry_Calibrates_Saved_Profile_Durations_Against_The_Current_Run()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;
        var profile = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < 12; i++)
        {
            profile[$"Profiled{i}"] = 100;
        }

        telemetry.SeedProfileBaselines(profile);

        // The saved run was twice as fast as this machine. Uncalibrated, these healthy rows would
        // read as 2x inflation and block probing; until calibrated they report nothing.
        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"Profiled{i}", "ProfiledClass", 200 * ms, 0, false, false, methodKey: $"ProfiledClass.Profiled{i}");
        }

        var calibrating = telemetry.DrainSample();
        await Assert.That(calibrating.LatencyRatioSamples).IsEqualTo(0);
        await Assert.That(calibrating.RejectOnlyLatencyRatio).IsBetween(0.9, 1.1);

        // During a probe, a healthy current-speed row reads ~1.0 and a doubled row ~2.0.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.RecordCompletion("Profiled8", "ProfiledClass", 200 * ms, 0, false, false, methodKey: "ProfiledClass.Profiled8");
        var healthy = telemetry.DrainSample();
        telemetry.RecordCompletion("Profiled9", "ProfiledClass", 400 * ms, 0, false, false, methodKey: "ProfiledClass.Profiled9");
        var queued = telemetry.DrainSample();
        telemetry.SetSessionLatencyBaselineFrozen(false);

        await Assert.That(healthy.LatencyRatioSamples).IsEqualTo(0);
        await Assert.That(healthy.RejectOnlyLatencyRatio).IsBetween(0.9, 1.1);
        await Assert.That(queued.RejectOnlyLatencyRatio).IsBetween(1.9, 2.1);
    }

    [Test]
    public async Task Telemetry_Reports_Hook_Inflation_Even_When_Whole_Test_Latency_Is_Measured()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;

        // An established method: 200ms slots with a 20ms shared setup hook.
        for (var i = 0; i < 4; i++)
        {
            telemetry.RecordCompletion($"r{i}", "HookedClass", 200 * ms, 20 * ms, false, false, methodKey: "HookedClass.Rows");
        }

        telemetry.DrainSample();

        // During a probe the slot grows only 10% but the hook doubles.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.RecordCompletion("r-probe", "HookedClass", 220 * ms, 40 * ms, false, false, methodKey: "HookedClass.Rows");
        var sample = telemetry.DrainSample();
        telemetry.SetSessionLatencyBaselineFrozen(false);

        await Assert.That(sample.LatencyRatio).IsBetween(1.05, 1.15);
        await Assert.That(sample.RejectOnlyLatencyRatio).IsBetween(1.9, 2.1);
    }

    [Test]
    public async Task Telemetry_Calibrates_Saved_Profile_On_Unclamped_Ratios()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;
        var profile = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < 10; i++)
        {
            profile[$"Slow{i}"] = 100;
        }

        telemetry.SeedProfileBaselines(profile);

        // This machine is 4x slower than the saved run.
        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"Slow{i}", "SlowClass", 400 * ms, 0, false, false, methodKey: $"SlowClass.Slow{i}");
        }

        telemetry.DrainSample();

        // A probe that doubles the test to 800ms must still read as 2x, not be capped to 1x.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.RecordCompletion("Slow8", "SlowClass", 800 * ms, 0, false, false, methodKey: "SlowClass.Slow8");
        var queued = telemetry.DrainSample();
        telemetry.SetSessionLatencyBaselineFrozen(false);

        await Assert.That(queued.RejectOnlyLatencyRatio).IsBetween(1.9, 2.1);
    }

    [Test]
    public async Task Telemetry_Limiter_Probe_Rows_Do_Not_Train_Saved_Profile_Calibration()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;
        var limiter = typeof(HealthyAdaptiveLimit);
        var profile = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < 40; i++)
        {
            profile[$"Limited{i}"] = 100;
        }

        telemetry.SeedProfileBaselines(profile);

        // Calibrate at the saved speed outside any probe.
        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"Limited{i}", "LimitedClass", 100 * ms, 0, false, false, limiterType: limiter, methodKey: $"LimitedClass.Limited{i}");
        }

        telemetry.DrainSample();
        telemetry.DrainLimiterSample(limiter);

        // A limiter-only probe slows twenty distinct rows to 150ms. The session is not probing,
        // but neither reference may drift toward the probe's rows.
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, true);
        for (var i = 8; i < 28; i++)
        {
            telemetry.RecordCompletion($"Limited{i}", "LimitedClass", 150 * ms, 0, false, false, limiterType: limiter, methodKey: $"LimitedClass.Limited{i}");
        }

        var limiterSample = telemetry.DrainLimiterSample(limiter);
        var sessionSample = telemetry.DrainSample();
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, false);

        await Assert.That(limiterSample.RejectOnlyLatencyRatioSamples).IsEqualTo(20);
        await Assert.That(limiterSample.RejectOnlyLatencyRatio).IsBetween(1.45, 1.55);
        await Assert.That(sessionSample.RejectOnlyLatencyRatio).IsBetween(1.45, 1.55);
    }

    [Test]
    public async Task Telemetry_Session_Probe_Rows_Do_Not_Train_Limiter_Profile_Calibration()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;
        var limiter = typeof(HealthyAdaptiveLimit);
        var profile = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < 40; i++)
        {
            profile[$"Shared{i}"] = 100;
        }

        telemetry.SeedProfileBaselines(profile);

        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"Shared{i}", "SharedClass", 100 * ms, 0, false, false, limiterType: limiter, sessionEpoch: 0, methodKey: $"SharedClass.Shared{i}");
        }

        telemetry.DrainSample();
        telemetry.DrainLimiterSample(limiter);

        // A session-wide probe slows twenty distinct limiter rows to 150ms, then is reverted.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        for (var i = 8; i < 28; i++)
        {
            telemetry.RecordCompletion($"Shared{i}", "SharedClass", 150 * ms, 0, false, false, limiterType: limiter, sessionEpoch: 0, methodKey: $"SharedClass.Shared{i}");
        }

        telemetry.AdvanceSessionEpoch(1);
        telemetry.SetSessionLatencyBaselineFrozen(false);

        // Late rows from the reverted epoch must not train the limiter reference either.
        for (var i = 28; i < 34; i++)
        {
            telemetry.RecordCompletion($"Shared{i}", "SharedClass", 150 * ms, 0, false, false, limiterType: limiter, sessionEpoch: 0, methodKey: $"SharedClass.Shared{i}");
        }

        telemetry.DrainSample();
        telemetry.DrainLimiterSample(limiter);

        // A later limiter probe still sees a 150ms row as 1.5x.
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, true);
        telemetry.RecordCompletion("Shared34", "SharedClass", 150 * ms, 0, false, false, limiterType: limiter, sessionEpoch: 1, methodKey: "SharedClass.Shared34");
        var limiterSample = telemetry.DrainLimiterSample(limiter);
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, false);

        await Assert.That(limiterSample.RejectOnlyLatencyRatio).IsBetween(1.45, 1.55);
    }

    [Test]
    public async Task Telemetry_Probe_Rows_Do_Not_Train_The_Other_Scopes_Hook_Baseline()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;
        var limiter = typeof(HealthyAdaptiveLimit);

        // Establish a 20ms hook baseline in both scopes from unique methods.
        for (var i = 0; i < 6; i++)
        {
            telemetry.RecordCompletion($"h{i}", "HookClass", 100 * ms, 20 * ms, false, false, limiterType: limiter, sessionEpoch: 0, limiterEpoch: 0, methodKey: $"HookClass.H{i}");
        }

        telemetry.DrainSample();
        telemetry.DrainLimiterSample(limiter);

        // A session-only probe slows the hook to 30ms for twenty rows, then is reverted.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        for (var i = 6; i < 26; i++)
        {
            telemetry.RecordCompletion($"h{i}", "HookClass", 110 * ms, 30 * ms, false, false, limiterType: limiter, sessionEpoch: 0, limiterEpoch: 0, methodKey: $"HookClass.H{i}");
        }

        telemetry.AdvanceSessionEpoch(1);
        telemetry.SetSessionLatencyBaselineFrozen(false);

        // A limiter-only probe slows the hook to 30ms for twenty rows, then is reverted.
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, true);
        for (var i = 26; i < 46; i++)
        {
            telemetry.RecordCompletion($"h{i}", "HookClass", 110 * ms, 30 * ms, false, false, limiterType: limiter, sessionEpoch: 1, limiterEpoch: 0, methodKey: $"HookClass.H{i}");
        }

        telemetry.AdvanceLimiterEpoch(limiter, 1);
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, false);

        // Late rows from the reverted limiter epoch must not train the session hook baseline.
        for (var i = 46; i < 52; i++)
        {
            telemetry.RecordCompletion($"h{i}", "HookClass", 110 * ms, 30 * ms, false, false, limiterType: limiter, sessionEpoch: 1, limiterEpoch: 0, methodKey: $"HookClass.H{i}");
        }

        telemetry.DrainSample();
        telemetry.DrainLimiterSample(limiter);

        // Later probes in either scope still see a 30ms hook as 1.5x.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, true);
        telemetry.RecordCompletion("h-final", "HookClass", 110 * ms, 30 * ms, false, false, limiterType: limiter, sessionEpoch: 1, limiterEpoch: 1, methodKey: "HookClass.HFinal");
        var session = telemetry.DrainSample();
        var limited = telemetry.DrainLimiterSample(limiter);
        telemetry.SetSessionLatencyBaselineFrozen(false);
        telemetry.SetLimiterLatencyBaselineFrozen(limiter, false);

        await Assert.That(session.RejectOnlyLatencyRatio).IsBetween(1.45, 1.55);
        await Assert.That(limited.RejectOnlyLatencyRatio).IsBetween(1.45, 1.55);
    }

    [Test]
    public async Task Telemetry_Reverted_Limiter_Epoch_Rows_Do_Not_Train_Session_Profile_Calibration()
    {
        var telemetry = new TestExecutionTelemetry { IsObserved = true };
        var ms = Stopwatch.Frequency / 1000;
        var limiter = typeof(HealthyAdaptiveLimit);
        var profile = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < 40; i++)
        {
            profile[$"Late{i}"] = 100;
        }

        telemetry.SeedProfileBaselines(profile);

        for (var i = 0; i < 8; i++)
        {
            telemetry.RecordCompletion($"Late{i}", "LateClass", 100 * ms, 0, false, false, limiterType: limiter, limiterEpoch: 0, methodKey: $"LateClass.Late{i}");
        }

        // A limiter probe is reverted; twenty slow rows from its epoch finish afterwards.
        telemetry.AdvanceLimiterEpoch(limiter, 1);
        for (var i = 8; i < 28; i++)
        {
            telemetry.RecordCompletion($"Late{i}", "LateClass", 150 * ms, 0, false, false, limiterType: limiter, limiterEpoch: 0, methodKey: $"LateClass.Late{i}");
        }

        telemetry.DrainSample();

        // A later session probe still sees a 150ms row as 1.5x.
        telemetry.SetSessionLatencyBaselineFrozen(true);
        telemetry.RecordCompletion("Late28", "LateClass", 150 * ms, 0, false, false, limiterType: limiter, limiterEpoch: 1, methodKey: "LateClass.Late28");
        var session = telemetry.DrainSample();
        telemetry.SetSessionLatencyBaselineFrozen(false);

        await Assert.That(session.RejectOnlyLatencyRatio).IsBetween(1.45, 1.55);
    }

    [Test]
    public async Task Physics_Probe_Is_Not_Confirmed_By_Steady_Reject_Only_Latency_With_Flat_Throughput()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        // Unique methods: no whole-test latency ratio, only a steady shared-hook ratio.
        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            CurrentEpochCompletions: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 8,
            RejectOnlyLatencyRatio: 1.0), 40);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);
        await Assert.That(raised.Limit).IsEqualTo(10);

        // The test bodies queue on an external service: throughput stays flat while the hook
        // ratio stays at 1.0. The raise must be put back.
        var verdict = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            CurrentEpochCompletions: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 10,
            RejectOnlyLatencyRatio: 1.0), 200);

        await Assert.That(verdict.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(verdict.Limit).IsEqualTo(8);
    }

    [Test]
    public async Task Physics_Probe_Reverts_On_Reject_Only_Latency_Inflation()
    {
        var policy = new AdaptiveParallelismPolicy(new ParallelismLimits(8, 2, 32), processorCount: 4);

        var raised = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            CurrentEpochCompletions: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 8,
            LatencyRatio: 1.0), 10);

        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);

        // Whole-test latency looks steady but the shared setup hook inflates 1.6x.
        var reverted = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            CurrentEpochCompletions: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 10,
            LatencyRatio: 1.0,
            RejectOnlyLatencyRatio: 1.6), 30);

        await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(policy.RaiseBlocker).IsEqualTo(AdaptiveRaiseBlocker.LatencyInflation);
    }

    [Test]
    public async Task Summary_Clarifies_Tried_Higher_Wait_Cpu_Scope_Downstream_Cap_And_External_Abort()
    {
        // Relayer Conformance net10 shape (#8003): moved 8 -> 10 -> 8, wait CPU 28% vs run average 80%.
        var relayerStats = new AdaptiveRunStatistics(0.80, 0.03, TimeSpan.FromSeconds(10), AdaptiveRaiseBlocker.ThroughputNotSteady)
        {
            Sampled = TimeSpan.FromSeconds(60),
            WaitedForLimit = TimeSpan.FromSeconds(25),
            CpuUtilizationWhileWaiting = 0.28,
        };

        var relayerHeadline = AdaptiveParallelismSummary.Format(8, 8, 8, 10, changes: 2, changesPutBack: 1, relayerStats);
        await Assert.That(relayerHeadline).Contains("28% busy during that wait");
        await Assert.That(relayerHeadline).Contains("it was not raised again mostly because throughput kept changing");

        // Respire Networking shape (#8003): raised 8 -> 17 (highest 26), 7 probe reverts at 28% CPU.
        var respireStats = new AdaptiveRunStatistics(0.28, 0.25, TimeSpan.Zero, AdaptiveRaiseBlocker.ThroughputNotSteady)
        {
            Sampled = TimeSpan.FromSeconds(671),
            WaitedForLimit = TimeSpan.FromSeconds(521),
            CpuUtilizationWhileWaiting = 0.28,
            ProbeReverts = 7,
        };

        var respireHeadline = AdaptiveParallelismSummary.Format(8, 17, 8, 26, changes: 17, changesPutBack: 7, respireStats);
        await Assert.That(respireHeadline).Contains("Further raises were put back with idle CPUs; the tests are probably capped by a shared or external bottleneck.");

        // ProbeAbortedForExternalCpu details formatting.
        var counts = new int[Enum.GetValues<AdaptiveLimitChange>().Length];
        counts[(int) AdaptiveLimitChange.PhysicsProbe] = 1;
        counts[(int) AdaptiveLimitChange.ProbeAbortedForExternalCpu] = 1;
        var details = AdaptiveParallelismSummary.FormatDetails(
            new Dictionary<int, TimeSpan> { [8] = TimeSpan.FromSeconds(40), [10] = TimeSpan.FromSeconds(3) },
            relayerStats,
            counts,
            finalLimit: 8);
        await Assert.That(details).Contains("1x raise put back because adding tests pushed machine or container CPUs to saturation");
    }

    [Test]
    public async Task Benign_Flat_Physics_Probe_Charges_Half_Exploration_Budget_Before_Confirmed_Knee()
    {
        var budget = new AdaptiveExplorationBudget();
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            explorationBudget: budget);

        // Build baseline and trigger first PhysicsProbe 8 -> 10 on flat unique-method stream (4/s).
        var raised = default(AdaptiveDecision);
        for (var i = 0; i < 20; i++)
        {
            budget.Advance(Tick);
            raised = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: 1,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 8, LatencyRatio: 0));
            if (raised.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(raised.Change).IsEqualTo(AdaptiveLimitChange.PhysicsProbe);

        // Stay flat at 4/s for 11s (1s settle + 10s verdict) -> benign ProbeReverted (no overload, no latency blowup).
        var reverted = default(AdaptiveDecision);
        var trialTicks = 0;
        for (; trialTicks < 60; trialTicks++)
        {
            budget.Advance(Tick);
            reverted = policy.OnSample(new AdaptiveSample(
                Tick, 0.25, 0.15, 0.30, TimeSpan.Zero,
                CompletedTests: 1, CurrentEpochCompletions: 1,
                LimitReached: true, OwnCores: 0.6, ActiveSlots: 10, LatencyRatio: 0));
            if (reverted.Change != AdaptiveLimitChange.None)
            {
                break;
            }
        }
        await Assert.That(reverted.Change).IsEqualTo(AdaptiveLimitChange.ProbeReverted);
        await Assert.That(budget.IsSpent).IsTrue();

        // With 0.5x weighting on a ~11s flat probe, ~5.5s is charged so budget unlocks by ~60s
        // elapsed (240 ticks) instead of requiring ~110s (440 ticks) at 1.0x.
        for (var i = 0; i < 240; i++)
        {
            budget.Advance(Tick);
        }
        await Assert.That(budget.IsSpent).IsFalse();
    }

    private sealed class ThrowingMessageException : Exception
    {
        public override string Message => throw new InvalidOperationException("broken Message getter");
    }

#pragma warning disable TUNITEXP001
    private sealed class HealthyAdaptiveLimit : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 1;
        public int MaximumLimit => 16;
    }
#pragma warning restore TUNITEXP001

    private static class OtherNamespaceLimitWrapper
    {
        public sealed class DummyLimit : IParallelLimit
        {
            public int Limit => 2;
        }
    }

    private sealed class FakeProcessTreeReader : IProcessTreeReader
    {
        public Dictionary<int, ProcessCpuTime> Live { get; set; } = [];
        public long Now { get; set; }
        public long? ReapedTicks { get; set; }
        public long? TotalDescendantTicks { get; set; }

        public bool TryRead(Dictionary<int, ProcessCpuTime> processes, out long now)
        {
            foreach (var entry in Live)
            {
                processes[entry.Key] = entry.Value;
            }

            now = Now;
            return true;
        }

        public long? TryReadReapedChildrenCpuTicks() => ReapedTicks;
        public long? TryReadTotalDescendantCpuTicks() => TotalDescendantTicks;
    }
}
#endif
