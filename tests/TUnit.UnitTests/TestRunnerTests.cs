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

    // Cancelled fixtures are counted per limiter type in static state shared by these tests.
    [Test, NotInParallel("DispatchedFixtureCleanup limiter capacity")]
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
        var running = DispatchedFixtureCleanup.TryEnterLimiter(limiter);
        var waiting = DispatchedFixtureCleanup.TryEnterLimiter(limiter);
        var retried = DispatchedFixtureCleanup.LimiterAdmission.Full;
        try
        {
            await Assert.That(running).IsEqualTo(DispatchedFixtureCleanup.LimiterAdmission.Entered);
            await Assert.That(waiting).IsEqualTo(DispatchedFixtureCleanup.LimiterAdmission.Full);
            limiter.SetLimit(3);
            retried = DispatchedFixtureCleanup.TryEnterLimiter(limiter);
            await Assert.That(retried).IsEqualTo(DispatchedFixtureCleanup.LimiterAdmission.Entered);
        }
        finally
        {
            cleanup.End(owner);
            release.TrySetResult();
            if (running == DispatchedFixtureCleanup.LimiterAdmission.Entered) DispatchedFixtureCleanup.ExitLimiter(limiter);
            if (retried == DispatchedFixtureCleanup.LimiterAdmission.Entered) DispatchedFixtureCleanup.ExitLimiter(limiter);
        }
    }

    // The cleanup can finish between "the limiter is full" and subscribing to the change: the
    // waiter must still hear of it, or it stays parked.
    // Cancelled fixtures are counted per limiter type in static state shared by these tests.
    [Test, NotInParallel("DispatchedFixtureCleanup limiter capacity")]
    public async Task LimiterFullBecauseOfACancelledFixture_HearsOfTheCleanupEndingRightAfter()
    {
        var cleanup = new DispatchedFixtureCleanup();
        var owner = CreateTest("detached-for-wake-up");
        var limit = new ResizableLimitOfThree();
        owner.Context.ParallelLimiter = limit;
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, release.Task);

        var limiter = ParallelLimitLock.Create(limit, fixedLimitIsCeiling: true);
        limiter.SetLimit(2);
        var running = DispatchedFixtureCleanup.TryEnterLimiter(limiter);
        try
        {
            var waiting = DispatchedFixtureCleanup.TryEnterLimiter(limiter, out var capacityChanged);
            await Assert.That(waiting).IsEqualTo(DispatchedFixtureCleanup.LimiterAdmission.Full);

            // The cleanup ends before the waiter subscribes to the change it was handed.
            cleanup.End(owner);
            var changed = capacityChanged!;

            var heard = await Task.WhenAny(changed, Task.Delay(TimeSpan.FromSeconds(5))) == changed;
            await Assert.That(heard).IsTrue();
        }
        finally
        {
            cleanup.End(owner);
            release.TrySetResult();
            if (running == DispatchedFixtureCleanup.LimiterAdmission.Entered) DispatchedFixtureCleanup.ExitLimiter(limiter);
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
}
