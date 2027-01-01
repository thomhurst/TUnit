using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core;
using TUnit.Core.Data;
using TUnit.Engine.Scheduling;

namespace TUnit.Engine.Services;

/// <summary>
/// Responsible for caching Before hook tasks to ensure they run only once.
/// Follows Single Responsibility Principle - only handles task caching.
/// </summary>
internal sealed class BeforeHookTaskCache : IScopeOpenings
{
    // Cached Before hook tasks to ensure they run only once
    private readonly ThreadSafeDictionary<Type, Task> _beforeClassTasks = new();
    private readonly ThreadSafeDictionary<Assembly, Task> _beforeAssemblyTasks = new();
    private Task? _beforeTestSessionTask;
    private readonly Lock _testSessionLock = new();

    // Who waits for a class's or assembly's Before hooks to end, possibly before they start.
    private readonly ConcurrentDictionary<object, TaskCompletionSource<bool>> _openingEnded = new();

    public ValueTask GetOrCreateBeforeTestSessionTask(Func<CancellationToken, ValueTask> taskFactory, CancellationToken cancellationToken)
    {
        if (_beforeTestSessionTask != null)
        {
            return new ValueTask(_beforeTestSessionTask);
        }

        lock (_testSessionLock)
        {
            if (_beforeTestSessionTask == null)
            {
                _beforeTestSessionTask = taskFactory(cancellationToken).AsTask();
            }
            return new ValueTask(_beforeTestSessionTask);
        }
    }

    public ValueTask GetOrCreateBeforeAssemblyTask(Assembly assembly, Func<Assembly, CancellationToken, ValueTask> taskFactory, CancellationToken cancellationToken)
    {
        // Lock-free fast path avoids allocating a closure on the common cache-hit case.
        if (_beforeAssemblyTasks.TryGetValue(assembly, out var existingTask))
        {
            return new ValueTask(existingTask);
        }

        var task = _beforeAssemblyTasks.GetOrAdd(assembly, a => taskFactory(a, cancellationToken).AsTask());
        SignalWhenEnded(assembly, task);
        return new ValueTask(task);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2077",
        Justification = "Type parameter is annotated at the method boundary and the closure invokes ExecuteBeforeClassHooksAsync which requires the same annotation.")]
    public ValueTask GetOrCreateBeforeClassTask(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)]
        Type testClass,
        HookExecutor hookExecutor,
        CancellationToken cancellationToken)
    {
        // Lock-free fast path avoids allocating a closure on the common cache-hit case.
        if (_beforeClassTasks.TryGetValue(testClass, out var existingTask))
        {
            return new ValueTask(existingTask);
        }

        // ThreadSafeDictionary<,> internally uses Lazy<T> with ExecutionAndPublication,
        // guaranteeing single-execution per key without serializing unrelated classes
        // behind a shared lock.
        var task = _beforeClassTasks.GetOrAdd(
            testClass,
            _ => hookExecutor.ExecuteBeforeClassHooksAsync(testClass, cancellationToken).AsTask());
        SignalWhenEnded(testClass, task);
        return new ValueTask(task);
    }

    /// <summary>
    /// The Before(Class) hooks of a test class (key: its <see cref="Type"/>) or the
    /// Before(Assembly) hooks of an assembly, once a test started them; any other scope is a
    /// shared fixture.
    /// </summary>
    public Task? Opening(object scope) => scope switch
    {
        Type testClass => _beforeClassTasks.TryGetValue(testClass, out var task) ? task : null,
        Assembly assembly => _beforeAssemblyTasks.TryGetValue(assembly, out var task) ? task : null,
        _ => ObjectInitializer.GetInitialization(scope),
    };

    public Task WhenOpeningEnds(object scope)
    {
        if (scope is not (Type or Assembly))
        {
            return ObjectInitializer.WhenInitializationEnds(scope);
        }

        var ended = _openingEnded.GetOrAdd(scope, static _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));

        // Either this sees the task, or the test creating it sees the waiter (SignalWhenEnded).
        if (Opening(scope) is { } opening)
        {
            SignalWhenEnded(scope, opening);
        }

        return ended.Task;
    }

    private void SignalWhenEnded(object scope, Task opening)
    {
        if (!_openingEnded.TryGetValue(scope, out var ended) || ended.Task.IsCompleted)
        {
            return;
        }

        _ = opening.ContinueWith(
            static (_, state) => ((TaskCompletionSource<bool>) state!).TrySetResult(true),
            ended,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
