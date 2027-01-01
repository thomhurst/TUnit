using System.Collections.Concurrent;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Core.Services;

namespace TUnit.Core;

/// <summary>
/// Static facade for initializing objects that implement <see cref="IAsyncInitializer"/>.
/// Provides thread-safe, deduplicated initialization with explicit phase control.
/// </summary>
/// <remarks>
/// <para>
/// Use <see cref="InitializeForDiscoveryAsync"/> during test discovery - only <see cref="IAsyncDiscoveryInitializer"/> objects are initialized.
/// Use <see cref="InitializeAsync"/> during test execution - all <see cref="IAsyncInitializer"/> objects are initialized.
/// </para>
/// <para>
/// For dependency injection scenarios, use <see cref="ObjectInitializationService"/> directly.
/// </para>
/// </remarks>
internal static class ObjectInitializer
{
    // One task per object, published before any user code runs, so InitializeAsync is called
    // exactly once per object even under contention. No lock is held while InitializeAsync runs:
    // Lazy<Task> + ExecutionAndPublication ran its synchronous part under a lock, so every other
    // caller blocked a thread-pool thread until it finished, starving the pool when that part
    // blocked on async work itself (#6904).
    private static readonly ConcurrentDictionary<object, Task> InitializationTasks =
        new(Helpers.ReferenceEqualityComparer<object>.Instance);

    /// <summary>
    /// Initializes an object during the discovery phase.
    /// Only objects implementing IAsyncDiscoveryInitializer are initialized.
    /// Regular IAsyncInitializer objects are skipped (deferred to execution phase).
    /// Thread-safe with deduplication - safe to call multiple times.
    /// </summary>
    /// <param name="obj">The object to potentially initialize.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    internal static ValueTask InitializeForDiscoveryAsync(object? obj, CancellationToken cancellationToken = default)
    {
        // During discovery, only initialize IAsyncDiscoveryInitializer
        if (obj is not IAsyncDiscoveryInitializer asyncDiscoveryInitializer)
        {
            return default;
        }

        return InitializeCoreAsync(obj, asyncDiscoveryInitializer, cancellationToken);
    }

    /// <summary>
    /// Initializes an object during the execution phase.
    /// All objects implementing IAsyncInitializer are initialized.
    /// Thread-safe with deduplication - safe to call multiple times.
    /// </summary>
    /// <param name="obj">The object to potentially initialize.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    internal static ValueTask InitializeAsync(object? obj, CancellationToken cancellationToken = default)
    {
        if (obj is ITestAttemptInitializer attemptInitializer && TestContext.Current is { } context)
        {
            var initialization = attemptInitializer.InitializeForTestAttemptAsync(context, cancellationToken);
            return cancellationToken.CanBeCanceled && !initialization.IsCompletedSuccessfully
                ? new ValueTask(initialization.AsTask().WaitAsync(cancellationToken))
                : initialization;
        }

        if (obj is not IAsyncInitializer asyncInitializer)
        {
            return default;
        }

        return InitializeCoreAsync(obj, asyncInitializer, cancellationToken);
    }

    // The test owns this fixture. Cancellation may stop its work, but disposal must wait for the
    // operation itself, including any asynchronous unwind after it observes cancellation.
    internal static ValueTask InitializeOwnedFixtureAsync(object fixture, TestContext context, CancellationToken cancellationToken)
    {
        if (fixture is ITestAttemptInitializer attemptInitializer)
        {
            return attemptInitializer.InitializeForTestAttemptAsync(context, cancellationToken);
        }

        return fixture is IAsyncInitializer initializer ? InitializeCoreAsync(fixture, initializer, CancellationToken.None) : default;
    }

    /// <summary>
    /// Checks if an object has been successfully initialized by ObjectInitializer.
    /// </summary>
    /// <param name="obj">The object to check.</param>
    /// <returns>True if the object has been initialized successfully; otherwise, false.</returns>
    /// <remarks>
    /// Returns false if the object is null, not an <see cref="IAsyncInitializer"/>,
    /// has not been initialized yet, or if initialization failed.
    /// </remarks>
    internal static bool IsInitialized(object? obj)
    {
        if (obj is ITestAttemptInitializer attemptInitializer)
        {
            return attemptInitializer.IsInitialized;
        }

        if (obj is not IAsyncInitializer)
        {
            return false;
        }

        // Use Status == RanToCompletion to ensure we don't return true for pending or failed initializations
        // (IsCompletedSuccessfully is not available in netstandard2.0)
        return InitializationTasks.TryGetValue(obj, out var initializationTask) &&
               initializationTask.Status == TaskStatus.RanToCompletion;
    }

