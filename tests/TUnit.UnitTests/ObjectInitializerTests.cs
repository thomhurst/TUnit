using NSubstitute;
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class ObjectInitializerTests
{
    // Only bound how long a regression can hang the suite - passing runs never wait for them.
    // The prefix gate must outlast HangTimeout, or a blocked caller would be released before it is detected.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PrefixGateTimeout = TimeSpan.FromSeconds(60);

    // https://github.com/thomhurst/TUnit/issues/6904
    [Test]
    public async Task Waiting_Caller_Does_Not_Block_While_InitializeAsync_Runs_Synchronously()
    {
        using var fixture = new BlockingPrefixInitializer();
        var initialization = Task.Run(() => ObjectInitializer.InitializeAsync(fixture).AsTask());
        var callReturned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task waiter = Task.CompletedTask;
        bool callReturnedWhilePrefixBlocked;
        bool completedWhilePrefixBlocked;

        try
        {
            await fixture.PrefixEntered.Task.WaitAsync(HangTimeout);

            waiter = Task.Run(() =>
            {
                var pending = ObjectInitializer.InitializeAsync(fixture);
                callReturned.SetResult(true);
                return pending.AsTask();
            });

            callReturnedWhilePrefixBlocked = await Task.WhenAny(callReturned.Task, Task.Delay(HangTimeout)) == callReturned.Task;
            completedWhilePrefixBlocked = waiter.IsCompleted;
        }
        finally
        {
            fixture.ReleasePrefix();
        }

        await Task.WhenAll(initialization, waiter).WaitAsync(HangTimeout);

        await Assert.That(callReturnedWhilePrefixBlocked).IsTrue();
        await Assert.That(completedWhilePrefixBlocked).IsFalse();
        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsTrue();
    }

    [Test]
    public async Task InitializeAsync_Runs_Once_Under_Contention()
    {
        var fixtures = Enumerable.Range(0, 100).Select(_ => new YieldingInitializer()).ToArray();

        var callers = fixtures
            .SelectMany(fixture => Enumerable.Range(0, 8).Select(_ => Task.Run(() => ObjectInitializer.InitializeAsync(fixture).AsTask())))
            .ToArray();
        await Task.WhenAll(callers).WaitAsync(HangTimeout);

        foreach (var fixture in fixtures)
        {
            await Assert.That(fixture.InitializeCount).IsEqualTo(1);
            await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsTrue();
        }
    }

    [Test]
    [Arguments(false, true)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    [Arguments(true, false)]
    public async Task Failure_Is_Cached_And_Rethrown_As_The_Same_Exception(bool cancellation, bool throwSynchronously)
    {
        Exception failure = cancellation ? new OperationCanceledException("initializer gave up") : new InvalidOperationException("initialization failed");
        var fixture = new ThrowingInitializer(failure, throwSynchronously);

        var first = ObjectInitializer.InitializeAsync(fixture).AsTask();
        var second = ObjectInitializer.InitializeAsync(fixture).AsTask();

        await Assert.That(await CaptureAsync(first)).IsSameReferenceAs(failure);
        await Assert.That(await CaptureAsync(second)).IsSameReferenceAs(failure);
        // An OperationCanceledException from the initializer still cancels callers' tasks, as before.
        await Assert.That(first.IsCanceled).IsEqualTo(cancellation);
        await Assert.That(second.IsCanceled).IsEqualTo(cancellation);
        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Cancelling_The_Initializing_Caller_Does_Not_Poison_The_Result(bool initializationFails)
    {
        var fixture = new GatedInitializer();
        var failure = new InvalidOperationException("initialization failed");
        using var cancellationTokenSource = new CancellationTokenSource();
        var initializingCaller = ObjectInitializer.InitializeAsync(fixture, cancellationTokenSource.Token).AsTask();
        var waiter = ObjectInitializer.InitializeAsync(fixture).AsTask();

        cancellationTokenSource.Cancel();

        await Assert.That(async () => await initializingCaller.WaitAsync(HangTimeout)).Throws<OperationCanceledException>();
        await Assert.That(waiter.IsCompleted).IsFalse();

        if (initializationFails)
        {
            fixture.Fail(failure);
            var observed = await Assert.That(async () => await waiter.WaitAsync(HangTimeout)).Throws<InvalidOperationException>();
            await Assert.That(observed).IsSameReferenceAs(failure);
        }
        else
        {
            fixture.Complete();
            await waiter.WaitAsync(HangTimeout);
        }

        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsEqualTo(!initializationFails);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Dispatched_Fixture_Initialization_Finishes_Before_Cancellation_Is_Reported(bool initializationFails)
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new GatedInitializer(cancellation.Cancel);
        var failure = new InvalidOperationException("fixture initialization failed");
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        var context = CreateFixtureContext(fixture, executor);
        bool? completedBeforeRelease = null;
        ((ITestInstanceExecutor)executor).InitializeTestInstance(context, Arg.Any<Func<ValueTask>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var action = call.Arg<Func<ValueTask>>()();
                completedBeforeRelease = action.IsCompleted;
                if (initializationFails)
                {
                    fixture.Fail(failure);
                }
                else
                {
                    fixture.Complete();
                }
                return action;
            });

        try
        {
            var lifecycle = (ObjectLifecycleService)TestContext.Current!.ServiceProvider.GetService(typeof(ObjectLifecycleService))!;
            var error = await CaptureAsync(lifecycle.InitializeTestObjectsAsync(context, cancellation.Token));
            await Assert.That(completedBeforeRelease).IsFalse();
            if (initializationFails)
            {
                await Assert.That(error).IsSameReferenceAs(failure);
            }
            else
            {
                await Assert.That(error).IsTypeOf<OperationCanceledException>();
                await Assert.That(((OperationCanceledException)error!).CancellationToken).IsEqualTo(cancellation.Token);
            }
            await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsEqualTo(!initializationFails);
            await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        }
        finally
        {
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Dispatched_Initializer_Observes_Cancellation_And_Finishes_Unwinding(bool cancelTest, bool attemptInitializer)
    {
        using var run = new CancellationTokenSource();
        var fixture = attemptInitializer ? new CancellableAttemptInitializer() : new CancellableInitializer();
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        var context = CreateFixtureContext(fixture, executor);
        context.InitializeTestCancellation(run.Token);
        ((ITestInstanceExecutor)executor).InitializeTestInstance(context, Arg.Any<Func<ValueTask>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                using var scope = context.MakeCurrent();
                return call.Arg<Func<ValueTask>>()();
            });
        var lifecycle = (ObjectLifecycleService)TestContext.Current!.ServiceProvider.GetService(typeof(ObjectLifecycleService))!;
        var initialization = lifecycle.InitializeTestObjectsAsync(context, run.Token);
        try
        {
            await fixture.Entered.Task.WaitAsync(HangTimeout);
            if (cancelTest)
            {
                context.Cancel();
            }
            else
            {
                run.Cancel();
            }

            await fixture.Unwinding.Task.WaitAsync(HangTimeout);
            await Assert.That(initialization.IsCompleted).IsFalse();
            fixture.Release.TrySetResult();
            var error = await CaptureAsync(initialization);
            await Assert.That(error).IsAssignableTo<OperationCanceledException>();
            await Assert.That(((OperationCanceledException)error!).CancellationToken).IsEqualTo(context.Execution.CancellationToken);
        }
        finally
        {
            fixture.Release.TrySetResult();
            await CaptureAsync(initialization);
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    // A Playwright fixture runs its initializer itself, per attempt. As the test class, it is still owned by the test.
    [Test]
    public async Task Dispatched_Playwright_Fixture_Observes_Cancellation_Of_Its_Test()
    {
        using var run = new CancellationTokenSource();
        var fixture = new CancellableContextFixture { BrowserFixture = null! };
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        var context = CreateFixtureContext(fixture, executor);
        context.InitializeTestCancellation(run.Token);
        ((ITestInstanceExecutor)executor).InitializeTestInstance(context, Arg.Any<Func<ValueTask>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                using var scope = context.MakeCurrent();
                return call.Arg<Func<ValueTask>>()();
            });
        var lifecycle = (ObjectLifecycleService)TestContext.Current!.ServiceProvider.GetService(typeof(ObjectLifecycleService))!;
        var initialization = lifecycle.InitializeTestObjectsAsync(context, run.Token);
        try
        {
            var token = await fixture.Token.Task.WaitAsync(HangTimeout);
            context.Cancel();
            await Assert.That(token.IsCancellationRequested).IsTrue();
        }
        finally
        {
            fixture.Release.TrySetResult();
            await CaptureAsync(initialization);
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    private sealed class CancellableContextFixture : TUnit.Playwright.ContextFixture, ICancellableAsyncInitializer
    {
        public TaskCompletionSource<CancellationToken> Token { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task InitializeAsync() => throw new InvalidOperationException("The overload with a token should run.");

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            Token.SetResult(cancellationToken);
            return Release.Task;
        }

        public override ValueTask DisposeAsync() => default;
    }

    private static TestContext CreateFixtureContext(object fixture, ITestExecutor executor, IServiceProvider? services = null)
    {
        var context = TestRunnerTests.CreateTest(fixture.GetType().Name, services: services).Context;
        context.TestDetails = new TestDetails([])
        {
            TestId = context.Id, TestName = "fixture", ClassType = fixture.GetType(), ClassInstance = fixture,
            MethodName = "fixture", MethodMetadata = TestContext.Current!.TestDetails.MethodMetadata, ReturnType = typeof(void),
            TestMethodArguments = [], TestClassArguments = [], AttributesByType = new Dictionary<Type, IReadOnlyList<Attribute>>()
        };
        context.InternalDiscoveredTest = new DiscoveredTest<object> { TestContext = context, TestExecutor = executor };
        return context;
    }

    [Test]
    public async Task NestedGetterDoesNotChangeExecutionContextOfRootInitializer()
    {
        var lifecycle = (ObjectLifecycleService)TestContext.Current!.ServiceProvider.GetService(typeof(ObjectLifecycleService))!;
        var argument = new ArgumentWithAmbientState();

        await lifecycle.InitializeObjectForExecutionAsync(argument, TestContext.Current);

        await Assert.That(argument.GetterCalled).IsTrue();
        await Assert.That(argument.ValueAtInitialization).IsEqualTo("original");
    }

    [Test]
    public async Task FixtureGetterChangesReachChildInitializerOnly()
    {
        var fixture = new ArgumentWithAmbientState(returnChild: true);
        var context = CreateFixtureContext(fixture, DefaultExecutor.Instance, TestContext.Current!.ServiceProvider);
        var lifecycle = (ObjectLifecycleService)context.Services.GetService(typeof(ObjectLifecycleService))!;

        try
        {
            await lifecycle.InitializeTestObjectsAsync(context, CancellationToken.None);
            await Assert.That(fixture.ValueAtChildInitialization).IsEqualTo("changed");
            await Assert.That(fixture.ValueAtInitialization).IsEqualTo("original");
        }
        finally
        {
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    private sealed class ArgumentWithAmbientState(bool returnChild = false) : IAsyncInitializer
    {
        private readonly AsyncLocal<string> _value = new() { Value = "original" };
        public bool GetterCalled { get; private set; }
        public string? ValueAtInitialization { get; private set; }
        public string? ValueAtChildInitialization { get; private set; }

        public IAsyncInitializer? Child
        {
            get
            {
                GetterCalled = true;
                _value.Value = "changed";
                return returnChild ? new ChildInitializer(this) : null;
            }
        }

        private sealed class ChildInitializer(ArgumentWithAmbientState parent) : IAsyncInitializer
        {
            public Task InitializeAsync()
            {
                parent.ValueAtChildInitialization = parent._value.Value;
                return Task.CompletedTask;
            }
        }

        public Task InitializeAsync()
        {
            ValueAtInitialization = _value.Value;
            return Task.CompletedTask;
        }
    }

    private sealed class GetterFixture
    {
        internal int Reads;

        public IAsyncInitializer? Child
        {
            get
            {
                Reads++;
                return null;
            }
        }
    }

    [Test]
    public async Task LifecycleOnlyExecutorReadsDependenciesBeforeFixtureInitialization()
    {
        var fixture = new GetterFixture();
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        var context = CreateFixtureContext(fixture, executor, TestContext.Current!.ServiceProvider);
        var lifecycle = (ObjectLifecycleService)context.Services.GetService(typeof(ObjectLifecycleService))!;
        var readsAtInitialization = -1;
        ((ITestInstanceExecutor)executor).InitializeTestInstance(context, Arg.Any<Func<ValueTask>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                readsAtInitialization = fixture.Reads;
                return call.Arg<Func<ValueTask>>()();
            });

        try
        {
            await lifecycle.InitializeTestObjectsAsync(context, CancellationToken.None);
            await Assert.That(readsAtInitialization).IsEqualTo(1);
            await Assert.That(fixture.Reads).IsEqualTo(1);
        }
        finally
        {
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task CancellationDuringGetterDispatchWaitsForExecutorAndSkipsInitialization(bool readBeforeCancellation, bool cancelTest)
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new GetterFixture();
        var executor = Substitute.For<ITestExecutor, ITestInstancePropertyExecutor>();
        var context = CreateFixtureContext(fixture, executor, TestContext.Current!.ServiceProvider);
        context.InitializeTestCancellation(cancellation.Token);
        var lifecycle = (ObjectLifecycleService)context.Services.GetService(typeof(ObjectLifecycleService))!;
        var cleanup = ((AfterHookPairTracker)context.Services.GetService(typeof(AfterHookPairTracker))!).FixtureCleanup;
        context.FixtureInitializationCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.FixtureCancellationReported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ((ITestInstancePropertyExecutor)executor).GetTestInstanceProperty(context, Arg.Any<Func<object?>>(), Arg.Any<CancellationToken>())
            .Returns(call => DispatchAsync(call.Arg<Func<object?>>()));

        async ValueTask<object?> DispatchAsync(Func<object?> action)
        {
            var value = readBeforeCancellation ? action() : null;
            entered.SetResult();
            await release.Task;
            return readBeforeCancellation ? value : action();
        }

        var initialization = lifecycle.InitializeTestObjectsAsync(context, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(HangTimeout);
            if (cancelTest)
            {
                context.Cancel();
            }
            else
            {
                cancellation.Cancel();
            }
            await context.FixtureInitializationCancelled.Task.WaitAsync(HangTimeout);
            context.FixtureCancellationReported.SetResult(true);
            await Assert.That(initialization.IsCompleted).IsFalse();
            release.SetResult();
            await Assert.That(await CaptureAsync(initialization)).IsTypeOf<OperationCanceledException>();
            await Assert.That(fixture.Reads).IsEqualTo(readBeforeCancellation ? 1 : 0);
            await ((ITestInstanceExecutor)executor).DidNotReceiveWithAnyArgs().InitializeTestInstance(default!, default!, default);
        }
        finally
        {
            release.TrySetResult();
            context.FixtureCancellationReported.TrySetResult(true);
            await CaptureAsync(initialization);
            cleanup.End(context.InternalExecutableTest!);
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    [Test]
    public async Task CancellationAtTheDispatchYieldIsReportedBeforeCleanup()
    {
        using var cancellation = new CancellationTokenSource();
        var executor = Substitute.For<ITestExecutor, ITestInstanceExecutor>();
        var context = CreateFixtureContext(new CancellableInitializer(), executor, TestContext.Current!.ServiceProvider);
        var lifecycle = (ObjectLifecycleService)context.Services.GetService(typeof(ObjectLifecycleService))!;
        var cleanup = ((AfterHookPairTracker)context.Services.GetService(typeof(AfterHookPairTracker))!).FixtureCleanup;
        context.FixtureInitializationCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.FixtureCancellationReported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = SynchronizationContext.Current;
        var yield = new QueuedContinuation();
        Task initialization;
        try
        {
            SynchronizationContext.SetSynchronizationContext(yield);
            initialization = lifecycle.InitializeTestObjectsAsync(context, cancellation.Token);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        try
        {
            var resume = await yield.Continuation.Task.WaitAsync(HangTimeout);
            cancellation.Cancel();
            resume();
            await Assert.That(context.IsFixtureInitializationCancelled).IsTrue();
            await Assert.That(initialization.IsCompleted).IsFalse();
            context.FixtureCancellationReported.SetResult(true);
            var error = await CaptureAsync(initialization);
            await Assert.That(error).IsTypeOf<OperationCanceledException>();
            await ((ITestInstanceExecutor)executor).DidNotReceiveWithAnyArgs().InitializeTestInstance(default!, default!, default);
        }
        finally
        {
            context.FixtureCancellationReported.TrySetResult(true);
            cleanup.End(context.InternalExecutableTest!);
            context.RemoveFromRegistry();
            context.Dispose();
        }
    }

    private sealed class QueuedContinuation : SynchronizationContext
    {
        public TaskCompletionSource<Action> Continuation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (!Continuation.TrySetResult(() => callback(state))) base.Post(callback, state);
        }
    }

    private sealed class CancellableAttemptInitializer : CancellableInitializer, ITestAttemptInitializer
    {
        public bool IsInitialized => false;
        public Task? CurrentInitialization => null;
        public override Task InitializeAsync() => throw new InvalidOperationException("The attempt initializer should run.");
        public ValueTask InitializeForTestAttemptAsync(TestContext context, AbstractExecutableTest? test, CancellationToken cancellationToken) => new(WaitForCancellationAsync(cancellationToken));
    }

    private class CancellableInitializer : IAsyncInitializer
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Unwinding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public virtual Task InitializeAsync() => WaitForCancellationAsync(TestContext.Current!.Execution.CancellationToken);

        protected async Task WaitForCancellationAsync(CancellationToken cancellationToken)
        {
            Entered.SetResult();
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                Unwinding.SetResult();
                await Release.Task;
            }
        }
    }

    [Test]
    public async Task Cancelling_A_Waiting_Caller_Does_Not_Cancel_The_Initialization()
    {
        var fixture = new GatedInitializer();
        using var cancellationTokenSource = new CancellationTokenSource();
        var initializingCaller = ObjectInitializer.InitializeAsync(fixture).AsTask();
        var cancelledWaiter = ObjectInitializer.InitializeAsync(fixture, cancellationTokenSource.Token).AsTask();

        cancellationTokenSource.Cancel();

        await Assert.That(async () => await cancelledWaiter.WaitAsync(HangTimeout)).Throws<OperationCanceledException>();
        await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsFalse();

        fixture.Complete();
        await initializingCaller.WaitAsync(HangTimeout);
        await ObjectInitializer.InitializeAsync(fixture);

        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        await Assert.That(ObjectInitializer.IsInitialized(fixture)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Waiting_Continuations_Do_Not_Run_On_The_Initializing_Thread(bool cancellableWait)
    {
        // Arrange
        const int waiterCount = 4;
        using var fixture = new BlockingPrefixInitializer(completeSynchronously: true);
        using var cancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = cancellableWait ? cancellationTokenSource.Token : CancellationToken.None;
        // Compare Thread objects, not ManagedThreadId: once the dedicated thread exits, the runtime
        // can hand its ID to a thread-pool thread that then runs a correctly queued continuation.
        Thread? initializingThread = null;
        Task<Thread>[] waiters = [];

        // A dedicated thread cannot later pick up correctly queued waiter continuations.
        var initialization = Task.Factory.StartNew(() =>
        {
            initializingThread = Thread.CurrentThread;
            return ObjectInitializer.InitializeAsync(fixture).AsTask();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        async Task<Thread> ObserveContinuationAsync()
        {
            await ObjectInitializer.InitializeAsync(fixture, cancellationToken).ConfigureAwait(false);
            return Thread.CurrentThread;
        }

        // Act
        try
        {
            await fixture.PrefixEntered.Task.WaitAsync(HangTimeout);
            waiters = Enumerable.Range(0, waiterCount).Select(_ => ObserveContinuationAsync()).ToArray();
        }
        finally
        {
            fixture.ReleasePrefix();
            await initialization.WaitAsync(HangTimeout);
        }

        var continuationThreads = await Task.WhenAll(waiters).WaitAsync(HangTimeout);

        // Assert
        await Assert.That(continuationThreads.Length).IsEqualTo(waiterCount);
        await Assert.That(initializingThread).IsNotNull();
        foreach (var thread in continuationThreads)
        {
            await Assert.That(thread).IsNotSameReferenceAs(initializingThread);
        }
    }

    private static async Task<Exception?> CaptureAsync(Task task)
    {
        try
        {
            await task.WaitAsync(HangTimeout);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>
    /// Blocks inside the synchronous part of InitializeAsync (before its first await), like
    /// sync-over-async code in a third-party constructor would.
    /// </summary>
    private sealed class BlockingPrefixInitializer(bool completeSynchronously = false) : IAsyncInitializer, IDisposable
    {
        private readonly ManualResetEventSlim _prefixGate = new();
        private int _initializeCount;

        public TaskCompletionSource<bool> PrefixEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int InitializeCount => Volatile.Read(ref _initializeCount);

        public void ReleasePrefix() => _prefixGate.Set();

        public async Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializeCount);
            PrefixEntered.TrySetResult(true);
            _prefixGate.Wait(PrefixGateTimeout);
            if (!completeSynchronously)
            {
                await Task.Yield();
            }
        }

        public void Dispose() => _prefixGate.Dispose();
    }

    /// <summary>
    /// Suspends until <see cref="Complete"/> or <see cref="Fail"/> is called.
    /// </summary>
    private sealed class GatedInitializer(Action? onStart = null) : IAsyncInitializer
    {
        private readonly TaskCompletionSource<bool> _gate = new();
        private int _initializeCount;

        public int InitializeCount => Volatile.Read(ref _initializeCount);

        public void Complete() => _gate.SetResult(true);

        public void Fail(Exception exception) => _gate.SetException(exception);

        public async Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializeCount);
            onStart?.Invoke();
            await _gate.Task;
        }
    }

    private sealed class YieldingInitializer : IAsyncInitializer
    {
        private int _initializeCount;

        public int InitializeCount => Volatile.Read(ref _initializeCount);

        public async Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializeCount);
            await Task.Yield();
        }
    }

    private sealed class ThrowingInitializer(Exception exception, bool throwSynchronously) : IAsyncInitializer
    {
        private int _initializeCount;

        public int InitializeCount => Volatile.Read(ref _initializeCount);

        public Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializeCount);
            return throwSynchronously ? throw exception : ThrowAfterYieldAsync();
        }

        private async Task ThrowAfterYieldAsync()
        {
            await Task.Yield();
            throw exception;
        }
    }
}
