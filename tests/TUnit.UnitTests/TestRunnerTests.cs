using TUnit.Core;
using TUnit.Core.Exceptions;
using TUnit.Core.Tracking;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.UnitTests;

public class TestRunnerTests
{
    [Test]
    public async Task ExecuteTestAsync_WithNoDependencies_DoesNotUseExecutingTestsLedger()
    {
        var runner = CreateRunner(out var coordinator);
        var test = CreateTest("no-dependencies");

        await runner.ExecuteTestAsync(test, CancellationToken.None);

        await Assert.That(runner.ExecutingTestsCount).IsEqualTo(0);
        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteTestAsync_WithNoDependenciesAndExistingExecutionTask_AwaitsExistingTask()
    {
        var runner = CreateRunner(out var coordinator);
        var test = CreateTest("existing-execution-task");
        var existingExecution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        test.ExecutionTask = existingExecution.Task;

        var execution = runner.ExecuteTestAsync(test, CancellationToken.None);

        await Assert.That(execution.IsCompleted).IsFalse();

        existingExecution.SetResult();
        await execution;

        await Assert.That(runner.ExecutingTestsCount).IsEqualTo(0);
        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteTestWithoutExecutionTaskAsync_WithNoDependenciesAndExistingExecutionTask_ExecutesTest()
    {
        var runner = CreateRunner(out var coordinator);
        var test = CreateTest("scheduler-wrapper");
        var existingExecution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        test.ExecutionTask = existingExecution.Task;

        await runner.ExecuteTestWithoutExecutionTaskAsync(test, CancellationToken.None);

        await Assert.That(runner.ExecutingTestsCount).IsEqualTo(0);
        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteTestAsync_WithDependencies_UsesExecutingTestsLedger()
    {
        var runner = CreateRunner(out _);
        var dependency = CreateTest("dependency");
        var test = CreateTest("with-dependencies", [dependency]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([test]);

        await runner.ExecuteTestAsync(test, CancellationToken.None);

        await Assert.That(runner.ExecutingTestsCount).IsEqualTo(2);
    }

    [Test]
    public async Task ExecuteTestAsync_WithNoDependenciesButDependencyTarget_UsesExecutingTestsLedger()
    {
        var runner = CreateRunner(out var coordinator);
        var test = CreateTest("dependency-target");
        test.RequiresExecutionDedup = true;

        await runner.ExecuteTestAsync(test, CancellationToken.None);

        await Assert.That(runner.ExecutingTestsCount).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteTestAsync_WithDependencies_DeduplicatesConcurrentAttempts()
    {
        var runner = CreateRunner(out var coordinator);
        var dependency = CreateTest("dependency");
        var test = CreateTest("with-dependencies", [dependency]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([test]);
        var releaseExecution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        coordinator.SetExecutionTask(test, releaseExecution.Task);

        var first = runner.ExecuteTestAsync(test, CancellationToken.None);
        var second = runner.ExecuteTestAsync(test, CancellationToken.None);

        releaseExecution.SetResult();
        await Task.WhenAll(first.AsTask(), second.AsTask());

        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(1);
        await Assert.That(runner.ExecutingTestsCount).IsEqualTo(2);
    }

    [Test]
    public async Task MarkDependencyRelatedTestsForExecutionDedup_MarksTransitiveDependencyTargetsOutsideBatch()
    {
        var leaf = CreateTest("leaf");
        var middle = CreateTest("middle", [leaf]);
        var root = CreateTest("root", [middle]);

        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([root]);

        await Assert.That(root.RequiresExecutionDedup).IsTrue();
        await Assert.That(middle.RequiresExecutionDedup).IsTrue();
        await Assert.That(leaf.RequiresExecutionDedup).IsTrue();
    }

    [Test, Timeout(5_000)]
    public async Task ExecuteTestAsync_WithFailedCircularDependency_SkipsDependentWithoutReentry(
        CancellationToken cancellationToken)
    {
        var runner = CreateRunner(out var coordinator);
        var firstCycleTest = CreateTest("cycle-a");
        var secondCycleTest = CreateTest("cycle-b", [firstCycleTest]);
        firstCycleTest.Dependencies = [CreateResolvedDependency(secondCycleTest)];
        var dependent = CreateTest("dependent", [firstCycleTest]);
        var exception = new CircularDependencyException("cycle");
        var stateManager = new TestStateManager();
        stateManager.MarkCircularDependencyFailed(firstCycleTest, exception);
        stateManager.MarkCircularDependencyFailed(secondCycleTest, exception);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        await runner.ExecuteTestAsync(dependent, cancellationToken);

        await Assert.That(dependent.State).IsEqualTo(TestState.Skipped);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(firstCycleTest)).IsEqualTo(0);
        await Assert.That(coordinator.GetCallCount(secondCycleTest)).IsEqualTo(0);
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
        using var executionLock = new NotInParallelLock();
        executionLock.Enable();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var runner = CreateRunner(out var coordinator, executionLock, objectTracker: tracker);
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

            var cancelled = new CancellationToken(canceled: true);
            await runner.ExecuteTestAsync(first, cancelled);
            await runner.ExecuteTestAsync(first, cancelled);

            await Assert.That(coordinator.GetCallCount(first)).IsEqualTo(0);
            await Assert.That(countsAtCleanup).IsEqualTo((1, 0));
            await Assert.That(sharedArgument.DisposeCount).IsEqualTo(0);

            await runner.ExecuteTestAsync(second, cancelled);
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

    private sealed class DisposableArgument : IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            DisposeCount++;
        }
    }

    // #8223: tests queued behind an exclusive test must not hold the slots that a dynamic test,
    // which a running test waits for, needs to start.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task QueuedForExecutionLock_LeavesItsSlotToOtherTests(bool exclusive)
    {
        using var executionLock = new NotInParallelLock();
        executionLock.Enable();
        var limiter = new MaxParallelismLimiter(() => 1);
        var runner = CreateRunner(out var coordinator, executionLock, limiter);
        var queued = CreateTest("queued-for-lock");
        queued.RequiresGlobalNotInParallelLock = exclusive;
        var lockHolder = await executionLock.EnterAsync(exclusive: true, CancellationToken.None);

        await limiter.WaitAsync(CancellationToken.None);
        queued.HoldsParallelSlot = true;
        var execution = runner.ExecuteTestAsync(queued, slotOwner: queued, CancellationToken.None).AsTask();

        await Assert.That(queued.HoldsParallelSlot).IsFalse();
        await limiter.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);

        // Admitted to the lock, it still needs a slot before it runs.
        lockHolder.Dispose();
        await Assert.That(coordinator.GetCallCount(queued)).IsEqualTo(0);

        limiter.Release();
        await execution.WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(queued)).IsEqualTo(1);
        await Assert.That(queued.HoldsParallelSlot).IsTrue();
    }

    // #8223: in one dynamic batch, tests that must queue behind an exclusive test come before the
    // test a running test waits for. They fill every worker they can get, and it must still run.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DynamicBatch_TestsQueuedForExecutionLock_DoNotHoldBackTheAwaitedTest(bool resizable)
    {
        using var executionLock = new NotInParallelLock();
        executionLock.Enable();
        var limiter = new MaxParallelismLimiter(() => resizable ? new ParallelismLimits(2, 1, 4) : ParallelismLimits.Fixed(2));
        var runner = CreateRunner(out var coordinator, executionLock, limiter);

        var adder = CreateTest("running-adder");
        var adderScope = await executionLock.EnterAsync(exclusive: false, CancellationToken.None);
        adder.IsInsideSharedLock = true;
        var exclusive = executionLock.EnterAsync(exclusive: true, CancellationToken.None).AsTask();

        var finishedAdder = CreateTest("finished-adder");
        var queued = Enumerable.Range(0, 8).Select(i => CreateTest($"queued-{i}", addedBy: finishedAdder)).ToArray();
        var awaited = CreateTest("awaited", addedBy: adder);
        var awaitedRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var batch = ParallelLimiterLanes.RunAsync([.. queued, awaited], limiter, async (test, token) =>
        {
            await runner.ExecuteTestAsync(test, slotOwner: test, token);
            if (test == awaited)
            {
                awaitedRan.TrySetResult();
            }
        }, CancellationToken.None);

        await awaitedRan.Task.WaitAsync(HangTimeout);
        await Assert.That(queued.Sum(coordinator.GetCallCount)).IsEqualTo(0);
        await Assert.That(exclusive.IsCompleted).IsFalse();

        adder.IsInsideSharedLock = false;
        adderScope.Dispose();
        (await exclusive.WaitAsync(HangTimeout)).Dispose();
        await batch.WaitAsync(HangTimeout);
        await Assert.That(queued.Sum(coordinator.GetCallCount)).IsEqualTo(queued.Length);
    }

    [Test, Timeout(5_000)]
    public async Task DependencySkip_WaitsForExecutionLock(CancellationToken cancellationToken)
    {
        using var executionLock = new NotInParallelLock();
        executionLock.Enable();
        var runner = CreateRunner(out var coordinator, executionLock);
        var dependency = CreateTest("failed-dependency");
        dependency.State = TestState.Failed;
        dependency.ExecutionTask = Task.CompletedTask;
        var dependent = CreateTest("skipped-dependent", [dependency]);
        dependent.Context.SkipReason = "Existing skip reason";

        ValueTask execution;
        using (await executionLock.EnterAsync(true, cancellationToken))
        {
            execution = runner.ExecuteTestAsync(dependent, cancellationToken);
            await Assert.That(execution.IsCompleted).IsFalse();
            await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(0);
        }

        await execution;
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
        await Assert.That(dependent.State).IsEqualTo(TestState.Skipped);
        await Assert.That(dependent.Context.SkipReason).IsEqualTo("Existing skip reason");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("Existing skip reason")]
    public async Task DependencySkip_PreservesOnlyNonEmptySkipReasons(string? existingReason)
    {
        var runner = CreateRunner(out var coordinator);
        var dependency = CreateTest("failed-dependency");
        dependency.State = TestState.Failed;
        dependency.ExecutionTask = Task.CompletedTask;
        var dependent = CreateTest("skipped-dependent", [dependency]);
        dependent.Context.SkipReason = existingReason;

        await runner.ExecuteTestAsync(dependent, CancellationToken.None);

        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
        await Assert.That(dependent.State).IsEqualTo(TestState.Skipped);
        await Assert.That(dependent.Context.SkipReason).IsEqualTo(
            string.IsNullOrEmpty(existingReason) ? "Skipped due to failed dependencies" : existingReason);
    }

    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    [Test]
    public async Task ExecuteTestAsync_WaitingForParallelLimiter_GivesItsSlotBack()
    {
        // Regression test for #7890.
        var budget = new MaxParallelismLimiter(() => 1);
        var runner = CreateRunner(out var coordinator, limiter: budget);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = CreateTest("running");
        running.Context.ParallelLimiter = new LimitOfOne();
        coordinator.SetExecutionTask(running, gate.Task);

        var waiting = CreateTest("waiting");
        waiting.Context.ParallelLimiter = new LimitOfOne();

        // The first test takes the limiter and stays in its body. It runs outside the budget,
        // as a global [NotInParallel] test does, so the only slot is the second test's.
        var runningExecution = runner.ExecuteTestAsync(running, CancellationToken.None).AsTask();
        await Assert.That(coordinator.GetCallCount(running)).IsEqualTo(1);

        // The second takes the slot and finds the limiter full. This wait completes only
        // because it gives the slot back.
        var waitingExecution = RunInSlotAsync(runner, budget, waiting);
        await budget.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);

        // With the limiter free it needs a slot again, and must not run without one.
        gate.SetResult();
        await runningExecution.WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(waiting)).IsEqualTo(0);

        budget.Release();
        await waitingExecution.WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(waiting)).IsEqualTo(1);
        await Assert.That(budget.AvailableSlots).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteTestAsync_WaitingForRunningDependency_GivesItsSlotBack()
    {
        var budget = new MaxParallelismLimiter(() => 1);
        var runner = CreateRunner(out var coordinator, limiter: budget);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var dependency = CreateTest("dependency");
        coordinator.SetExecutionTask(dependency, gate.Task);
        var dependent = CreateTest("dependent", [dependency]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        // The dependency is already running elsewhere when the dependent takes the only slot.
        var dependencyExecution = runner.ExecuteTestAsync(dependency, CancellationToken.None).AsTask();
        var dependentExecution = RunInSlotAsync(runner, budget, dependent);

        // Completes only because the dependent gives the slot back while it waits.
        await budget.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(0);

        budget.Release();
        gate.SetResult();
        await dependencyExecution.WaitAsync(HangTimeout);
        await dependentExecution.WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
        await Assert.That(budget.AvailableSlots).IsEqualTo(1);
    }

    [Test]
    public async Task Key_Holder_Reports_Slot_Reacquisition_After_A_Dependency()
    {
        // Only the keyed slot wait reads the clock after the dependency is released.
        // Signal that read so the test advances simulated time inside the wait.
        long tick = 0;
        var reacquiring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var report = new ConstraintReport(new TUnit.Core.Logging.NullLogger(), () =>
        {
            var now = Volatile.Read(ref tick);
            if (now == 1) reacquiring.TrySetResult();
            return now * System.Diagnostics.Stopwatch.Frequency;
        });
        var budget = new MaxParallelismLimiter(() => 1) { Report = report };
        var runner = CreateRunner(out var coordinator, limiter: budget);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dependency = CreateTest("dependency");
        var owner = CreateTest("owner", [dependency]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([owner]);
        coordinator.SetExecutionTask(dependency, gate.Task);
        var batch = new WaitingTestIndex();
        var observeSlotWait = report.SlotWaitObserver(["key"], batch);
        using var blocked = report.Wait(ConstraintReport.KeyName("key"), "queued", batch);
        var running = runner.ExecuteTestAsync(dependency, CancellationToken.None).AsTask();
        var execution = RunInSlotAsync(runner, budget, owner, observeSlotWait: observeSlotWait);

        await budget.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);
        try
        {
            Volatile.Write(ref tick, 1);
            gate.TrySetResult();
            await reacquiring.Task.WaitAsync(HangTimeout);
            Volatile.Write(ref tick, 6);
        }
        finally
        {
            budget.Release();
        }
        await Task.WhenAll(running, execution).WaitAsync(HangTimeout);
        await Assert.That(report.Lines().Single()).Contains("with tests behind it 5s");
    }

    [Test]
    public async Task ExecuteTestAsync_CancelledAfterGivingItsSlotBack_ReturnsNoSlotAndFreesTheLimiter()
    {
        var budget = new MaxParallelismLimiter(() => 1);
        var runner = CreateRunner(out var coordinator, limiter: budget);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();

        var running = CreateTest("running");
        running.Context.ParallelLimiter = new LimitOfOne();
        coordinator.SetExecutionTask(running, gate.Task);

        var waiting = CreateTest("waiting");
        waiting.Context.ParallelLimiter = new LimitOfOne();

        var runningExecution = runner.ExecuteTestAsync(running, CancellationToken.None).AsTask();
        var waitingExecution = RunInSlotAsync(runner, budget, waiting, cancellation.Token);

        // Hold the slot it gave back, so it finds none once the limiter is free. The
        // cancellation then reaches it while it waits for the limiter or for a slot.
        await budget.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);
        gate.SetResult();
        await runningExecution.WaitAsync(HangTimeout);

        cancellation.Cancel();
        await waitingExecution.WaitAsync(HangTimeout);
        budget.Release();

        // The slot it no longer had was not returned a second time, and the limiter is free.
        await Assert.That(coordinator.GetCallCount(waiting)).IsEqualTo(0);
        await Assert.That(budget.AvailableSlots).IsEqualTo(1);

        var next = CreateTest("next");
        next.Context.ParallelLimiter = new LimitOfOne();
        await RunInSlotAsync(runner, budget, next).WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(next)).IsEqualTo(1);
    }

    // What a scheduler worker does: take a slot, run the test in it, return the slot.
    private static async Task RunInSlotAsync(
        TestRunner runner,
        MaxParallelismLimiter budget,
        AbstractExecutableTest test,
        CancellationToken cancellationToken = default,
        Func<IDisposable>? observeSlotWait = null)
    {
        await budget.WaitAsync(CancellationToken.None);
        test.HoldsParallelSlot = true;

        try
        {
            await runner.ExecuteTestAsync(test, slotOwner: test, cancellationToken, observeSlotWait);
        }
        finally
        {
            ParallelLimiterLanes.ReleaseSlot(test, budget);
        }
    }

    [Test]
    public async Task WaitingForDetachedFixtureCapacityLeavesASlotForUnrelatedWork()
    {
        var budget = new MaxParallelismLimiter(() => 2);
        var runner = CreateRunner(out var coordinator, limiter: budget);
        var cleanup = new DispatchedFixtureCleanup();
        var owner = CreateTest("detached");
        owner.Context.ParallelLimiter = new LimitOfTwo();
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, release.Task);

        var running = CreateTest("healthy");
        var waiting = CreateTest("waiting");
        running.Context.ParallelLimiter = waiting.Context.ParallelLimiter = new LimitOfTwo();
        coordinator.SetExecutionTask(running, release.Task);
        var first = RunInSlotAsync(runner, budget, running);
        var second = RunInSlotAsync(runner, budget, waiting);
        try
        {
            await Assert.That(coordinator.GetCallCount(running)).IsEqualTo(1);
            await Assert.That(coordinator.GetCallCount(waiting)).IsEqualTo(0);
            await Assert.That(budget.AvailableSlots).IsEqualTo(1);
            var sibling = CreateTest("unlimited");
            await RunInSlotAsync(runner, budget, sibling).WaitAsync(HangTimeout);
            await Assert.That(coordinator.GetCallCount(sibling)).IsEqualTo(1);
        }
        finally
        {
            release.TrySetResult();
            try
            {
                await Task.WhenAll(first, second).WaitAsync(HangTimeout);
            }
            finally
            {
                cleanup.End(owner);
            }
        }
        await Assert.That(coordinator.GetCallCount(waiting)).IsEqualTo(1);
        await Assert.That(budget.AvailableSlots).IsEqualTo(2);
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
        var running = await DispatchedFixtureCleanup.EnterLimiterAsync(limiter, CancellationToken.None);
        var waiting = DispatchedFixtureCleanup.EnterLimiterAsync(limiter, CancellationToken.None).AsTask();
        try
        {
            await Assert.That(running).IsTrue();
            await Assert.That(waiting.IsCompleted).IsFalse();
            limiter.SetLimit(3);
            await Assert.That(await waiting.WaitAsync(HangTimeout)).IsTrue();
        }
        finally
        {
            cleanup.End(owner);
            release.TrySetResult();
            if (running) DispatchedFixtureCleanup.ExitLimiter(limiter);
            if (await waiting.WaitAsync(HangTimeout)) DispatchedFixtureCleanup.ExitLimiter(limiter);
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

    private sealed class LimitOfTwo : TUnit.Core.Interfaces.IParallelLimit
    {
        public int Limit => 2;
    }

    private sealed class ResizableLimitOfThree : TUnit.Core.Interfaces.IParallelLimit
    {
        public int Limit => 3;
    }

    private sealed class LimitOfOne : TUnit.Core.Interfaces.IParallelLimit
    {
        public int Limit => 1;
    }

    // #8095: a keyed [NotInParallel] test reached through [DependsOn] bypasses the keyed
    // scheduler, so the runner must take its key itself.
    [Test]
    public async Task ExecuteTestAsync_KeyedDependencyReachedInline_WaitsForItsKey()
    {
        var runner = CreateRunner(out var coordinator);
        var keyed = CreateTest("keyed-dependency");
        keyed.ConstraintKeys = ["X"];
        var dependent = CreateTest("dependent-of-keyed", [keyed]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        // Another key-X test holds the key, as the keyed scheduler would while it runs.
        var holder = KeyHolder("holder", "X");
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(holder)).IsTrue();

        var execution = runner.ExecuteTestAsync(dependent, CancellationToken.None).AsTask();

        await Assert.That(execution.IsCompleted).IsFalse();
        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(0);

        runner.ConstraintKeyGate.Release(holder.ConstraintKeys);
        await execution.WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(KeyHolder("after", "X"))).IsTrue();
    }

    [Test]
    public async Task ExecuteTestAsync_FlowAlreadyHoldingTheKey_RunsKeyedDependencyInline()
    {
        var runner = CreateRunner(out var coordinator);
        var keyed = CreateTest("keyed-dependency-held");
        keyed.ConstraintKeys = ["X"];
        var dependent = CreateTest("keyed-dependent-held", [keyed]);
        dependent.ConstraintKeys = ["X"];
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        // The keyed scheduler took X for the dependent and its dependencies before running it.
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(KeyHolder("dependent-of-keyed-held", "X"))).IsTrue();

        await runner.ExecuteTestWithoutExecutionTaskAsync(dependent, slotOwner: null, CancellationToken.None, observeSlotWait: null, heldKeys: ["X"])
            .AsTask().WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteTestAsync_UnkeyedDependent_GivesBackItsDependencysKeyBeforeItsOwnBody()
    {
        var runner = CreateRunner(out var coordinator);
        var keyed = CreateTest("keyed-dependency-trim");
        keyed.ConstraintKeys = ["X"];
        var dependent = CreateTest("unkeyed-dependent-trim", [keyed]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);
        var dependentBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.SetExecutionTask(dependent, dependentBody.Task);

        var execution = runner.ExecuteTestAsync(dependent, CancellationToken.None).AsTask();

        // The dependency has run and the dependent's body is in progress: X is free again.
        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(1);
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(KeyHolder("other", "X"))).IsTrue();

        dependentBody.SetResult();
        await execution.WaitAsync(HangTimeout);
    }

    [Test]
    public async Task ExecuteTestAsync_CancelledWhileWaitingForKey_DoesNotRunTheDependency()
    {
        var runner = CreateRunner(out var coordinator);
        var keyed = CreateTest("keyed-dependency-cancel");
        keyed.ConstraintKeys = ["X"];
        var dependent = CreateTest("dependent-cancel", [keyed]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);
        var holder = KeyHolder("holder-cancel", "X");
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(holder)).IsTrue();
        using var cts = new CancellationTokenSource();

        var execution = runner.ExecuteTestAsync(dependent, cts.Token).AsTask();
        cts.Cancel();
        await execution.WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(0);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(0);

        // The cancelled waiter left the queue, so the key goes straight to the next taker.
        runner.ConstraintKeyGate.Release(holder.ConstraintKeys);
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(KeyHolder("after-cancel", "X"))).IsTrue();
    }

    // A dependency that already passed is awaited, not run, so its key is not needed: the
    // dependent must not wait behind another test that holds that key.
    [Test]
    public async Task ExecuteTestAsync_KeyedDependencyAlreadyPassed_DoesNotWaitForItsKey()
    {
        var runner = CreateRunner(out var coordinator);
        var keyed = CreateTest("keyed-dependency-passed");
        keyed.ConstraintKeys = ["X"];
        var dependent = CreateTest("unkeyed-dependent-passed", [keyed]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        await runner.ExecuteTestAsync(keyed, CancellationToken.None).AsTask().WaitAsync(HangTimeout);
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(KeyHolder("holder-passed", "X"))).IsTrue();

        var execution = runner.ExecuteTestAsync(dependent, CancellationToken.None).AsTask();

        // Completes while another test still holds X.
        await execution.WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
    }

    // A test that queued for its dependency's key as well as its own comes first: a later test
    // with only the shared key must not start ahead of it.
    [Test]
    public async Task ConstraintKeyGate_FreeKeyWantedByAnEarlierWaiter_IsNotTaken()
    {
        var gate = CreateRunner(out _).ConstraintKeyGate;
        var holderY = KeyHolder("holder-y", "Y");
        await Assert.That(gate.TryTakeOrQueue(holderY)).IsTrue();

        var earlier = KeyHolder("earlier", priority: 1, "X", "Y");
        var later = KeyHolder("later", priority: 2, "X");
        await Assert.That(gate.TryTakeOrQueue(earlier)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(later)).IsFalse();

        var started = gate.Release(holderY.ConstraintKeys);
        await Assert.That(started).IsNotNull();
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["earlier"]);

        started = gate.Release(earlier.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["later"]);
    }

    [Test]
    public async Task ConstraintKeyGate_ReleasedKey_GoesToTheEarlierWaiterEvenWhileItStillWaits()
    {
        var gate = CreateRunner(out _).ConstraintKeyGate;
        var holderX = KeyHolder("holder-x", "X");
        var holderY = KeyHolder("holder-y2", "Y");
        await Assert.That(gate.TryTakeOrQueue(holderX)).IsTrue();
        await Assert.That(gate.TryTakeOrQueue(holderY)).IsTrue();

        var earlier = KeyHolder("earlier2", priority: 1, "X", "Y");
        var later = KeyHolder("later2", priority: 2, "X");
        await Assert.That(gate.TryTakeOrQueue(earlier)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(later)).IsFalse();

        // X is free, but the earlier test still waits for Y: the later test must keep waiting.
        await Assert.That(gate.Release(holderX.ConstraintKeys)).IsNull();
        await Assert.That(later.StartSignal.Task.IsCompleted).IsFalse();

        var started = gate.Release(holderY.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["earlier2"]);

        started = gate.Release(earlier.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["later2"]);
    }

    // A later test may queue only because a cancelled waiter wanted its free key: removing the
    // cancelled waiter must start it, or it waits for a release that never comes.
    [Test]
    public async Task ConstraintKeyGate_CancelledWaiter_StartsTheWaitersBehindIt()
    {
        var gate = CreateRunner(out _).ConstraintKeyGate;
        await Assert.That(gate.TryTakeOrQueue(KeyHolder("holder-y3", "Y"))).IsTrue();
        using var cts = new CancellationTokenSource();

        var cancelled = gate.TakeAsync("dependency-flow", ["X", "Y"], priority: 0, cts.Token).AsTask();
        var later = KeyHolder("later3", priority: 1, "X");
        await Assert.That(gate.TryTakeOrQueue(later)).IsFalse();

        cts.Cancel();

        await Assert.That(async () => await cancelled).Throws<OperationCanceledException>();
        await later.StartSignal.Task.WaitAsync(HangTimeout);
    }

    // Dynamic batches call the keyed scheduler again: the keys must be shared between calls.
    [Test]
    public async Task KeyedScheduler_SeparateCalls_ShareTheSessionsKeys()
    {
        var limiter = new MaxParallelismLimiter(() => 16);
        var runner = CreateRunner(out var coordinator, limiter: limiter);
        var scheduler = new ConstraintKeyScheduler(runner, ConstraintKeySchedulerTests.CreateQuietLogger(), limiter);
        var first = CreateTest("first-call");
        var second = CreateTest("second-call");
        var firstBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.SetExecutionTask(first, firstBody.Task);

        // The scheduler takes or queues each test's keys before its first await.
        var firstCall = scheduler.ExecuteTestsWithConstraintsAsync([(first, ["K"], 0)], CancellationToken.None).AsTask();
        var secondCall = scheduler.ExecuteTestsWithConstraintsAsync([(second, ["K"], 0)], CancellationToken.None).AsTask();

        await Assert.That(runner.ConstraintKeyGate.Waiting.Count).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(second)).IsEqualTo(0);

        firstBody.SetResult();
        await Task.WhenAll(firstCall, secondCall).WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(first)).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(second)).IsEqualTo(1);
    }

    // The earlier waiter is not a candidate when X is released (it does not want X), but it
    // wants Y: the later waiter must not take Y and start ahead of it.
    [Test]
    public async Task ConstraintKeyGate_ReleasedKey_DoesNotLetALaterWaiterTakeAKeyAnEarlierOneWants()
    {
        var gate = CreateRunner(out _).ConstraintKeyGate;
        var holderX = KeyHolder("holder-x4", "X");
        var holderZ = KeyHolder("holder-z4", "Z");
        await Assert.That(gate.TryTakeOrQueue(holderX)).IsTrue();
        await Assert.That(gate.TryTakeOrQueue(holderZ)).IsTrue();

        var earlier = KeyHolder("earlier4", priority: 1, "Y", "Z");
        var later = KeyHolder("later4", priority: 2, "X", "Y");
        await Assert.That(gate.TryTakeOrQueue(earlier)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(later)).IsFalse();

        await Assert.That(gate.Release(holderX.ConstraintKeys)).IsNull();
        await Assert.That(later.StartSignal.Task.IsCompleted).IsFalse();

        var started = gate.Release(holderZ.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["earlier4"]);

        started = gate.Release(earlier.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["later4"]);
    }

    // The earlier waiter is not a candidate when Z is released, but it wants X too: the later
    // waiter must not take X and start ahead of it.
    [Test]
    public async Task ConstraintKeyGate_ReleasedKey_DoesNotLetALaterWaiterTakeAFreeKeyAnEarlierOneWants()
    {
        var gate = CreateRunner(out _).ConstraintKeyGate;
        var holderY = KeyHolder("holder-y6", "Y");
        var holderZ = KeyHolder("holder-z6", "Z");
        await Assert.That(gate.TryTakeOrQueue(holderY)).IsTrue();
        await Assert.That(gate.TryTakeOrQueue(holderZ)).IsTrue();

        var earlier = KeyHolder("earlier6", priority: 1, "X", "Y");
        var later = KeyHolder("later6", priority: 2, "X", "Z");
        await Assert.That(gate.TryTakeOrQueue(earlier)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(later)).IsFalse();

        await Assert.That(gate.Release(holderZ.ConstraintKeys)).IsNull();

        var started = gate.Release(holderY.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["earlier6"]);

        started = gate.Release(earlier.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["later6"]);
    }

    // Keyless [NotInParallel] tests in a ParallelGroup share a key of that group alone: a user
    // key and another group's keyless tests must not contend for it in the session-wide gate.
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

    // Waiters start in the order they queued, whatever their priority numbers: separate
    // scheduler calls (dynamic batches) number their tests independently.
    [Test]
    public async Task ConstraintKeyGate_Waiters_StartInQueueOrder()
    {
        var gate = CreateRunner(out _).ConstraintKeyGate;
        var holder = KeyHolder("holder-x5", "X");
        await Assert.That(gate.TryTakeOrQueue(holder)).IsTrue();

        var first = KeyHolder("first5", priority: 5, "X");
        var second = KeyHolder("second5", priority: 0, "X");
        await Assert.That(gate.TryTakeOrQueue(first)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(second)).IsFalse();

        var started = gate.Release(holder.ConstraintKeys);
        await Assert.That(started!.Select(static t => t.TestId)).IsEquivalentTo(["first5"]);
    }

    // The keyed scheduler, like dependency recursion, must not queue a test for the key of a
    // dependency that has already run.
    [Test]
    public async Task KeyedScheduler_DependencyAlreadyPassed_DoesNotQueueForItsKey()
    {
        var limiter = new MaxParallelismLimiter(() => 16);
        var runner = CreateRunner(out var coordinator, limiter: limiter);
        var scheduler = new ConstraintKeyScheduler(runner, ConstraintKeySchedulerTests.CreateQuietLogger(), limiter);
        var keyed = CreateTest("scheduled-keyed-dependency");
        keyed.ConstraintKeys = ["X"];
        var dependent = CreateTest("scheduled-dependent", [keyed]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        await runner.ExecuteTestAsync(keyed, CancellationToken.None).AsTask().WaitAsync(HangTimeout);
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(KeyHolder("holder-scheduled", "X"))).IsTrue();

        // Completes while another test still holds X.
        await scheduler.ExecuteTestsWithConstraintsAsync([(dependent, ["D"], 0)], CancellationToken.None).AsTask().WaitAsync(HangTimeout);

        await Assert.That(coordinator.GetCallCount(keyed)).IsEqualTo(1);
        await Assert.That(coordinator.GetCallCount(dependent)).IsEqualTo(1);
    }

    // A later dynamic batch waits for this signal before it queues its own keyed tests, so it
    // must come once the tests have queued, not once they have run.
    [Test]
    public async Task KeyedScheduler_SignalsQueued_BeforeTheQueuedTestsRun()
    {
        var limiter = new MaxParallelismLimiter(() => 16);
        var runner = CreateRunner(out var coordinator, limiter: limiter);
        var scheduler = new ConstraintKeyScheduler(runner, ConstraintKeySchedulerTests.CreateQuietLogger(), limiter);
        var holder = KeyHolder("holder-queued", "Q");
        await Assert.That(runner.ConstraintKeyGate.TryTakeOrQueue(holder)).IsTrue();
        var test = CreateTest("queued-behind-holder");
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var call = scheduler.ExecuteTestsWithConstraintsAsync([(test, ["Q"], 0)], CancellationToken.None, queued).AsTask();

        await queued.Task.WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(0);

        runner.ConstraintKeyGate.Release(holder.ConstraintKeys);
        await call.WaitAsync(HangTimeout);
        await Assert.That(coordinator.GetCallCount(test)).IsEqualTo(1);
    }

    private static WaitingTest KeyHolder(string testId, params string[] keys) => KeyHolder(testId, priority: 0, keys);

    private static WaitingTest KeyHolder(string testId, int priority, params string[] keys) => new()
    {
        TestId = testId,
        ConstraintKeys = keys,
        StartSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
        Priority = priority
    };

    private static TestRunner CreateRunner(out FakeTestCoordinator coordinator, NotInParallelLock? executionLock = null, MaxParallelismLimiter? limiter = null, ObjectTracker? objectTracker = null)
    {
        coordinator = new FakeTestCoordinator();

        return new TestRunner(
            coordinator,
            isFailFastEnabled: false,
            new CancellationTokenSource(),
            ConstraintKeySchedulerTests.CreateQuietLogger(),
            objectTracker ?? new ObjectTracker(new(), GlobalContext.Current.Disposer),
            new ParallelLimitLockProvider(),
            executionLock ?? new NotInParallelLock(),
            limiter ?? new MaxParallelismLimiter(() => 64));
    }

    internal static AbstractExecutableTest CreateTest(
        string testId,
        AbstractExecutableTest[]? dependencies = null,
        TestDependency[]? dependencyMetadata = null, IServiceProvider? services = null, AbstractExecutableTest? addedBy = null, Type? testClass = null, TestSessionContext? session = null)
    {
        var metadata = CreateMetadata(testId, dependencyMetadata, testClass);
        var beforeDiscoveryContext = new BeforeTestDiscoveryContext { TestFilter = null };
        var discoveryContext = new TestDiscoveryContext(beforeDiscoveryContext) { TestFilter = null };
        var sessionContext = session ?? new TestSessionContext(discoveryContext)
        {
            Id = Guid.NewGuid().ToString(),
            TestFilter = null
        };
        var assemblyContext = new AssemblyHookContext(sessionContext)
        {
            Assembly = typeof(TestRunnerTests).Assembly
        };
        var classContext = new ClassHookContext(assemblyContext)
        {
            ClassType = typeof(TestRunnerTests)
        };
        var builderContext = new TestBuilderContext
        {
            TestMetadata = metadata.MethodMetadata
        };
        var context = new TestContext(testId, services ?? new FakeServiceProvider(), classContext, builderContext, CancellationToken.None);

        var test = new StubExecutableTest
        {
            TestId = testId,
            Metadata = metadata,
            Arguments = [],
            Context = context,
            AddedBy = addedBy,
            Dependencies = dependencies?.Select(CreateResolvedDependency).ToArray() ?? []
        };

        return test;
    }

    private static ResolvedDependency CreateResolvedDependency(AbstractExecutableTest dependency) => new()
    {
        Test = dependency,
        Metadata = TestDependency.FromMethodName(dependency.Metadata.TestMethodName)
    };

    private static TestMetadata<TestRunnerTests> CreateMetadata(string testId, TestDependency[]? dependencies, Type? testClass)
    {
        var classMetadata = new ClassMetadata
        {
            Type = typeof(TestRunnerTests),
            TypeInfo = new ConcreteType(typeof(TestRunnerTests)),
            Name = nameof(TestRunnerTests),
            Namespace = typeof(TestRunnerTests).Namespace ?? string.Empty,
            Assembly = new AssemblyMetadata
            {
                Name = typeof(TestRunnerTests).Assembly.GetName().Name ?? string.Empty
            },
            Parent = null,
            Parameters = [],
            Properties = []
        };

        return new TestMetadata<TestRunnerTests>
        {
            TestClassType = testClass ?? typeof(TestRunnerTests),
            TestMethodName = testId,
            TestName = testId,
            Dependencies = dependencies ?? [],
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = new MethodMetadata
            {
                Type = typeof(TestRunnerTests),
                TypeInfo = new ConcreteType(typeof(TestRunnerTests)),
                Name = testId,
                GenericTypeCount = 0,
                ReturnType = typeof(void),
                ReturnTypeInfo = new ConcreteType(typeof(void)),
                Parameters = [],
                Class = classMetadata
            },
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

    private sealed class StubExecutableTest : AbstractExecutableTest
    {
        public override Task<object> CreateInstanceAsync() => Task.FromResult<object>(new object());

        public override Task InvokeTestAsync(object instance, CancellationToken cancellationToken)
        {
            _ = instance;
            _ = cancellationToken;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTestCoordinator : ITestCoordinator
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, int> _callCounts = [];
        private readonly Dictionary<string, Task> _executionTasks = [];

        public int GetCallCount(AbstractExecutableTest test)
        {
            lock (_lock)
            {
                return _callCounts.GetValueOrDefault(test.TestId);
            }
        }

        public void SetExecutionTask(AbstractExecutableTest test, Task executionTask)
        {
            lock (_lock)
            {
                _executionTasks[test.TestId] = executionTask;
            }
        }

        public ValueTask ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
        {
            _ = cancellationToken;

            Task? executionTask;
            lock (_lock)
            {
                _callCounts[test.TestId] = _callCounts.GetValueOrDefault(test.TestId) + 1;
                _executionTasks.TryGetValue(test.TestId, out executionTask);
            }

            if (executionTask is not null)
            {
                return CompleteAfterAsync(test, executionTask);
            }

            test.SetResult(string.IsNullOrEmpty(test.Context.SkipReason) ? TestState.Passed : TestState.Skipped);
            return default;
        }

        private static async ValueTask CompleteAfterAsync(AbstractExecutableTest test, Task executionTask)
        {
            await executionTask.ConfigureAwait(false);
            test.SetResult(string.IsNullOrEmpty(test.Context.SkipReason) ? TestState.Passed : TestState.Skipped);
        }
    }

    internal sealed class FakeMessageBus : ITUnitMessageBus
    {
        public ValueTask Discovered(TestContext testContext)
        {
            _ = testContext;
            return default;
        }

        public ValueTask InProgress(TestContext testContext)
        {
            _ = testContext;
            return default;
        }

        public ValueTask Passed(TestContext testContext, DateTimeOffset start)
        {
            _ = testContext;
            _ = start;
            return default;
        }

        public ValueTask Failed(TestContext testContext, Exception exception, DateTimeOffset start)
        {
            _ = testContext;
            _ = exception;
            _ = start;
            return default;
        }

        public ValueTask Skipped(TestContext testContext, string reason)
        {
            _ = testContext;
            _ = reason;
            return default;
        }

        public ValueTask Cancelled(TestContext testContext, DateTimeOffset start, IReadOnlyList<Artifact>? artifacts = null)
        {
            _ = testContext;
            _ = start;
            return default;
        }

        public ValueTask SessionArtifact(Artifact artifact)
        {
            _ = artifact;
            return default;
        }
    }

    private sealed class FakeServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            _ = serviceType;
            return null;
        }
    }
}
