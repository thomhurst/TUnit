using System.Collections.Concurrent;
using System.Diagnostics;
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
    /// <param name="test">
    /// The test that needs the object, which is told when this call is what runs the initializer.
    /// Passed in because <see cref="TestContext.Current"/> can be another test's here: hooks
    /// replay the context they were captured in.
    /// </param>
    internal static ValueTask InitializeAsync(object? obj, CancellationToken cancellationToken = default, AbstractExecutableTest? test = null)
    {
        if (obj is ITestAttemptInitializer attemptInitializer && TestContext.Current is { } context)
        {
            // The token only stops this caller waiting, so it is not the owner's.
            var initialization = attemptInitializer.InitializeForTestAttemptAsync(context, test, CancellationToken.None);
            return cancellationToken.CanBeCanceled && !initialization.IsCompletedSuccessfully
                ? new ValueTask(initialization.AsTask().WaitAsync(cancellationToken))
                : initialization;
        }

        if (obj is not IAsyncInitializer asyncInitializer)
        {
            return default;
        }

        return InitializeCoreAsync(obj, asyncInitializer, cancellationToken, test);
    }

    // The test owns this fixture. Cancellation may stop its work, but disposal must wait for the
    // operation itself, including any asynchronous unwind after it observes cancellation.
    internal static ValueTask InitializeOwnedFixtureAsync(object fixture, TestContext context, CancellationToken cancellationToken)
    {
        if (fixture is ITestAttemptInitializer attemptInitializer)
        {
            return attemptInitializer.InitializeForTestAttemptAsync(context, test: null, cancellationToken);
        }

        return fixture is IAsyncInitializer initializer
            ? InitializeCoreAsync(fixture, initializer, CancellationToken.None, ownerToken: cancellationToken)
            : default;
    }

    /// <summary>
    /// Initializes a shared fixture ahead of the tests that need it. They get the same task, so they wait
    /// for this initialization and see its failure.
    /// </summary>
    internal static ValueTask InitializeEagerlyAsync(object fixture, CancellationToken cancellationToken)
        => fixture is IAsyncInitializer initializer ? InitializeCoreAsync(fixture, initializer, cancellationToken, isEager: true) : default;

    /// <summary>
    /// Calls the initializer, with the token if it accepts one. Use this instead of calling
    /// <see cref="IAsyncInitializer.InitializeAsync"/>, which ignores <see cref="ICancellableAsyncInitializer"/>.
    /// </summary>
    internal static Task InvokeAsync(IAsyncInitializer initializer, CancellationToken cancellationToken)
        => initializer is ICancellableAsyncInitializer cancellable
            ? cancellable.InitializeAsync(cancellationToken)
            : initializer.InitializeAsync();

    /// <summary>
    /// Waits for initialization that can still be using an object which is about to be disposed. Never fails.
    /// </summary>
    /// <remarks>
    /// Tests that end without needing their eager fixture leave its initialization running. Cancellation
    /// also ends the tests before an <see cref="ICancellableAsyncInitializer"/> has unwound. An initializer
    /// that takes no token cannot be stopped, so nothing waits for that one after cancellation. The objects
    /// inside this one count too, because they can use its resources until they have stopped. Those were
    /// recorded when they started, so this reads no properties and starts nothing.
    /// </remarks>
    internal static ValueTask WaitBeforeDisposalAsync(object obj)
    {
        var eager = SharedFixtureRegistry.GetEagerInitialization(obj) is { IsCompleted: false } eagerInitialization
            ? eagerInitialization
            : null;

        return eager is null && PendingCancellableInitialization(obj) is null && SharedFixtureRegistry.GetNestedInitializations(obj).Length == 0
            ? default
            : WaitAsync(obj, eager);

        static async ValueTask WaitAsync(object obj, Task? eager)
        {
            if (eager is not null)
            {
                await eager.ConfigureAwait(false);
            }

            // Only now: the object can have started while the eager initialization was running.
            await WaitForCancellableInitializationAsync(obj).ConfigureAwait(false);

            foreach (var nested in SharedFixtureRegistry.GetNestedInitializations(obj))
            {
                // WhenAny does not throw: the tests that needed the object report the failure.
                await Task.WhenAny(nested).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The initializations of the given objects that were started and that disposal must wait for, or
    /// <c>null</c> if there are none.
    /// </summary>
    internal static List<Task>? GetPendingCancellableInitializations(IEnumerable<object> objects)
    {
        List<Task>? pending = null;
        foreach (var obj in objects)
        {
            if (PendingCancellableInitialization(obj) is { } initialization)
            {
                (pending ??= []).Add(initialization);
            }
        }

        return pending;
    }

    /// <summary>
    /// Waits until an <see cref="ICancellableAsyncInitializer"/> that was started has returned, which can be
    /// after those that wait for it were cancelled. Never fails.
    /// </summary>
    internal static Task WaitForCancellableInitializationAsync(object obj)
        // WhenAny does not throw: the tests that needed the object report the failure.
        => PendingCancellableInitialization(obj) is { } initialization ? Task.WhenAny(initialization) : Task.CompletedTask;

    private static Task? PendingCancellableInitialization(object obj)
    {
        if (obj is not ICancellableAsyncInitializer)
        {
            return null;
        }

        // An attempt initializer keeps its own task, deduplicated per attempt, so it is not in InitializationTasks.
        var initialization = obj is ITestAttemptInitializer attemptInitializer
            ? attemptInitializer.CurrentInitialization
            : InitializationTasks.TryGetValue(obj, out var task) ? task : null;

        return initialization is { IsCompleted: false } ? initialization : null;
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
    }

    // Kept async (rather than returning the WaitAsync task as a ValueTask) so that an
    // OperationCanceledException thrown by InitializeAsync still completes callers' tasks as
    // Canceled, as it did before, instead of Faulted.
    private static async ValueTask InitializeCoreAsync(
        object obj,
        IAsyncInitializer asyncInitializer,
        CancellationToken cancellationToken,
        AbstractExecutableTest? test = null,
        CancellationToken ownerToken = default,
        bool isEager = false)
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
                test?.HasRunInitializers = true;
                // It gets the run's token, not this caller's, which can belong to one of several tests.
                var session = test?.Context?.ClassContext?.AssemblyContext?.TestSessionContext ?? TestSessionContext.Current;
                _ = RunInitializerAsync(asyncInitializer, completionSource, session, ownerToken, isEager);
            }
        }

        // Do NOT remove faulted tasks from the cache - subsequent callers get the same error
        // immediately. Removing and retrying can cause hangs when InitializeAsync partially
        // initialized resources (e.g. started ports/processes) that block re-initialization (#4715).
        // The cancellation token only stops this caller waiting; the initialization keeps running.
        await initializationTask.WaitAsync(cancellationToken);
    }

    private static async Task RunInitializerAsync(
        IAsyncInitializer asyncInitializer,
        TaskCompletionSource<bool> completionSource,
        TestSessionContext? session,
        CancellationToken ownerToken,
        bool isEager)
    {
        var exception = await InvokeAndRecordAsync(asyncInitializer, session, ownerToken, isEager).ConfigureAwait(false);

        if (exception is null)
        {
            completionSource.SetResult(true);
            return;
        }

        // SetException rather than SetCanceled, so callers get the original exception object -
        // including an OperationCanceledException thrown by InitializeAsync.
        completionSource.SetException(exception);

        // Cancelled callers have stopped waiting, so nothing else may observe the failure.
        _ = completionSource.Task.Exception;
    }

    /// <summary>
    /// Calls the initializer with the run's token, and records how long it took if the instance is shared.
    /// Use this where an initialization starts, not where a test waits for it, so it is recorded once.
    /// </summary>
    /// <returns>The exception that the initializer threw, if any.</returns>
    internal static async Task<Exception?> InvokeAndRecordAsync(
        IAsyncInitializer asyncInitializer,
        TestSessionContext? session,
        CancellationToken ownerToken = default,
        bool isEager = false)
    {
        var shared = session is null ? null : SharedFixtureRegistry.GetSharedType(asyncInitializer);
        var startTime = shared is null ? default : DateTimeOffset.UtcNow;
        var stopwatch = shared is null ? null : Stopwatch.StartNew();
        Exception? exception = null;

        try
        {
            await InvokeWithRunTokenAsync(asyncInitializer, session, ownerToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        if (shared is { } sharedType)
        {
            // Before the waiting tests continue, so they and later hooks can read it.
            await session!.AddFixtureInitializationAsync(new FixtureInitialization(
                asyncInitializer.GetType(), sharedType, isEager, startTime, stopwatch!.Elapsed, exception)).ConfigureAwait(false);
        }

        return exception;
    }

    private static async Task InvokeWithRunTokenAsync(IAsyncInitializer asyncInitializer, TestSessionContext? session, CancellationToken ownerToken)
    {
        var runToken = session?.RunCancellationToken ?? CancellationToken.None;

        if (asyncInitializer is not ICancellableAsyncInitializer || !ownerToken.CanBeCanceled || ownerToken == runToken)
        {
            await InvokeAsync(asyncInitializer, runToken).ConfigureAwait(false);
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ownerToken, runToken);
        await InvokeAsync(asyncInitializer, linked.Token).ConfigureAwait(false);
    }
}
