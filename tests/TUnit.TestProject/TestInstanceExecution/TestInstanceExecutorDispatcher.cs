using System.Collections.Concurrent;
using TUnit.Core.Interfaces;

namespace TUnit.TestProject.TestInstanceExecution;

// A framework-independent stand-in for a UI dispatcher. Each logical test owns one
// thread, including all retry attempts, until its final registration cleanup.
public sealed class TestInstanceExecutorDispatcher : ITestExecutor, ITestInstancePropertyExecutor, ITestRegisteredEventReceiver
{
    public int Order => 0;

    public ValueTask OnTestRegistered(TestRegisteredContext context)
    {
        var state = new TestInstanceExecutorState(context.TestContext);
        context.StateBag.AddOrUpdate(TestInstanceExecutorState.Key, state, (_, _) =>
            throw new InvalidOperationException("The executor was registered twice for one test."));
        state.Record("registration");

        // Factories may subscribe later. Their ordinary cleanup must finish before
        // the execution environment is released, irrespective of subscription time.
        context.RegisterCleanup(async () =>
        {
            state.Record("registration:cleanup");
            if (state.Dispatcher is { } dispatcher)
            {
                await dispatcher.DisposeAsync();
            }
            state.CleanupFinished = true;
        });
        return default;
    }

    public async ValueTask<object> CreateTestInstance(TestContext context, Func<ValueTask<object>> action, CancellationToken cancellationToken)
    {
        var state = TestInstanceExecutorState.For(context);
        CheckSessionToken(context, cancellationToken);
        state.Record("executor:create");
        state.Dispatcher ??= new TestInstanceExecutorSynchronizationContext(state);
        return await state.Dispatcher.InvokeAsync(async () =>
        {
            var instance = await action();
            state.Instances.Enqueue(instance);
            if (state.FailureStage == TestInstanceExecutorFailureStage.AfterConstruction && state.Instances.Count == 1)
            {
                throw new InvalidOperationException("Intentional executor failure after the native factory returned.");
            }
            return instance;
        });
    }

    public ValueTask SetTestInstanceProperties(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken) =>
        Execute(context, "executor:properties", action, cancellationToken);

    public ValueTask<object?> GetTestInstanceProperty(TestContext context, Func<object?> action, CancellationToken cancellationToken)
    {
        CheckSessionToken(context, cancellationToken);
        return TestInstanceExecutorState.For(context).Dispatcher!.InvokeAsync(() => new ValueTask<object?>(action()));
    }

    public ValueTask InitializeTestInstance(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken) =>
        Execute(context, "executor:initialize", action, cancellationToken);

    public ValueTask DisposeTestInstance(TestContext context, Func<ValueTask> action, CancellationToken cancellationToken) =>
        Execute(context, "executor:dispose", action, cancellationToken);

    public ValueTask ExecuteTest(TestContext context, Func<ValueTask> action) =>
        Execute(context, "executor:body", action);

    private static void CheckSessionToken(TestContext context, CancellationToken token) =>
        TestInstanceExecutorState.Require(token.CanBeCanceled && token == context.ClassContext.AssemblyContext.TestSessionContext.SessionCancellationToken,
            "The lifecycle hook did not receive the session cancellation token.");

    private static ValueTask Execute(TestContext context, string phase, Func<ValueTask> action, CancellationToken? lifecycleToken = null)
    {
        var state = TestInstanceExecutorState.For(context);
        if (lifecycleToken is { } token) CheckSessionToken(context, token);
        state.Record(phase);
        return state.Dispatcher!.InvokeAsync(action);
    }
}

internal sealed class TestInstanceExecutorState(TestContext context)
{
    internal const string Key = nameof(TestInstanceExecutorState);
    internal readonly ConcurrentQueue<string> Events = new();
    internal readonly ConcurrentQueue<object> Instances = new();
    internal readonly TestContext Context = context;
    internal TestInstanceExecutorSynchronizationContext? Dispatcher;
    internal bool CleanupFinished;
    internal object? Factory;
    internal object? FactoryResult;
    internal object? ConstructorArgument;
    internal TestInstanceExecutorFailureStage? FailureStage;

    internal static TestInstanceExecutorState For(TestContext context) =>
        (TestInstanceExecutorState)context.StateBag.Items[Key]!;

    internal static TestInstanceExecutorState Current => For(TestContext.Current!);

    internal static TestInstanceExecutorState[] ForClass<T>() => TestDiscoveryContext.Current!.AllTests
        .Where(context => context.Metadata.TestDetails.ClassType == typeof(T))
        .Select(For)
        .ToArray();

    internal int Count(string phase) => Events.Count(value => value == phase);

    internal void Record(string phase) => Events.Enqueue(phase);

    internal void CheckThread(string phase)
    {
        Require(ReferenceEquals(SynchronizationContext.Current, Dispatcher), $"{phase}: synchronization context changed.");
        Require(Environment.CurrentManagedThreadId == Dispatcher!.ThreadId, $"{phase}: thread changed.");
        Require(ReferenceEquals(TestContext.Current, Context), $"{phase}: TestContext changed.");
        Record(phase);
    }

    internal static void CheckOutsideDispatcher(string phase) => Require(
        SynchronizationContext.Current is not TestInstanceExecutorSynchronizationContext,
        $"{phase}: a dependency was dispatched as though it were the test class.");

    internal static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

internal sealed class TestInstanceExecutorSynchronizationContext : SynchronizationContext, IAsyncDisposable
{
    private readonly BlockingCollection<WorkItem> _queue = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TestInstanceExecutorSynchronizationContext(TestInstanceExecutorState state)
    {
        var thread = new Thread(Pump)
        {
            IsBackground = true,
            Name = $"Instance executor: {state.Context.Metadata.TestDetails.TestName}"
        };
        ThreadId = thread.ManagedThreadId;
        // Only individual operations flow their caller's context. The pump itself
        // must not inherit the first test attempt's ambient state.
        using (ExecutionContext.SuppressFlow())
        {
            thread.Start();
        }
    }

    internal int ThreadId { get; }
    internal bool Stopped => _stopped.Task.IsCompletedSuccessfully;

    public override void Post(SendOrPostCallback callback, object? state) =>
        _queue.Add(new WorkItem(callback, state, ExecutionContext.Capture()));

    internal async ValueTask InvokeAsync(Func<ValueTask> action)
    {
        await InvokeAsync(async () =>
        {
            await action();
            return true;
        });
    }

    internal ValueTask<T> InvokeAsync<T>(Func<ValueTask<T>> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try
            {
                completion.SetResult(await action());
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, null);
        return new ValueTask<T>(completion.Task);
    }

    private void Pump()
    {
        try
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                if (item.ExecutionContext is { } executionContext)
                {
                    ExecutionContext.Run(executionContext, _ => Run(item), null);
                }
                else
                {
                    Run(item);
                }
            }
            _stopped.SetResult();
        }
        catch (Exception exception)
        {
            _stopped.SetException(exception);
        }
    }

    private void Run(WorkItem item)
    {
        SetSynchronizationContext(this);
        try
        {
            item.Callback(item.State);
        }
        finally
        {
            SetSynchronizationContext(null);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.CompleteAdding();
        await _stopped.Task;
        _queue.Dispose();
    }

    private readonly record struct WorkItem(SendOrPostCallback Callback, object? State, ExecutionContext? ExecutionContext);
}
