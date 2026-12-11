#if NET
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using TUnit.Assertions.Enums;
using TUnit.Core;
using TUnit.Core.Enums;
using TUnit.Core.Interfaces;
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
        await Assert.That(raised.Limit).IsEqualTo(12);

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
            ActiveSlots: 12,
            LatencyRatio: 1.04), 24);

        // Limit should stay at 12 (or even step up further to 24), never revert back to 8.
        await Assert.That(policy.Limit).IsGreaterThanOrEqualTo(12);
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
        await Assert.That(raised.Limit).IsEqualTo(12);

        // Downstream DB pool queues tests: latency inflates to 1.6x (> 1.0 + 0.5 * 0.65 = 1.325).
        var reverted = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.15,
            ProcessCpuUtilization: 0.10,
            MemoryLoad: 0.25,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 1,
            LimitReached: true,
            OwnCores: 0.4,
            ActiveSlots: 12,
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

        // At lower limit, test class changes so completions dip 15% (from 4 to 3.4/sample),
        // yet own cores remain pinned at 3.85 (98.7% retained) and CPU is 97% busy.
        // Physics CPU-retention should ACCEPT the lowering rather than thrashing back up!
        var after = Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.97,
            ProcessCpuUtilization: 0.95,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.FromMilliseconds(20),
            CompletedTests: 3,
            LimitReached: true,
            OwnCores: 3.85,
            ActiveSlots: lowered.Limit), 24);

        await Assert.That(after.Change).IsEqualTo(AdaptiveLimitChange.None);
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

        // Finish settling and accept lowering while CPU stays saturated.
        Step(policy, new AdaptiveSample(
            Tick,
            CpuUtilization: 0.97,
            ProcessCpuUtilization: 0.95,
            MemoryLoad: 0.40,
            QueueDelay: TimeSpan.Zero,
            CompletedTests: 4,
            LimitReached: true,
            OwnCores: 3.85,
            ActiveSlots: lowered.Limit), 20);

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
            ActiveSlots: lowered.Limit), 8);

        await Assert.That(recovered.Change).IsEqualTo(AdaptiveLimitChange.IdleRecovery);
        await Assert.That(recovered.Limit).IsGreaterThan(lowered.Limit);
    }

    [Test]
    public async Task Gc_Pause_Contention_Lowers_Limit_While_Cpus_Are_Busy()
    {
        var policy = new AdaptiveParallelismPolicy(
            new ParallelismLimits(8, 2, 32),
            processorCount: 4,
            startupLowerHold: TimeSpan.Zero);

        // High GC pause ratio (18%) with busy CPU (86%, below 95% CPU saturation threshold).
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
            GcPauseRatio: 0.18), 16);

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
            ActiveSlots: 12), 2);

        await Assert.That(spike.Change).IsEqualTo(AdaptiveLimitChange.None);
        await Assert.That(policy.Limit).IsEqualTo(12);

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
            ActiveSlots: 12), 2);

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

        await Assert.That(ioBudget).IsEqualTo(16);
        await Assert.That(cpuBudget).IsEqualTo(5);
        await Assert.That(fixedBudget).IsEqualTo(8);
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

        var normalFast = TestRunnerTests.CreateTest("normal-fast");
        var normalMed = TestRunnerTests.CreateTest("normal-med");
        var normalSlow = TestRunnerTests.CreateTest("normal-slow");
        var highShort = TestRunnerTests.CreateTest("high-short");
        highShort.Context.ExecutionPriority = Priority.High;
        var highLong = TestRunnerTests.CreateTest("high-long");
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
        var failingKeyTest = TestRunnerTests.CreateTest("key-fail");
        ((ITestParallelization) failingKeyTest.Context).AddConstraint(new NotInParallelConstraint(["SharedState"]));
        failingKeyTest.SetResult(TestState.Failed, new InvalidOperationException("race"));

        var passingKeyTest = TestRunnerTests.CreateTest("key-pass");
        ((ITestParallelization) passingKeyTest.Context).AddConstraint(new NotInParallelConstraint(["LoadThrottle"]));
        passingKeyTest.SetResult(TestState.Passed);

        var passingLimiterTest = TestRunnerTests.CreateTest("limiter-pass");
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
        await Assert.That(report).Contains("CANDIDATE [ParallelLimiter] DummyLimit: all 1 test(s) passed");
    }

    private sealed class DummyLimit : IParallelLimit
    {
        public int Limit => 2;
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
