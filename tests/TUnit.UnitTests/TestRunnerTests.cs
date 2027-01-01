using TUnit.Core;
using TUnit.Core.Tracking;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using static TUnit.UnitTests.SchedulingTestSupport;

namespace TUnit.UnitTests;

/// <summary>
/// Running one test, and releasing tests that never start. How tests are ordered and which
/// run together is covered by <see cref="TestDispatcherTests"/>.
/// </summary>
public class TestRunnerTests
{
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    [Test]
    public async Task ExecuteTestAsync_RunsTheTestOnce()
    {
        var runner = CreateRunner(out var coordinator);
        var test = CreateTest("once");

        await runner.ExecuteTestAsync(test, CancellationToken.None);
        await runner.ExecuteTestAsync(test, CancellationToken.None);

        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(1);
        await Assert.That(test.State).IsEqualTo(TestState.Passed);
    }

    // The dispatcher can start a test just before the run is cancelled: it must not begin, so
    // the scheduler reports it with the tests the run left unstarted (#7119).
    [Test]
    public async Task ExecuteTestAsync_WithCancelledToken_DoesNotStartTheTest()
    {
        var runner = CreateRunner(out var coordinator);
        var test = CreateTest("cancelled-before-start");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await runner.ExecuteTestAsync(test, cancellation.Token);

        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(0);
        await Assert.That(test.HasStartedExecution).IsFalse();
        await Assert.That(test.State).IsEqualTo(TestState.NotStarted);
    }

    [Test]
    public async Task DetectCircularDependencies_WithCancelledToken_Throws()
    {
        var detector = new CircularDependencyDetector();
        var test = CreateTest("test");
        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        await Assert.That(() => detector.DetectCircularDependencies([test], cancellationTokenSource.Token))
            .ThrowsExactly<OperationCanceledException>();
    }

    [Test]
    public async Task CancellationBeforeExecution_ReleasesOnlyThisTestsArgumentsBeforeRegistrationCleanup()
    {
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var runner = CreateRunner(out var coordinator, objectTracker: tracker);
        var privateArgument = new DisposableArgument();
        var sharedArgument = new DisposableArgument();
        var first = RegisterTest("first", privateArgument, sharedArgument);
        var second = RegisterTest("second", sharedArgument);
        try
        {
            var countsAtCleanup = (-1, -1);
            new TestRegisteredContext(first.Context).RegisterCleanup(() =>
            {
                countsAtCleanup = (privateArgument.DisposeCount, sharedArgument.DisposeCount);
                return default;
            });

            // A cancelled run releases each test that never started (TestScheduler), at most once.
            await runner.CleanupUnstartedTestAsync(first);
            await runner.CleanupUnstartedTestAsync(first);

            await Assert.That(coordinator.GetCallCount(first)).IsEqualTo(0);
            await Assert.That(countsAtCleanup).IsEqualTo((1, 0));
            await Assert.That(sharedArgument.DisposeCount).IsEqualTo(0);

            await runner.CleanupUnstartedTestAsync(second);
            await Assert.That(privateArgument.DisposeCount).IsEqualTo(1);
            await Assert.That(sharedArgument.DisposeCount).IsEqualTo(1);
        }
        finally
        {
            await tracker.DisposeAndClearStaticTrackingAsync();
            first.Context.RemoveFromRegistry();
            second.Context.RemoveFromRegistry();
        }

        AbstractExecutableTest RegisterTest(string id, params object[] arguments)
        {
            var test = CreateTest(id);
            test.Context.TestDetails = new TestDetails([])
            {
                TestId = id,
                TestName = id,
                ClassType = typeof(TestRunnerTests),
                ClassInstance = this,
                MethodName = id,
                MethodMetadata = test.Metadata.MethodMetadata,
                ReturnType = typeof(void),
                TestClassArguments = [],
                TestMethodArguments = arguments,
                AttributesByType = new Dictionary<Type, IReadOnlyList<Attribute>>()
            };
            tracker.TrackObjects(test.Context);
            return test;
        }
    }

