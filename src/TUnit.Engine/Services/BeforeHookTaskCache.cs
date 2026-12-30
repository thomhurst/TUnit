using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace TUnit.Engine.Services;

/// <summary>
/// Responsible for caching Before hook tasks to ensure they run only once.
/// Follows Single Responsibility Principle - only handles task caching.
/// </summary>
internal sealed class BeforeHookTaskCache
{
    // Cached Before hook tasks to ensure they run only once
    private readonly ConcurrentDictionary<Type, HookRun> _beforeClassRuns = new();
    private readonly ConcurrentDictionary<Assembly, HookRun> _beforeAssemblyRuns = new();
    private readonly HookRun _beforeTestSessionRun = new();

    /// <param name="startedHere">Whether this call started the hooks, rather than finding them started by another test.</param>
    public ValueTask GetOrCreateBeforeTestSessionTask(Func<CancellationToken, ValueTask> taskFactory, CancellationToken cancellationToken, out bool startedHere)
        => _beforeTestSessionRun.GetOrStart(
            static state => state.taskFactory(state.cancellationToken), (taskFactory, cancellationToken), out startedHere);

    /// <param name="startedHere">Whether this call started the hooks, rather than finding them started by another test.</param>
    public ValueTask GetOrCreateBeforeAssemblyTask(Assembly assembly, Func<Assembly, CancellationToken, ValueTask> taskFactory, CancellationToken cancellationToken, out bool startedHere)
        => GetRun(_beforeAssemblyRuns, assembly).GetOrStart(
            static state => state.taskFactory(state.assembly, state.cancellationToken), (taskFactory, assembly, cancellationToken), out startedHere);

    /// <param name="startedHere">Whether this call started the hooks, rather than finding them started by another test.</param>
    [UnconditionalSuppressMessage("Trimming", "IL2077",
        Justification = "Type parameter is annotated at the method boundary and the state passes it unchanged to ExecuteBeforeClassHooksAsync, which requires the same annotation.")]
    public ValueTask GetOrCreateBeforeClassTask(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)]
        Type testClass,
        HookExecutor hookExecutor,
        CancellationToken cancellationToken,
        out bool startedHere)
        => GetRun(_beforeClassRuns, testClass).GetOrStart(
            static state => state.hookExecutor.ExecuteBeforeClassHooksAsync(state.testClass, state.cancellationToken),
            (hookExecutor, testClass, cancellationToken), out startedHere);

    private static HookRun GetRun<TKey>(ConcurrentDictionary<TKey, HookRun> runs, TKey key) where TKey : notnull
        => runs.TryGetValue(key, out var run) ? run : runs.GetOrAdd(key, static _ => new HookRun());

    /// <summary>
    /// The hooks of one scope. The caller that starts them is the one that runs them, up to their first
    /// await, so the test that reports <c>startedHere</c> is the test that does the work.
    /// </summary>
    private sealed class HookRun
    {
        // One lock per scope: a hook that blocks holds up only the tests that need it anyway.
        private readonly Lock _lock = new();
        private volatile Task? _task;

        public ValueTask GetOrStart<TState>(Func<TState, ValueTask> start, TState state, out bool startedHere)
        {
            startedHere = false;

            if (_task is { } existingTask)
            {
                return new ValueTask(existingTask);
            }

            lock (_lock)
            {
                if (_task is not { } task)
                {
                    startedHere = true;
                    _task = task = start(state).AsTask();
                }

                return new ValueTask(task);
            }
        }
    }
}
