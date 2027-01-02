#if NET

using TUnit.Core;
using TUnit.Core.Data;
using TUnit.Core.Hooks;
using TUnit.Core.Interfaces;
using TUnit.Core.PropertyInjection;
using TUnit.Core.Tracking;
using TUnit.Engine;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using TUnit.Engine.Services.TestExecution;
using TUnit.Playwright;

namespace TUnit.UnitTests;

/// <summary>
/// A test that waits for a shared fixture or a Before hook which another test runs leaves its
/// parallel slot to a test that can run, and takes one again before it goes on.
/// </summary>
public class SharedWorkSlotTests
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    public enum SharedWork
    {
        Fixture,
        ConstructorArgument,
        BeforeClassHook
    }

    // The unrelated test comes last, so it gets a slot and a worker only when the tests in front
    // of it, which all wait for the same start-up, let go of theirs.
    [Test]
    [Arguments(SharedWork.Fixture, false)]
    [Arguments(SharedWork.Fixture, true)]
    [Arguments(SharedWork.ConstructorArgument, false)]
    [Arguments(SharedWork.ConstructorArgument, true)]
    [Arguments(SharedWork.BeforeClassHook, false)]
    [Arguments(SharedWork.BeforeClassHook, true)]
    public async Task UnrelatedTest_RunsWhileTheOthersWaitForSharedWork(SharedWork work, bool resizable)
    {
        var limiter = new MaxParallelismLimiter(() => resizable ? new ParallelismLimits(2, 1, 4) : ParallelismLimits.Fixed(2));
        await using var engine = new EngineSlice(limiter, work);
        var sharing = Enumerable.Range(0, 8).Select(i => engine.CreateSharingTest($"sharing-{i}")).ToArray();
        var unrelated = engine.CreateUnrelatedTest("unrelated");

        var run = ParallelLimiterLanes.RunAsync([.. sharing, unrelated], limiter, engine.RunAsync, CancellationToken.None);

        try
        {
            await engine.BodyRan(unrelated).WaitAsync(HangTimeout);
            await Assert.That(sharing.Any(test => engine.BodyRan(test).IsCompleted)).IsFalse();
        }
        finally
        {
            engine.Gate.TrySetResult();
        }

        await run.WaitAsync(HangTimeout);
        await Assert.That(sharing.All(test => engine.BodyRan(test).IsCompletedSuccessfully)).IsTrue();
        await Assert.That(engine.MostBodiesAtOnce).IsLessThanOrEqualTo(limiter.MaxParallelism);
        await Assert.That(limiter.HeldSlots).IsEqualTo(0);
        await Assert.That(limiter.DependencyWaits).IsEqualTo(0);
    }

    [Test]
    [Arguments(SharedWork.Fixture)]
    [Arguments(SharedWork.ConstructorArgument)]
    [Arguments(SharedWork.BeforeClassHook)]
    public async Task TestThatStartsTheSharedWork_KeepsItsSlot(SharedWork work)
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, work);
        var first = engine.CreateSharingTest("first");

        // Returns once the test awaits the work, which it started on this thread.
        var execution = await engine.StartInSlotAsync(first);
        await engine.WorkStarted.WaitAsync(HangTimeout);

        await Assert.That(first.HoldsParallelSlot).IsTrue();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(0);

        engine.Gate.SetResult();
        await execution.WaitAsync(HangTimeout);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    [Test]
    [Arguments(SharedWork.Fixture)]
    [Arguments(SharedWork.ConstructorArgument)]
    [Arguments(SharedWork.BeforeClassHook)]
    public async Task Waiter_RunsOnlyOnceItHasASlotAgain(SharedWork work)
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, work);
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var waiter = engine.CreateSharingTest("waiter");
        var waiting = await engine.StartInSlotAsync(waiter);

        await Assert.That(waiter.HoldsParallelSlot).IsFalse();

        // Another test takes the only slot, and still runs when the shared work is done.
        await limiter.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);
        engine.Gate.SetResult();
        await starting.WaitAsync(HangTimeout);
        await Assert.That(engine.BodyRan(waiter).IsCompleted).IsFalse();
        await Assert.That(waiter.HoldsParallelSlot).IsFalse();

        limiter.Release();
        await waiting.WaitAsync(HangTimeout);
        await Assert.That(engine.BodyRan(waiter).IsCompletedSuccessfully).IsTrue();
        await Assert.That(engine.HeldSlotInBody(waiter)).IsTrue();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    [Test]
    [Arguments(SharedWork.Fixture)]
    [Arguments(SharedWork.ConstructorArgument)]
    [Arguments(SharedWork.BeforeClassHook)]
    public async Task FailedSharedWork_ReachesEveryWaiter_AndLeaksNoSlot(SharedWork work)
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, work);
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var waiting = new List<Task>();
        for (var i = 0; i < 4; i++)
        {
            var waiter = engine.CreateSharingTest($"waiter-{i}");
            waiting.Add(await engine.StartInSlotAsync(waiter));
            await Assert.That(waiter.HoldsParallelSlot).IsFalse();
        }

        engine.Gate.SetException(new InvalidOperationException("container did not start"));

        var starterFailure = await CatchAsync(starting);
        await Assert.That(starterFailure!.GetBaseException().Message).IsEqualTo("container did not start");
        foreach (var execution in waiting)
        {
            await Assert.That(await CatchAsync(execution)).IsSameReferenceAs(starterFailure);
        }

        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
        await Assert.That(limiter.DependencyWaits).IsEqualTo(0);
    }

    // A test that is cancelled without a slot never started, so it reports like the tests the run
    // never got to, also when the shared work failed. The tests that ran report that failure:
    // FailedSharedWork_ReachesEveryWaiter covers those.
    [Test]
    [Arguments(SharedWork.Fixture, true)]
    [Arguments(SharedWork.Fixture, false)]
    [Arguments(SharedWork.ConstructorArgument, true)]
    [Arguments(SharedWork.ConstructorArgument, false)]
    [Arguments(SharedWork.BeforeClassHook, true)]
    [Arguments(SharedWork.BeforeClassHook, false)]
    public async Task CancelledWhileQueuedForASlot_LeaksNoSlot(SharedWork work, bool workFails)
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, work);
        using var cancellation = new CancellationTokenSource();
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var waiter = engine.CreateSharingTest("waiter");
        var waiting = await engine.StartInSlotAsync(waiter, cancellation.Token);

        await limiter.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);
        if (workFails)
        {
            engine.Gate.SetException(new InvalidOperationException("container did not start"));
        }
        else
        {
            engine.Gate.SetResult();
        }

        var starterFailure = await CatchAsync(starting);

        // The waiter counts as waiting for the work until it queues for a slot.
        while (limiter.DependencyWaits > 0)
        {
            await Task.Yield();
        }

        cancellation.Cancel();
        var failure = await CatchAsync(waiting);

        await Assert.That(starterFailure is not null).IsEqualTo(workFails);
        await Assert.That(failure).IsTypeOf<ParallelSlotWaitCanceledException>();

        await Assert.That(engine.BodyRan(waiter).IsCompleted).IsFalse();
        await Assert.That(waiter.HoldsParallelSlot).IsFalse();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(0);
        limiter.Release();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    [Test]
    public async Task CancelledWhileTheFixtureStarts_LeaksNoSlot()
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, SharedWork.Fixture);
        using var cancellation = new CancellationTokenSource();
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var waiter = engine.CreateSharingTest("waiter");
        var waiting = await engine.StartInSlotAsync(waiter, cancellation.Token);

        cancellation.Cancel();

        await Assert.That(await CatchAsync(waiting)).IsTypeOf<ParallelSlotWaitCanceledException>();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
        await Assert.That(limiter.DependencyWaits).IsEqualTo(0);

        engine.Gate.SetResult();
        await starting.WaitAsync(HangTimeout);
    }

    // The budget is what bounds how many per-test fixtures (containers, say) exist at once.
    [Test]
    [Arguments(SharedWork.Fixture, false)]
    [Arguments(SharedWork.Fixture, true)]
    [Arguments(SharedWork.ConstructorArgument, false)]
    public async Task TestWithAFixtureOfItsOwn_KeepsItsSlot(SharedWork work, bool alsoWaitsForASharedFixture)
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, work);
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var own = new GatedFixture(engine.Gate.Task);
        var test = engine.CreateTest("own-fixture", alsoWaitsForASharedFixture ? [engine.Fixture, own] : [own]);

        var execution = await engine.StartInSlotAsync(test);
        await own.Started.WaitAsync(HangTimeout);
        await Assert.That(test.HoldsParallelSlot).IsTrue();

        engine.Gate.SetResult();
        await Task.WhenAll(starting, execution).WaitAsync(HangTimeout);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    // Such a fixture caches its initialization itself, for each test attempt.
    [Test]
    public async Task WaiterForAnAttemptFixture_GivesBackItsSlot()
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, SharedWork.Fixture);
        var fixture = new GatedContextFixture(engine.Gate.Task) { BrowserFixture = null! };
        var starter = engine.CreateTest("starter", [fixture]);
        var waiter = engine.CreateTest("waiter", [fixture]);

        var starting = engine.StartWithoutSlot(starter);
        var waiting = await engine.StartInSlotAsync(waiter);

        await Assert.That(starter.HasRunInitializers).IsTrue();
        await Assert.That(waiter.HasRunInitializers).IsFalse();
        await Assert.That(waiter.HoldsParallelSlot).IsFalse();

        engine.Gate.SetResult();
        await Task.WhenAll(starting, waiting).WaitAsync(HangTimeout);
        await Assert.That(engine.HeldSlotInBody(waiter)).IsTrue();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    // The slot belongs to the test whose worker took it, not to the dependency it runs inline.
    [Test]
    public async Task DependencyThatWaitsForASharedFixture_GivesBackItsDependentsSlot()
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, SharedWork.Fixture);
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var dependency = engine.CreateSharingTest("dependency");
        var dependent = engine.CreateTest("dependent", [], [dependency]);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        var execution = await engine.StartInSlotAsync(dependent);
        await Assert.That(dependent.HoldsParallelSlot).IsFalse();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);

        engine.Gate.SetResult();
        await Task.WhenAll(starting, execution).WaitAsync(HangTimeout);
        await Assert.That(engine.HeldSlotInBody(dependent)).IsTrue();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    // The dependency gave back its dependent's slot to wait for the fixture, and the cancelled
    // run left the dependent without one. It is skipped for its dependency, as when it kept the
    // slot, or else left unstarted rather than run without a slot.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DependencyCancelledWithoutTheSlot_DependentDoesNotRunWithoutOne(bool proceedOnFailure)
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, SharedWork.Fixture);
        using var cancellation = new CancellationTokenSource();
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var dependency = engine.CreateSharingTest("dependency");
        var dependent = engine.CreateTest("dependent", [], [dependency], proceedOnFailure);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        var execution = await engine.StartInSlotAsync(dependent, cancellation.Token);
        await Assert.That(dependent.HoldsParallelSlot).IsFalse();

        cancellation.Cancel();
        await execution.WaitAsync(HangTimeout);

        await Assert.That(dependency.State).IsNotEqualTo(TestState.Passed);
        await Assert.That(engine.BodyRan(dependent).IsCompleted).IsFalse();
        await Assert.That(dependent.HasStartedExecution).IsEqualTo(!proceedOnFailure);
        await Assert.That(dependent.Context.SkipReason).IsEqualTo(proceedOnFailure ? null : "Skipped due to failed dependencies");
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
        await Assert.That(limiter.DependencyWaits).IsEqualTo(0);

        engine.Gate.SetResult();
        await starting.WaitAsync(HangTimeout);
    }

    // Without a cancelled run the dependency takes the slot back, so the dependent runs in it.
    [Test]
    public async Task DependencyWhoseSharedWorkFails_DependentThatProceedsRunsInItsSlot()
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await using var engine = new EngineSlice(limiter, SharedWork.Fixture);
        var starting = engine.StartWithoutSlot(engine.CreateSharingTest("starter"));
        var dependency = engine.CreateSharingTest("dependency");
        var dependent = engine.CreateTest("dependent", [], [dependency], proceedOnFailure: true);
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependent]);

        var execution = await engine.StartInSlotAsync(dependent);
        await Assert.That(dependent.HoldsParallelSlot).IsFalse();

        engine.Gate.SetException(new InvalidOperationException("container did not start"));
        await CatchAsync(starting);
        await execution.WaitAsync(HangTimeout);

        await Assert.That(dependency.State).IsEqualTo(TestState.Failed);
        await Assert.That(engine.BodyRan(dependent).IsCompletedSuccessfully).IsTrue();
        await Assert.That(engine.HeldSlotInBody(dependent)).IsTrue();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    private static async Task<Exception?> CatchAsync(Task task)
    {
        try
        {
            await task.WaitAsync(HangTimeout);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private sealed class GatedFixture(Task gate) : IAsyncInitializer
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task InitializeAsync()
        {
            _started.TrySetResult();
            return gate;
        }
    }

    private sealed class GatedContextFixture(Task gate) : ContextFixture
    {
        public override Task InitializeAsync() => gate;

        public override ValueTask DisposeAsync() => default;
    }

    // Each engine slice has a class of its own to hang its [Before(Class)] hook on. The hook
    // lookup of the run that executes these tests never asks for it.
    private sealed class HookedClass;

    /// <summary>
    /// The real runner, hook cache and fixture initialization, around a body that only records
    /// that it ran.
    /// </summary>
    private sealed class EngineSlice : ITestCoordinator, IAsyncDisposable
    {
        private readonly MaxParallelismLimiter _limiter;
        private readonly SharedWork _work;
        private readonly TestRunner _runner;
        private readonly TestExecutor _executor;
        private readonly TestInitializer _initializer;
        private readonly ObjectLifecycleService _lifecycle;
        private readonly ObjectTracker _tracker = new(new(), GlobalContext.Current.Disposer);
        private readonly TaskCompletionSource _hookStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ThreadSafeDictionary<string, TaskCompletionSource> _bodies = new();
        private readonly ThreadSafeDictionary<string, bool> _heldSlot = new();
        private readonly List<AbstractExecutableTest> _tests = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Exception> _failures = new();
        private int _running;
        private int _mostRunning;

        static EngineSlice() => Sources.BeforeClassHooks.TryAdd(typeof(HookedClass), []);

        public EngineSlice(MaxParallelismLimiter limiter, SharedWork work)
        {
            _limiter = limiter;
            _work = work;
            Fixture = new GatedFixture(Gate.Task);

            var logger = ConstraintKeySchedulerTests.CreateQuietLogger();
            var receivers = new EventReceiverOrchestrator(logger);
            var discovery = new TestDiscoveryContext(new BeforeTestDiscoveryContext { TestFilter = null }) { TestFilter = null };
            var contexts = new SessionActivityLifecycleTests.StubContextProvider(
                new TestSessionContext(discovery) { Id = Guid.NewGuid().ToString(), TestFilter = null });
            var hooks = new SessionActivityLifecycleTests.StubHookDelegateBuilder(
                new NamedHookDelegate<ClassHookContext>("hook", "hook", (_, _) =>
                {
                    _hookStarted.TrySetResult();
                    return Gate.Task;
                }));

            _executor = new TestExecutor(new HookExecutor(hooks, contexts, receivers), new TestLifecycleCoordinator(),
                new BeforeHookTaskCache(), new AfterHookPairTracker(), contexts, receivers, limiter);

            ObjectLifecycleService? lifecycle = null;
            var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => lifecycle!), "session"));
            lifecycle = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), _tracker, limiter);
            _lifecycle = lifecycle;
            _initializer = new TestInitializer(receivers, lifecycle);

            _runner = new TestRunner(this, isFailFastEnabled: false, new CancellationTokenSource(), logger, _tracker,
                new ParallelLimitLockProvider(), new NotInParallelLock(), limiter);
        }

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public GatedFixture Fixture { get; }

        public Task WorkStarted => _work is SharedWork.BeforeClassHook ? _hookStarted.Task : Fixture.Started;

        public int MostBodiesAtOnce => Volatile.Read(ref _mostRunning);

        public Task BodyRan(AbstractExecutableTest test) => Body(test).Task;

        public bool HeldSlotInBody(AbstractExecutableTest test) => _heldSlot[test.TestId];

        public AbstractExecutableTest CreateSharingTest(string id)
            => _work is SharedWork.BeforeClassHook ? CreateTest(id, [], testClass: typeof(HookedClass)) : CreateTest(id, [Fixture]);

        public AbstractExecutableTest CreateUnrelatedTest(string id) => CreateTest(id, []);

        public AbstractExecutableTest CreateTest(string id, object[] fixtures, AbstractExecutableTest[]? dependencies = null, bool proceedOnFailure = false, Type? testClass = null)
        {
            var test = TestRunnerTests.CreateTest(id, dependencies, testClass: testClass);
            if (proceedOnFailure)
            {
                test.Dependencies = [.. test.Dependencies.Select(dependency => new ResolvedDependency
                {
                    Test = dependency.Test,
                    Metadata = TestDependency.FromMethodName(dependency.Test.TestId, proceedOnFailure: true)
                })];
            }

            test.Context.InternalExecutableTest = test;
            test.Context.TestDetails = new TestDetails([])
            {
                TestId = id,
                TestName = id,
                ClassType = typeof(SharedWorkSlotTests),
                ClassInstance = new object(),
                MethodName = id,
                MethodMetadata = test.Metadata.MethodMetadata,
                ReturnType = typeof(void),
                TestClassArguments = [],
                TestMethodArguments = fixtures,
                AttributesByType = new Dictionary<Type, IReadOnlyList<Attribute>>()
            };
            _tracker.TrackObjects(test.Context);
            _tests.Add(test);
            return test;
        }

        public async Task<Task> StartInSlotAsync(AbstractExecutableTest test, CancellationToken cancellationToken = default)
        {
            await _limiter.WaitAsync(CancellationToken.None).WaitAsync(HangTimeout);
            test.HoldsParallelSlot = true;
            return RunInSlotAsync();

            async Task RunInSlotAsync()
            {
                try
                {
                    await RunAsync(test, cancellationToken);
                }
                finally
                {
                    ParallelLimiterLanes.ReleaseSlot(test, _limiter);
                }

                Rethrow(test);
            }
        }

        public async Task StartWithoutSlot(AbstractExecutableTest test)
        {
            await _runner.ExecuteTestAsync(test, CancellationToken.None);
            Rethrow(test);
        }

        public ValueTask RunAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
            => _runner.ExecuteTestAsync(test, slotOwner: test, cancellationToken);

        // What TestCoordinator and TestExecutor.ExecuteAsync do for each test, in the same order.
        async ValueTask ITestCoordinator.ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
        {
            // As TestCoordinator does, a test with a skip reason runs nothing of its own.
            if (!string.IsNullOrEmpty(test.Context.SkipReason))
            {
                test.SetResult(TestState.Skipped);
                return;
            }

            try
            {
                await _executor.EnsureClassAndAssemblyHooksExecutedAsync(test, cancellationToken);

                if (_work is SharedWork.ConstructorArgument)
                {
                    // Restoring the context the class hooks captured can make another test current
                    // while the constructor's arguments are initialized.
                    TestContext.Current = _tests[0].Context;
                    foreach (var argument in test.Context.TestDetails.TestMethodArguments)
                    {
                        await _lifecycle.InitializeObjectForExecutionAsync(argument, test.Context);
                    }
                }

                TestContext.Current = test.Context;
                await _initializer.InitializeTestObjectsAsync(test, cancellationToken);
            }
            catch (Exception exception)
            {
                _failures[test.TestId] = exception;
                test.SetResult(TestState.Failed, exception);
                return;
            }

            var running = Interlocked.Increment(ref _running);
            InterlockedMax(ref _mostRunning, running);
            _heldSlot.GetOrAdd(test.TestId, _ => test.SlotOwner?.HoldsParallelSlot ?? false);
            await Task.Yield();
            Interlocked.Decrement(ref _running);
            test.SetResult(TestState.Passed);
            Body(test).TrySetResult();
        }

        public async ValueTask DisposeAsync()
        {
            Gate.TrySetResult();
            foreach (var test in _tests)
            {
                await _tracker.UntrackObjects(test.Context);
                test.Context.RemoveFromRegistry();
            }
        }

        private void Rethrow(AbstractExecutableTest test)
        {
            if (_failures.TryGetValue(test.TestId, out var failure))
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private TaskCompletionSource Body(AbstractExecutableTest test)
            => _bodies.GetOrAdd(test.TestId, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while ((current = Volatile.Read(ref target)) < value
                && Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }
    }
}

#endif
