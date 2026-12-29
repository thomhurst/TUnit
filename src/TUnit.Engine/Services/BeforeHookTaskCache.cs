using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core.Data;

namespace TUnit.Engine.Services;

/// <summary>
/// Responsible for caching Before hook tasks to ensure they run only once.
/// Follows Single Responsibility Principle - only handles task caching.
/// </summary>
internal sealed class BeforeHookTaskCache
{
    // Cached Before hook tasks to ensure they run only once
    private readonly ThreadSafeDictionary<Type, Task> _beforeClassTasks = new();
    private readonly ThreadSafeDictionary<Assembly, Task> _beforeAssemblyTasks = new();
    private Task? _beforeTestSessionTask;
    private readonly Lock _testSessionLock = new();

    /// <param name="startedHere">Whether this call started the hooks, rather than finding them started by another test.</param>
    public ValueTask GetOrCreateBeforeTestSessionTask(Func<CancellationToken, ValueTask> taskFactory, CancellationToken cancellationToken, out bool startedHere)
    {
        startedHere = false;

        if (_beforeTestSessionTask != null)
        {
            return new ValueTask(_beforeTestSessionTask);
        }

        lock (_testSessionLock)
        {
            if (_beforeTestSessionTask == null)
            {
                startedHere = true;
                _beforeTestSessionTask = taskFactory(cancellationToken).AsTask();
            }
            return new ValueTask(_beforeTestSessionTask);
        }
    }

    /// <param name="startedHere">Whether this call started the hooks, rather than finding them started by another test.</param>
    public ValueTask GetOrCreateBeforeAssemblyTask(Assembly assembly, Func<Assembly, CancellationToken, ValueTask> taskFactory, CancellationToken cancellationToken, out bool startedHere)
    {
        startedHere = false;

        // Lock-free fast path avoids allocating a closure on the common cache-hit case.
        if (_beforeAssemblyTasks.TryGetValue(assembly, out var existingTask))
        {
            return new ValueTask(existingTask);
        }

        var started = false;
        var task = _beforeAssemblyTasks.GetOrAdd(assembly, a =>
        {
            started = true;
            return taskFactory(a, cancellationToken).AsTask();
        });
        startedHere = started;
        return new ValueTask(task);
    }

    /// <param name="startedHere">Whether this call started the hooks, rather than finding them started by another test.</param>
    [UnconditionalSuppressMessage("Trimming", "IL2077",
        Justification = "Type parameter is annotated at the method boundary and the closure invokes ExecuteBeforeClassHooksAsync which requires the same annotation.")]
    public ValueTask GetOrCreateBeforeClassTask(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)]
        Type testClass,
        HookExecutor hookExecutor,
        CancellationToken cancellationToken,
        out bool startedHere)
    {
        startedHere = false;

        // Lock-free fast path avoids allocating a closure on the common cache-hit case.
        if (_beforeClassTasks.TryGetValue(testClass, out var existingTask))
        {
            return new ValueTask(existingTask);
        }

        // ThreadSafeDictionary<,> internally uses Lazy<T> with ExecutionAndPublication,
        // guaranteeing single-execution per key without serializing unrelated classes
        // behind a shared lock.
        var started = false;
        var task = _beforeClassTasks.GetOrAdd(
            testClass,
            _ =>
            {
                started = true;
                return hookExecutor.ExecuteBeforeClassHooksAsync(testClass, cancellationToken).AsTask();
            });
        startedHere = started;
        return new ValueTask(task);
    }
}
