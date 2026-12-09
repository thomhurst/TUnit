#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveLimiterTrialsTests
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    // A machine with room to spare. Each limiter adds its own tests to the reading.
    private static readonly AdaptiveSample Machine = new(
        SampleInterval,
        CpuUtilization: 0.2,
        ProcessCpuUtilization: 0.2,
        MemoryLoad: 0.3,
        QueueDelay: TimeSpan.Zero,
        CompletedTests: 0,
        LimitReached: false);

    [Test]
    public async Task A_Fixed_Limiter_Is_Not_Adaptive_And_Counts_Nothing()
    {
        var provider = new ParallelLimitLockProvider();
        var fixedLock = provider.GetLock(new FixedLimit());

        await fixedLock.EnterAsync(CancellationToken.None);
        fixedLock.Exit(testFailed: true);

        await Assert.That(fixedLock.IsAdaptive).IsFalse();
        await Assert.That(fixedLock.ReadCounts()).IsEqualTo((0L, 0L));
        await Assert.That(provider.AdaptiveLocks).IsEmpty();
    }

    [Test]
    public async Task An_Adaptive_Limiter_Starts_At_Its_Limit_And_Is_Kept_Within_Its_Bounds()
    {
        var provider = new ParallelLimitLockProvider();
        var created = 0;
        provider.AdaptiveLockCreated = () => created++;

        var adaptiveLock = provider.GetLock(new FourToSixteen());

        await Assert.That(provider.GetLock(new FourToSixteen())).IsSameReferenceAs(adaptiveLock);
        await Assert.That(created).IsEqualTo(1);
        await Assert.That(provider.AdaptiveLocks).IsEquivalentTo([adaptiveLock]);
        await Assert.That(adaptiveLock.CurrentLimit).IsEqualTo(4);
        await Assert.That(adaptiveLock.SetLimit(100)).IsEqualTo(16);
        await Assert.That(adaptiveLock.SetLimit(0)).IsEqualTo(2);
    }

    [Test]
    public async Task An_Adaptive_Limiter_Counts_Finished_And_Failed_Tests_Together()
    {
        var adaptiveLock = ParallelLimitLock.Create(new FourToSixteen());

        for (var i = 0; i < 3; i++)
        {
            await adaptiveLock.EnterAsync(CancellationToken.None);
            adaptiveLock.Exit(testFailed: i == 1);
        }

        await Assert.That(adaptiveLock.ReadCounts()).IsEqualTo((3L, 1L));
    }

    [Test]
    public async Task A_Lowest_Limit_Below_One_Counts_As_One()
    {
        var adaptiveLock = ParallelLimitLock.Create(new ZeroToFour());

        await Assert.That(adaptiveLock.Minimum).IsEqualTo(1);
        await Assert.That(adaptiveLock.SetLimit(0)).IsEqualTo(1);
    }

    [Test]
    public async Task Bounds_On_The_Wrong_Side_Of_The_Limit_Count_As_The_Limit()
    {
        var crossed = ParallelLimitLock.Create(new CrossedBounds());

        await Assert.That(crossed.Minimum).IsEqualTo(4);
        await Assert.That(crossed.Maximum).IsEqualTo(4);
        await Assert.That(crossed.IsAdaptive).IsFalse();
    }

    [Test]
    public async Task Raises_A_Limiter_Whose_Tests_Finish_Faster_With_A_Higher_Limit()
    {
        var provider = new ParallelLimitLockProvider();
        var logger = new RecordingLogger();
        var trials = new AdaptiveLimiterTrials(provider, logger);
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(16);

        trials.Stop();

        var summary = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => WithoutProcessName(x.Message)).Single();

        await Assert.That(summary).StartsWith("[ParallelLimiter] FourToSixteen: the limit went from 4 to 16 (lowest 4, highest 16, ");
        await Assert.That(summary).Contains("Tests waited for it for 1m 0s");
    }

    [Test]
    public async Task Holds_Every_Limiter_While_The_Session_Limit_Is_On_Trial()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: true, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);
        await Assert.That(trials.IsBusy).IsFalse();
    }

    [Test]
    public async Task Only_One_Limiter_Is_On_Trial_At_A_Time_And_They_Take_Turns()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var first = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));
        var second = new SimulatedLimiter(provider.GetLock(new AnotherFourToSixteen()));
        var bothAboveTheStart = false;
        var mostOnTrial = 0;

        for (var i = 0; i < 480; i++)
        {
            await first.StepAsync();
            await second.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);

            // From the start of each trial to the end of its measurement, not only the
            // update in which a limit changes.
            mostOnTrial = Math.Max(mostOnTrial, trials.BusyLimiters);
            bothAboveTheStart |= first.Lock.CurrentLimit > 4 && second.Lock.CurrentLimit > 4;
        }

        await Assert.That(mostOnTrial).IsEqualTo(1);
        await Assert.That(bothAboveTheStart).IsTrue();
    }

    [Test]
    public async Task A_Change_Of_The_Session_Limit_Abandons_A_Trial()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(6);

        trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: true);

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);

        // Nothing was learned, so the raise is tried again.
        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(6);
    }

    [Test]
    public async Task A_Test_That_Fails_During_A_Raise_Still_Caps_The_Limit_When_The_Session_Limit_Changes()
    {
        var provider = new ParallelLimitLockProvider();
        var logger = new RecordingLogger();
        var trials = new AdaptiveLimiterTrials(provider, logger);
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        // A test fails during the raise, in the same update as the session limit changes.
        await limiter.StepAsync(failOne: true);
        trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: true);

        for (var i = 0; i < 2400; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);

        trials.Stop();
        var summary = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => WithoutProcessName(x.Message)).Single();

        await Assert.That(summary).StartsWith("[ParallelLimiter] FourToSixteen: the limit moved and ended back at 4 (lowest 4, highest 6, 2 changes, 1 put back).");
        await Assert.That(summary).Contains("it was not raised mostly because tests failed after an earlier raise");
    }

    [Test]
    public async Task Stop_Can_Put_Every_Limit_Back_And_Later_Updates_Change_Nothing()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        trials.Stop(resetLimits: true);
        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);
    }

    [Test]
    public async Task Summary_Says_Where_The_Limit_Went_And_Why_It_Was_Not_Raised()
    {
        var moved = new AdaptiveLimiterSummary("Hosts", StartLimit: 4, CurrentLimit: 6, LowestLimit: 3, HighestLimit: 9, Changes: 4, ChangesPutBack: 2,
            CanBeRaised: true, DeclaredAdaptive: true, Waited: TimeSpan.FromSeconds(75), AdaptiveRaiseBlocker.TooFewTests);

        await Assert.That(AdaptiveLimiterTrials.FormatSummary(moved)).IsEqualTo(
            "[ParallelLimiter] Hosts: the limit went from 4 to 6 (lowest 3, highest 9, 4 changes, 2 put back). "
            + "Tests waited for it for 1m 15s; it was not raised mostly because too few tests finished to measure throughput.");

        var idle = new AdaptiveLimiterSummary("Hosts", 4, 4, 4, 4, Changes: 0, ChangesPutBack: 0, CanBeRaised: true, DeclaredAdaptive: true, Waited: TimeSpan.Zero);

        await Assert.That(AdaptiveLimiterTrials.FormatSummary(idle)).IsEqualTo("[ParallelLimiter] Hosts: the limit stayed at 4.");
        await Assert.That(idle.IsWorthReporting(TimeSpan.FromMinutes(5))).IsFalse();
        await Assert.That(moved.IsWorthReporting(TimeSpan.FromHours(5))).IsTrue();
    }

    [Test]
    public async Task Summary_Of_A_Declared_Limit_That_Tests_Waited_For_Says_That_It_Is_Never_Raised()
    {
        // The ModularPipelines report in #7915: an assembly-wide limit of 2 was what bound
        // the run, and the summary blamed the CPUs.
        var summary = new AdaptiveLimiterSummary("PipelineTestParallelLimit", 2, 2, 2, 2, Changes: 0, ChangesPutBack: 0,
            CanBeRaised: false, DeclaredAdaptive: false, Waited: TimeSpan.FromSeconds(150), CpuUtilizationWhileWaiting: 0.3);

        // An adaptive limiter whose highest limit is where it starts: the bound to change
        // is its own, not the limiter as a whole.
        await Assert.That(AdaptiveLimiterTrials.FormatSummary(summary with { DeclaredAdaptive = true })).IsEqualTo(
            "[ParallelLimiter] PipelineTestParallelLimit: the limit stayed at 2. "
            + "Tests waited for it for 2m 30s while the CPUs were 30% busy. "
            + "Its MaximumLimit is not above the limit it starts at, so it could not be raised: set a higher MaximumLimit to let it.");

        // Lowered by adaptive parallelism during the run: part of the wait is its own
        // doing, and the line says so before any advice about the limit as declared.
        await Assert.That(AdaptiveLimiterTrials.FormatSummary(summary with { LowestLimit = 1, Changes = 2, ChangesPutBack = 1 })).IsEqualTo(
            "[ParallelLimiter] PipelineTestParallelLimit: the limit moved and ended back at 2 (lowest 1, highest 2, 2 changes, 1 put back). "
            + "Tests waited for it for 2m 30s while the CPUs were 30% busy. "
            + "Adaptive parallelism lowered it while its tests saturated the CPUs, which is part of that wait. "
            + "Adaptive parallelism never raises a declared limit. If it is not a hard cap, a higher limit, or no limiter, may shorten the run.");

        // The advice is the same for every declared limit, so only the first line of a
        // run carries it. Each line names the test process it is from.
        await Assert.That(summary.HasAdvice).IsTrue();
        await Assert.That(AdaptiveLimiterTrials.FormatSummary(summary, processName: "Suite.Tests, net10.0", includeAdvice: false)).IsEqualTo(
            "[ParallelLimiter] PipelineTestParallelLimit (Suite.Tests, net10.0): the limit stayed at 2. "
            + "Tests waited for it for 2m 30s while the CPUs were 30% busy.");

        await Assert.That(summary.IsWorthReporting(TimeSpan.FromSeconds(159))).IsTrue();
        await Assert.That(AdaptiveLimiterTrials.FormatSummary(summary)).IsEqualTo(
            "[ParallelLimiter] PipelineTestParallelLimit: the limit stayed at 2. "
            + "Tests waited for it for 2m 30s while the CPUs were 30% busy. "
            + "Adaptive parallelism never raises a declared limit. If it is not a hard cap, a higher limit, or no limiter, may shorten the run.");
    }

    [Test]
    public async Task A_Declared_Limit_That_Tests_Waited_For_A_Little_Does_Not_Get_A_Line_On_Every_Run()
    {
        // A deliberate cap, such as one database connection: its owner can do nothing with
        // advice to raise it, so it is reported only when the wait is a share of the run
        // worth acting on.
        var cap = new AdaptiveLimiterSummary("SingleDbConnection", 1, 1, 1, 1, Changes: 0, ChangesPutBack: 0,
            CanBeRaised: false, DeclaredAdaptive: false, Waited: TimeSpan.FromSeconds(20));

        await Assert.That(cap.IsWorthReporting(TimeSpan.FromMinutes(10))).IsFalse();
        await Assert.That(cap.IsWorthReporting(TimeSpan.FromMinutes(3))).IsTrue();

        // A limit that can be raised says why it was not, whatever the share.
        await Assert.That((cap with { CanBeRaised = true }).IsWorthReporting(TimeSpan.FromMinutes(10))).IsTrue();
    }

    [Test]
    public async Task A_Declared_Limit_Is_A_Ceiling_That_Is_Never_Raised()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var logger = new RecordingLogger();
        var trials = new AdaptiveLimiterTrials(provider, logger);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimit()));

        await Assert.That(limiter.Lock.IsAdaptive).IsTrue();
        await Assert.That(limiter.Lock.Maximum).IsEqualTo(4);

        // Throughput follows the limit and the machine is idle: an adaptive limiter would go up.
        for (var i = 0; i < 480; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);

        trials.Stop();

        var summary = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => WithoutProcessName(x.Message)).Single();
        await Assert.That(summary).StartsWith("[ParallelLimiter] FixedLimit: the limit stayed at 4. Tests waited for it for 2m 0s while the CPUs were 20% busy.");
    }

    [Test]
    public async Task A_Declared_Limit_Of_One_Is_Followed_So_It_Can_Be_Named_As_What_Held_Tests_Back()
    {
        // It cannot go lower, and is never raised, but a run can spend most of its time
        // waiting for it all the same.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var logger = new RecordingLogger();
        var trials = new AdaptiveLimiterTrials(provider, logger);
        var limiter = new SimulatedLimiter(provider.GetLock(new LimitOfOne()));

        await Assert.That(limiter.Lock.IsAdaptive).IsFalse();
        await Assert.That(limiter.Lock.IsObserved).IsTrue();

        for (var i = 0; i < 40; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);

            await Assert.That(trials.FindBindingLimiter()).IsSameReferenceAs(limiter.Lock);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(1);

        trials.Stop();

        var summary = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => WithoutProcessName(x.Message)).Single();
        await Assert.That(summary).StartsWith("[ParallelLimiter] LimitOfOne: the limit stayed at 1. Tests waited for it for 10s while the CPUs were 20% busy.");
    }

    [Test]
    public async Task A_Limit_Is_Not_Lowered_Without_Pressure_However_Throughput_Looks()
    {
        // The ModularPipelines report in #7915: a limiter went from 2 to 1 on a machine that
        // was 19% busy, because a raise had been put back, and the run took a third longer.
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());

        // Something behind the limiter serves 3 tests at a time, so no raise brings anything
        // and fewer tests at once complete as many.
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen())) { Throughput = limit => Math.Min(limit, 3) * 10 };
        var lowest = 4;

        for (var i = 0; i < 2400; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
            lowest = Math.Min(lowest, limiter.Lock.CurrentLimit);
        }

        await Assert.That(lowest).IsEqualTo(4);
    }

    [Test]
    public async Task Saturated_Cpus_Lower_The_Limiter_That_Most_Running_Tests_Are_Inside()
    {
        // The Reservoir report in #7915: tests behind a limiter each start a child process,
        // those saturate the CPUs, and the session-wide limit was lowered, which changed
        // nothing for tests that the limiter already held back.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        // Four processors' worth of work, whatever the limit: fewer tests at once lose nothing.
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 40 };

        // Saturated by this process and its child processes, which use all four processors
        // however many tests run.
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 4 };
        var wasOwner = false;

        for (var i = 0; i < 480; i++)
        {
            await limiter.StepAsync();

            // Every test that runs in the session is inside the limiter.
            var owner = trials.FindPressureOwner(runningTests: limiter.Lock.HeldPlaces);
            wasOwner |= ReferenceEquals(owner, limiter.Lock);

            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false, owner);
        }

        // Below one test per processor too: each test can use several processors, so four
        // of them can saturate four as well as eight did.
        await Assert.That(wasOwner).IsTrue();
        await Assert.That(limiter.Lock.CurrentLimit).IsLessThan(4);
    }

    [Test]
    public async Task A_Limiter_At_Or_Below_The_Processor_Count_Is_Lowered_For_Its_Own_Load()
    {
        // Eight processors and a limiter of four whose tests each use several of them, such
        // as browsers. With a floor of one test per processor the limiter could never go
        // lower, and the pressure went to the session-wide limit, which relieves nothing.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 8);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimit())) { Throughput = _ => 40 };
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 8 };

        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false, trials.FindPressureOwner(runningTests: limiter.Lock.HeldPlaces));
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(3);
    }

    [Test]
    public async Task A_Limiter_That_Would_Not_Lower_Now_Does_Not_Take_The_Pressure_From_The_Session_Limit()
    {
        // The run has just started: no lowering for saturated CPUs yet, for any limit. Named
        // as the owner all the same, the limiter would keep the session-wide limit from
        // acting while it does nothing itself.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 40 };
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 4 };

        // Four seconds in: throughput is measured, and the startup hold of ten has not passed.
        for (var i = 0; i < 16; i++)
        {
            await limiter.StepAsync();
            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(trials.FindPressureOwner(runningTests: limiter.Lock.HeldPlaces)).IsNull();

        // Once it could start a lowering, the pressure is its own.
        for (var i = 0; i < 40; i++)
        {
            await limiter.StepAsync();
            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(trials.FindPressureOwner(runningTests: limiter.Lock.HeldPlaces)).IsSameReferenceAs(limiter.Lock);
    }

    [Test]
    public async Task A_Limiter_That_Appears_Late_In_The_Run_Does_Not_Wait_Out_The_Startup_Again()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 4 };

        // Twenty seconds of the run pass before the limiter's first test.
        for (var i = 0; i < 80; i++)
        {
            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 40 };

        // The limiter can measure throughput and observe sustained pressure before another startup hold would expire.
        for (var elapsed = saturated.Elapsed; elapsed < AdaptiveParallelismPolicy.StartupLowerHold && limiter.Lock.CurrentLimit == 8; elapsed += saturated.Elapsed)
        {
            await limiter.StepAsync();
            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false, trials.FindPressureOwner(runningTests: limiter.Lock.HeldPlaces));
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(6);
    }

    [Test]
    public async Task A_Limiters_Wait_Is_Counted_In_A_Sample_In_Which_The_Session_Limit_Changed()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var logger = new RecordingLogger();
        var trials = new AdaptiveLimiterTrials(provider, logger);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimit()));

        // The session-wide limit changes in every sample, so every one is discarded as a
        // measurement. The tests waited for the limiter all the same.
        for (var i = 0; i < 40; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: true);
        }

        trials.Stop();

        var summary = logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => WithoutProcessName(x.Message)).Single();
        await Assert.That(summary).StartsWith("[ParallelLimiter] FixedLimit: the limit stayed at 4. Tests waited for it for 10s");
    }

    [Test]
    public async Task A_Limiter_That_Cannot_Go_Lower_Does_Not_Take_The_Pressure_From_The_Session_Limit()
    {
        // A limiter whose lowest limit is the one it is at. As the owner of the pressure it
        // could not relieve the CPUs, and the session-wide limit, which could, would be
        // told to leave them alone.
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 8);
        var limiter = new SimulatedLimiter(provider.GetLock(new EightAtLeast())) { Throughput = _ => 40 };
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 8 };

        // Long enough for everything that only delays a lowering to have passed.
        for (var i = 0; i < 120; i++)
        {
            await limiter.StepAsync();
            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        // Eight of twelve running tests are inside it: more than the share that makes an owner.
        await Assert.That(limiter.Lock.HeldPlaces).IsEqualTo(8);
        await Assert.That(trials.FindPressureOwner(runningTests: 12)).IsNull();
    }

    [Test]
    public async Task No_Limiter_Takes_The_Pressure_While_Another_Limiter_Is_On_Trial()
    {
        // Limiter A holds most of the running tests and is ready to lower. Limiter B is
        // being raised. Only one limit changes at a time, so A cannot start its lowering:
        // named as the owner, it would take the pressure from the session-wide limit and
        // nothing would lower.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var a = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 40 };
        var b = new SimulatedLimiter(provider.GetLock(new FourToThousand()));
        var checkedWhileBusy = 0;

        for (var i = 0; i < 400; i++)
        {
            await a.StepAsync();
            await b.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);

            // Past the startup hold, so A is ready whenever its measurements are.
            if (i > 48 && trials.BusyLimiters == 1)
            {
                checkedWhileBusy++;
                await Assert.That(trials.FindPressureOwner(runningTests: a.Lock.HeldPlaces)).IsNull();
            }
        }

        // B, whose throughput follows its limit, was on trial for part of the run.
        await Assert.That(checkedWhileBusy).IsGreaterThan(0);
        await Assert.That(a.Lock.CurrentLimit).IsEqualTo(8);
    }

    [Test]
    public async Task A_Limiter_Keeps_The_Pressure_For_A_Few_Samples_In_Which_It_Is_Not_Full()
    {
        // Short tests: some samples find the limiter between one test ending and the next
        // starting. Ownership that came and went with every sample would leave neither the
        // limiter nor the session-wide limit with enough saturated samples in a row to act.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 40 };

        for (var i = 0; i < 56; i++)
        {
            await limiter.StepAsync();
            trials.Update(Machine, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(trials.FindPressureOwner(runningTests: 8)).IsSameReferenceAs(limiter.Lock);

        // One place short of full still counts as full.
        limiter.Lock.Exit(testFailed: false);
        await Assert.That(trials.FindPressureOwner(runningTests: 7)).IsSameReferenceAs(limiter.Lock);

        // Further from full, it keeps the pressure for a few samples, and then no longer.
        limiter.Lock.Exit(testFailed: false);
        limiter.Lock.Exit(testFailed: false);

        for (var i = 0; i < AdaptiveLimiterTrials.PressureOwnerHoldSamples; i++)
        {
            await Assert.That(trials.FindPressureOwner(runningTests: 5)).IsSameReferenceAs(limiter.Lock);
        }

        await Assert.That(trials.FindPressureOwner(runningTests: 5)).IsNull();
    }

    [Test]
    public async Task A_Limiter_Of_Slow_Tests_Is_Not_Lowered_On_The_Cpu_Time_Of_The_Whole_Process()
    {
        // Slow tests behind a limiter, beside tests outside it. Lowered, the limiter frees
        // session slots that the other tests take, so the process uses as much CPU time as
        // before: judged by that, the lowering would be kept every time and relieve nothing.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 0.2 };
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 4 };

        for (var i = 0; i < 480; i++)
        {
            await limiter.StepAsync();

            var owner = trials.FindPressureOwner(runningTests: limiter.Lock.HeldPlaces);

            // Never its pressure: it has no measurement of its own to judge a lowering by,
            // so the session-wide limit keeps the pressure.
            await Assert.That(owner).IsNull();

            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false, owner);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(8);
    }

    [Test]
    public async Task No_Limiter_Takes_The_Pressure_While_The_Session_Limit_Is_Being_Measured()
    {
        // No limiter starts a lowering while the session-wide limit is on trial. Named as
        // the owner all the same, it would make the session-wide limit forget the
        // saturation it has seen, and neither would act.
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight())) { Throughput = _ => 40 };
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 4 };

        // Past the startup hold, with throughput measured: ready to lower.
        for (var i = 0; i < 56; i++)
        {
            await limiter.StepAsync();
            trials.Update(saturated, sessionLimitBusy: true, sessionLimitChanged: false);
        }

        var running = limiter.Lock.HeldPlaces;

        await Assert.That(trials.FindPressureOwner(running, sessionLimitBusy: true)).IsNull();
        await Assert.That(trials.FindPressureOwner(running, sessionLimitBusy: false)).IsSameReferenceAs(limiter.Lock);
    }

    [Test]
    public async Task An_Adaptive_Limiter_With_No_Room_Between_Its_Bounds_Is_Followed_And_Stays_Pinned()
    {
        // MinimumLimit == MaximumLimit == Limit. It was not followed at all, so it had no
        // line in the summary when tests waited for it. Its bounds are the user's: the
        // limit is documented not to go below MinimumLimit, so it is never lowered.
        var pinned = ParallelLimitLock.Create(new PinnedAtFour(), fixedLimitIsCeiling: true);

        await Assert.That(pinned.IsObserved).IsTrue();
        await Assert.That(pinned.IsDeclaredAdaptive).IsTrue();
        await Assert.That(pinned.Minimum).IsEqualTo(4);
        await Assert.That(pinned.Maximum).IsEqualTo(4);
        await Assert.That(pinned.SetLimit(1)).IsEqualTo(4);

        // Without adaptive parallelism it stays exactly as declared.
        var plain = ParallelLimitLock.Create(new PinnedAtFour());

        await Assert.That(plain.IsObserved).IsFalse();
        await Assert.That(plain.Minimum).IsEqualTo(4);

        // And bounds that do leave room are the user's, with or without it.
        var ranged = ParallelLimitLock.Create(new FourToSixteen(), fixedLimitIsCeiling: true);

        await Assert.That(ranged.Minimum).IsEqualTo(2);
        await Assert.That(ranged.Maximum).IsEqualTo(16);
    }

    [Test]
    public async Task A_Limiter_That_Is_Not_Full_Does_Not_Take_The_Pressure_From_The_Session_Limit()
    {
        // A session-wide limit of 8 and a limiter that admits 16: all eight running tests
        // are inside the limiter, but only because the session-wide limit admits eight. A
        // cut of the limiter to 12 would stop none of them.
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var limiterLock = provider.GetLock(new SixteenToThirtyTwo());

        for (var i = 0; i < 8; i++)
        {
            await Assert.That(await limiterLock.TryEnterAsync(CancellationToken.None)).IsTrue();
        }

        await Assert.That(limiterLock.HeldPlaces).IsEqualTo(8);
        await Assert.That(limiterLock.IsFull).IsFalse();
        await Assert.That(trials.FindPressureOwner(runningTests: 8)).IsNull();
    }

    [Test]
    public async Task Saturated_Cpus_Do_Not_Lower_A_Limiter_That_Few_Running_Tests_Are_Inside()
    {
        var provider = new ParallelLimitLockProvider { FixedLimitsAreCeilings = true };
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger(), processorCount: 4);
        var limiter = new SimulatedLimiter(provider.GetLock(new FixedLimitOfEight()));
        var saturated = Machine with { CpuUtilization = 1.0, ProcessCpuUtilization = 1.0, QueueDelay = TimeSpan.FromSeconds(1), OwnCores = 4 };

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();

            // Eight of thirty-two: the load comes in through the session-wide limit.
            var owner = trials.FindPressureOwner(runningTests: 32);
            await Assert.That(owner).IsNull();

            trials.Update(saturated, sessionLimitBusy: false, sessionLimitChanged: false, owner);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(8);
    }

    /// <summary>
    /// Tests behind a limiter that each take 100 ms: every sample, each place in the limiter
    /// completes two and a half of them, and the limiter stays full.
    /// </summary>
    // The lines carry the test project's name and target framework, which differ by run.
    private static string WithoutProcessName(string message)
        => TestProcessName.Current is { } name ? message.Replace($" ({name})", "") : message;

    private sealed class SimulatedLimiter(ParallelLimitLock parallelLimitLock)
    {
        private double _partialTests;
        private int _held;
        private bool _queued;

        public ParallelLimitLock Lock { get; } = parallelLimitLock;

        // Tests completed per second at a limit.
        public Func<int, double> Throughput { get; set; } = limit => limit * 10;

        public async Task StepAsync(bool failOne = false)
        {
            if (!_queued)
            {
                // More tests are queued behind the limiter than it admits, for the whole run.
                _queued = true;
                Lock.AddBacklog(1_000_000);
            }

            _partialTests += Throughput(Lock.CurrentLimit) * SampleInterval.TotalSeconds;

            for (; _partialTests >= 1; _partialTests--)
            {
                if (_held == 0)
                {
                    await EnterAsync();
                }

                _held--;
                Lock.Exit(testFailed: failOne);
                failOne = false;
            }

            // Fill it again, so the limit is what holds the next tests back.
            while (await EnterAsync())
            {
            }
        }

        private async Task<bool> EnterAsync()
        {
            if (!await Lock.TryEnterAsync(CancellationToken.None))
            {
                return false;
            }

            _held++;
            return true;
        }
    }

    private sealed class FixedLimit : IParallelLimit
    {
        public int Limit => 4;
    }

    private sealed class FixedLimitOfEight : IParallelLimit
    {
        public int Limit => 8;
    }

    private sealed class LimitOfOne : IParallelLimit
    {
        public int Limit => 1;
    }

    private sealed class FourToSixteen : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 2;
        public int MaximumLimit => 16;
    }

    private sealed class FourToThousand : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 2;
        public int MaximumLimit => 1000;
    }

    private sealed class PinnedAtFour : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 4;
        public int MaximumLimit => 4;
    }

    private sealed class EightAtLeast : IAdaptiveParallelLimit
    {
        public int Limit => 8;
        public int MinimumLimit => 8;
        public int MaximumLimit => 16;
    }

    private sealed class SixteenToThirtyTwo : IAdaptiveParallelLimit
    {
        public int Limit => 16;
        public int MinimumLimit => 1;
        public int MaximumLimit => 32;
    }

    private sealed class AnotherFourToSixteen : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 2;
        public int MaximumLimit => 16;
    }

    private sealed class ZeroToFour : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 0;
        public int MaximumLimit => 4;
    }

    private sealed class CrossedBounds : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 9;
        public int MaximumLimit => 1;
    }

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