    /// <summary>
    /// Clears the initialization cache.
    /// </summary>
    /// <remarks>
    /// Called at the end of a test session to release resources.
    /// </remarks>
    internal static void ClearCache()
    {
        InitializationTasks.Clear();
        InitializationEnded.Clear();
    }

    /// <summary>
    /// Whether <paramref name="obj"/> is initialized once for every test that uses it, so a
    /// test can wait for another test's initialization of it.
    /// </summary>
    internal static bool IsInitializedOnce(object obj)
        => obj is IAsyncInitializer and not ITestAttemptInitializer;

    /// <summary>
    /// The initialization of <paramref name="obj"/>, or <c>null</c> when nobody has started it.
    /// </summary>
    internal static Task? GetInitialization(object obj)
        => InitializationTasks.TryGetValue(obj, out var initializationTask) ? initializationTask : null;

    /// <summary>
    /// Completes when the initialization of <paramref name="obj"/> ends, however it ends, also
    /// when nobody has started it yet.
    /// </summary>
    internal static Task WhenInitializationEnds(object obj)
    {
        var ended = InitializationEnded.GetOrAdd(obj, static _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));

        // Started before the signal was published: the initializer may have missed it.
        if (InitializationTasks.TryGetValue(obj, out var initializationTask))
        {
            initializationTask.ContinueWith(static (_, state) =>
                {
                    var (initialized, signal) = ((object, TaskCompletionSource<bool>)) state!;
                    signal.TrySetResult(true);
                    ((ICollection<KeyValuePair<object, TaskCompletionSource<bool>>>) InitializationEnded).Remove(new(initialized, signal));
                },
                (obj, ended), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return ended.Task;
    }

    // Signals for WhenInitializationEnds, created only when a test waits for an object and
    // removed once they are set, so they hold no object after its initialization.
    private static readonly ConcurrentDictionary<object, TaskCompletionSource<bool>> InitializationEnded =
        new(Helpers.ReferenceEqualityComparer<object>.Instance);

    // Kept async (rather than returning the WaitAsync task as a ValueTask) so that an
    // OperationCanceledException thrown by InitializeAsync still completes callers' tasks as
    // Canceled, as it did before, instead of Faulted.
    private static async ValueTask InitializeCoreAsync(
        object obj,
        IAsyncInitializer asyncInitializer,
        CancellationToken cancellationToken)
    {
        if (!InitializationTasks.TryGetValue(obj, out var initializationTask))
        {
            // Waiting tests must not run inline on the thread that completes initialization.
            var completionSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            initializationTask = InitializationTasks.GetOrAdd(obj, completionSource.Task);

            if (ReferenceEquals(initializationTask, completionSource.Task))
            {
                // Only the caller that published the task runs InitializeAsync - inline up to its
                // first await, as before, but with no lock held (#6904).
                _ = RunInitializerAsync(asyncInitializer, completionSource);
            }
        }

        // Do NOT remove faulted tasks from the cache - subsequent callers get the same error
        // immediately. Removing and retrying can cause hangs when InitializeAsync partially
        // initialized resources (e.g. started ports/processes) that block re-initialization (#4715).
        // The cancellation token only stops this caller waiting; the initialization keeps running.
        await initializationTask.WaitAsync(cancellationToken);
    }

    private static async Task RunInitializerAsync(IAsyncInitializer asyncInitializer, TaskCompletionSource<bool> completionSource)
    {
        try
        {
            await asyncInitializer.InitializeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // SetException rather than SetCanceled, so callers get the original exception object -
            // including an OperationCanceledException thrown by InitializeAsync.
            completionSource.SetException(ex);
            SignalEnded(asyncInitializer);
            return;
        }

        completionSource.SetResult(true);
        SignalEnded(asyncInitializer);
    }

    private static void SignalEnded(object obj)
    {
        if (InitializationEnded.TryRemove(obj, out var ended))
        {
            ended.TrySetResult(true);
        }
    }
}