    [Test]
    public async Task UnstartedCleanupAndCoordinatorCannotBothOwnTheTest()
    {
        var runner = CreateRunner(out var coordinator);
        var cleaned = CreateTest("cleanup-first");
        var started = CreateTest("execution-first");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runningCleanupCount = 0;
        cleaned.Context.RegisterCleanup(() =>
        {
            cleanupEntered.SetResult();
            return new ValueTask(release.Task);
        });
        started.Context.RegisterCleanup(() =>
        {
            runningCleanupCount++;
            return default;
        });
        coordinator.SetExecutionTask(started, release.Task);
        var cleanup = runner.CleanupUnstartedTestAsync(cleaned).AsTask();
        var execution = runner.ExecuteTestAsync(started, CancellationToken.None).AsTask();
        try
        {
            await cleanupEntered.Task.WaitAsync(TimeSpan.FromMinutes(1));
            await Assert.That(coordinator.GetCallCount(started)).IsEqualTo(1);
            await runner.CleanupUnstartedTestAsync(started);
            await runner.ExecuteTestAsync(cleaned, CancellationToken.None);
            await Assert.That(runningCleanupCount).IsEqualTo(0);
            await Assert.That(coordinator.GetCallCount(cleaned)).IsEqualTo(0);
        }
        finally
        {
            release.SetResult();
            await Task.WhenAll(cleanup, execution);
            cleaned.Context.RemoveFromRegistry();
            started.Context.RemoveFromRegistry();
        }
    }

    [Test]
    public async Task RaisingLimiterCapacityAdmitsAWaiterWhileCancelledFixtureIsStillRunning()
    {
        var cleanup = new DispatchedFixtureCleanup();
        var owner = CreateTest("detached");
        var limit = new ResizableLimitOfThree();
        owner.Context.ParallelLimiter = limit;
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, release.Task);

        var limiter = ParallelLimitLock.Create(limit, fixedLimitIsCeiling: true);
        limiter.SetLimit(2);
        var resource = new LimiterResource(limiter);
        var running = new SchedulerNode(CreateTest("running"));
        var waiting = new SchedulerNode(CreateTest("waiting"));
        var taken = false;
        try
        {
            await Assert.That(resource.IsFreeFor(running)).IsTrue();
            taken = resource.TryTake(running);
            await Assert.That(taken).IsTrue();
            await Assert.That(resource.IsFreeFor(waiting)).IsFalse();
            limiter.SetLimit(3);
            await Assert.That(resource.IsFreeFor(waiting)).IsTrue();
        }
        finally
        {
            cleanup.End(owner);
            release.TrySetResult();
            if (taken)
            {
                resource.Release(running);
            }
        }
    }

    // Each request in a process has its own limiter, but a cancelled fixture occupies a place of
    // every request's: together they stay within the limit. And the decision is made again when
    // the place is taken, so a limit lowered after the check is kept too.
    [Test]
    public async Task LimiterPlacesBesideACancelledFixture_AreCountedAcrossRequests_WhenTaken()
    {
        var cleanup = new DispatchedFixtureCleanup();
        var limit = new SharedLimitOfThree();
        var owner = CreateTest("detached-shared");
        owner.Context.ParallelLimiter = limit;
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, release.Task);

        var first = new LimiterResource(ParallelLimitLock.Create(limit, fixedLimitIsCeiling: true));
        var secondLimiter = ParallelLimitLock.Create(limit, fixedLimitIsCeiling: true);
        var second = new LimiterResource(secondLimiter);
        var held = new List<(LimiterResource Resource, SchedulerNode Node)>();
        try
        {
            var a = new SchedulerNode(CreateTest("first-request-a"));
            await Assert.That(first.TryTake(a)).IsTrue();
            held.Add((first, a));

            // One place held, one occupied, one free: the other request may take it, but not
            // once its limit has come down after it looked.
            var b = new SchedulerNode(CreateTest("second-request-b"));
            await Assert.That(second.IsFreeFor(b)).IsTrue();
            secondLimiter.SetLimit(2);
            await Assert.That(second.TryTake(b)).IsFalse();
            secondLimiter.SetLimit(3);
            await Assert.That(second.TryTake(b)).IsTrue();
            held.Add((second, b));

            // Every place is held or occupied now, although neither request's limiter is full.
            var c = new SchedulerNode(CreateTest("first-request-c"));
            await Assert.That(first.IsFreeFor(c)).IsFalse();
            await Assert.That(first.TryTake(c)).IsFalse();

            second.Release(b);
            held.Remove((second, b));
            await Assert.That(first.TryTake(c)).IsTrue();
            held.Add((first, c));
        }
        finally
        {
            foreach (var (resource, node) in held)
            {
                resource.Release(node);
            }

            cleanup.End(owner);
            release.TrySetResult();
        }
    }

    // A place taken while cancelled fixtures occupy every other one only lets the test report a
    // skip. Given back because the test did not start after all (its session slot was refused),
    // it takes that skip reason back, and only that one.
    [Test]
    [Arguments(null)]
    [Arguments("skipped for its own reason")]
    public async Task LimiterPlaceGivenBack_TakesBackOnlyTheSkipReasonItGave(string? ownReason)
    {
        var cleanup = new DispatchedFixtureCleanup();
        var limit = new OccupiedLimitOfOne();
        var owner = CreateTest("detached-" + (ownReason is null ? "without-reason" : "with-reason"));
        owner.Context.ParallelLimiter = limit;
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, release.Task);

        var resource = new LimiterResource(ParallelLimitLock.Create(limit));
        var node = new SchedulerNode(CreateTest("given-back"));
        node.Test.Context.SkipReason = ownReason;
        try
        {
            await Assert.That(resource.TryTake(node)).IsTrue();
            await Assert.That(node.Test.Context.SkipReason).IsEqualTo(ownReason ?? "Cancelled fixtures still occupy every slot of this parallel limiter.");

            resource.Untake(node);
            await Assert.That(node.Test.Context.SkipReason).IsEqualTo(ownReason);
        }
        finally
        {
            cleanup.End(owner);
            release.TrySetResult();
        }
    }

    [Test]
    public async Task CancelledFixtureJoinsAssemblyHookBeforeItsCancellationCallbackRuns()
    {
        var tracker = new AfterHookPairTracker();
        using var cancellation = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        tracker.RegisterAfterAssemblyHook(typeof(TestRunnerTests).Assembly, cancellation.Token, async _ =>
        {
            Interlocked.Increment(ref calls);
            await release.Task;
            return [];
        });

        Task? joined = null;
        // Cancellation invokes this newer registration first, while the assembly callback is still queued.
        using var registration = cancellation.Token.Register(() => joined = tracker.JoinCancelledScopeHooksAsync(typeof(TestRunnerTests)));
        try
        {
            await tracker.JoinCancelledScopeHooksAsync(typeof(TestRunnerTests));
            await Assert.That(calls).IsEqualTo(0);
            await cancellation.CancelAsync();
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(joined!.IsCompleted).IsFalse();
        }
        finally
        {
            release.TrySetResult();
            tracker.Dispose();
        }
        await joined!.WaitAsync(HangTimeout);
    }

    [Test]
    public async Task ParallelGroupKey_IsScopedToItsGroup_AndReadableInReports()
    {
        var groupA = ConstraintReport.ParallelGroupKey("A");

        await Assert.That(groupA).IsNotEqualTo(ConstraintReport.ParallelGroupKey("B"));
        await Assert.That(groupA).IsNotEqualTo("__global__");
        await Assert.That(groupA).IsNotEqualTo("A");
        await Assert.That(ConstraintReport.KeyName(groupA)).IsEqualTo("[NotInParallel] in [ParallelGroup] \"A\"");
        await Assert.That(ConstraintReport.KeyName("A")).IsEqualTo("[NotInParallel] key \"A\"");
    }

    private sealed class DisposableArgument : IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            DisposeCount++;
        }
    }

    private sealed class ResizableLimitOfThree : TUnit.Core.Interfaces.IParallelLimit
    {
        public int Limit => 3;
    }

    private sealed class SharedLimitOfThree : TUnit.Core.Interfaces.IParallelLimit
    {
        public int Limit => 3;
    }

    private sealed class OccupiedLimitOfOne : TUnit.Core.Interfaces.IParallelLimit
    {
        public int Limit => 1;
    }
}
