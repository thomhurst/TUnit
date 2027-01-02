using System.Collections.Concurrent;
using System.Diagnostics;
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;
using TUnit.Core.Settings;
using TUnit.Core.Tracking;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Services;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Executes individual tests for the scheduler
/// Integrates with SingleTestExecutor and handles message bus communication and fail-fast logic
/// </summary>
public sealed class TestRunner
{
    internal const string FailFastSkipReason = "Test was not run because --fail-fast stopped the test run after a failure";

    private readonly ITestCoordinator _testCoordinator;
    private readonly bool _isFailFastEnabled;
    private readonly CancellationTokenSource _failFastCancellationSource;
    private readonly TUnitFrameworkLogger _logger;
    private readonly ObjectTracker _objectTracker;
    private readonly ParallelLimitLockProvider _parallelLimitLockProvider;
    private readonly NotInParallelLock _notInParallelLock;
    private readonly MaxParallelismLimiter _maxParallelismLimiter;

    internal TestRunner(
        ITestCoordinator testCoordinator,
        bool isFailFastEnabled,
        CancellationTokenSource failFastCancellationSource,
        TUnitFrameworkLogger logger,
        ObjectTracker objectTracker,
        ParallelLimitLockProvider parallelLimitLockProvider,
        NotInParallelLock notInParallelLock,
        MaxParallelismLimiter maxParallelismLimiter)
    {
        _testCoordinator = testCoordinator;
        _isFailFastEnabled = isFailFastEnabled;
        _failFastCancellationSource = failFastCancellationSource;
        _logger = logger;
        _objectTracker = objectTracker;
        _parallelLimitLockProvider = parallelLimitLockProvider;
        _notInParallelLock = notInParallelLock;
        _maxParallelismLimiter = maxParallelismLimiter;
        ConstraintKeyGate = new ConstraintKeyGate(maxParallelismLimiter);
        _isRegistered = test => _executingTests.ContainsKey(test.TestId);
    }

    /// <summary>
    /// The session's <c>[NotInParallel("key")]</c> keys, shared with the keyed scheduler.
    /// </summary>
    internal ConstraintKeyGate ConstraintKeyGate { get; }

    // Dedup ledger for tests involved in dependency relationships. Entries are intentionally
    // retained for the session: a late dependency lookup must still observe the in-flight or
    // completed TCS. Session-scoped lifetime bounds growth to O(test count).
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _executingTests = new();
    private Exception? _firstFailFastException;

    internal int ExecutingTestsCount => _executingTests.Count;

    // Whether a flow has registered the test in the ledger: it then holds the test's keys,
    // or has finished.
    private readonly Func<AbstractExecutableTest, bool> _isRegistered;

    public ValueTask ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
        => ExecuteTestAsync(test, slotOwner: null, cancellationToken);

    /// <param name="test">The test to run.</param>
    /// <param name="slotOwner">
    /// The test whose scheduler worker took the parallel slot this call runs in: the test
    /// itself, or the test that reached it as a dependency. <c>null</c> when no slot was taken.
    /// The slot is given back while this call waits for a [ParallelLimiter] or for a test
    /// that is already running.
    /// </param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <param name="observeSlotWait">Records a queued reacquisition while this call still holds constraint keys.</param>
    /// <param name="heldKeys">
    /// The constraint keys this flow already holds for the test and its dependencies, or
    /// <c>null</c>. A keyed test reached without them takes them before it runs.
    /// </param>
    internal ValueTask ExecuteTestAsync(AbstractExecutableTest test, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait = null, IReadOnlyList<string>? heldKeys = null)
    {
        if (test is DeferredEnumerationExecutableTest { ExpansionCompletedWithoutChildren: true })
        {
            return default;
        }

        if (!test.RequiresExecutionDedup)
        {
            if (test.ExecutionTask is { } executionTask)
            {
                return AwaitRunningTestAsync(executionTask, slotOwner, cancellationToken, observeSlotWait);
            }

            return ExecuteTestInternalAsync(test, slotOwner, cancellationToken, observeSlotWait, heldKeys, lease: null);
        }

        return ExecuteTestWithDependenciesAsync(test, slotOwner, cancellationToken, observeSlotWait, heldKeys);
    }

    internal ValueTask ExecuteTestWithoutExecutionTaskAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
        => ExecuteTestWithoutExecutionTaskAsync(test, slotOwner: null, cancellationToken);

    internal ValueTask ExecuteTestWithoutExecutionTaskAsync(AbstractExecutableTest test, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait = null, IReadOnlyList<string>? heldKeys = null)
    {
        if (!test.RequiresExecutionDedup)
        {
            return ExecuteTestInternalAsync(test, slotOwner, cancellationToken, observeSlotWait, heldKeys, lease: null);
        }

        return ExecuteTestWithDependenciesAsync(test, slotOwner, cancellationToken, observeSlotWait, heldKeys);
    }

    private ValueTask ExecuteTestWithDependenciesAsync(AbstractExecutableTest test, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait, IReadOnlyList<string>? heldKeys)
    {
        if (_executingTests.TryGetValue(test.TestId, out var existingTcs))
        {
            return AwaitRunningTestAsync(existingTcs.Task, slotOwner, cancellationToken, observeSlotWait);
        }

        // A keyed test reached here as a dependency bypassed the keyed scheduler, so it takes
        // its keys now: those of its whole dependency subtree, before it is registered below.
        // A flow that holds keys then never waits for more, and a flow waiting for keys owns
        // no ledger entry another flow could be waiting on, so neither can deadlock.
        var missingKeys = GetMissingKeys(test, heldKeys);
        if (missingKeys is not null)
        {
            return TakeKeysThenExecuteAsync(test, missingKeys, slotOwner, cancellationToken, observeSlotWait, heldKeys);
        }

        return RegisterAndExecuteAsync(test, slotOwner, cancellationToken, observeSlotWait, heldKeys, lease: null);
    }

    /// <summary>
    /// The keys of <paramref name="test"/> and of the dependencies a flow running it would
    /// still run inline: not those of a dependency another flow has already started.
    /// </summary>
    internal IReadOnlyList<string> GetUnstartedSubtreeKeys(AbstractExecutableTest test)
        => ConstraintKeyGate.GetUnstartedSubtreeKeys(test, _isRegistered);

    private IReadOnlyList<string>? GetMissingKeys(AbstractExecutableTest test, IReadOnlyList<string>? heldKeys)
    {
        var subtreeKeys = ConstraintKeyGate.GetSubtreeKeys(test);
        if (subtreeKeys.Count == 0 || ContainsAll(heldKeys, subtreeKeys))
        {
            return null;
        }

        // A dependency that another flow already started (or finished) is awaited, not run
        // here, so its keys are not needed: an unkeyed test must not wait behind a keyed
        // test for the key of a dependency that has already passed.
        var neededKeys = GetUnstartedSubtreeKeys(test);

        List<string>? missing = null;
        foreach (var key in neededKeys)
        {
            if (heldKeys is null || !Contains(heldKeys, key))
            {
                (missing ??= []).Add(key);
            }
        }

        return missing;
    }

    private static bool ContainsAll(IReadOnlyList<string>? heldKeys, IReadOnlyList<string> keys)
    {
        if (heldKeys is null || heldKeys.Count == 0)
        {
            return false;
        }

        foreach (var key in keys)
        {
            if (!Contains(heldKeys, key))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Contains(IReadOnlyList<string> keys, string key)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (string.Equals(keys[i], key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private async ValueTask TakeKeysThenExecuteAsync(AbstractExecutableTest test, IReadOnlyList<string> keys, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait, IReadOnlyList<string>? heldKeys)
    {
        try
        {
            await TakeKeysAsync(test, keys, slotOwner, cancellationToken, observeSlotWait).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // As in ExecuteTestInternalAsync: a test the cancelled run never started is not a
            // failure, and the scheduler reports it once the run winds down (#7119).
            if (!test.HasStartedExecution)
            {
                await CleanupUnstartedTestAsync(test).ConfigureAwait(false);
            }

            return;
        }

        var lease = new ConstraintKeyLease(ConstraintKeyGate, keys);
        try
        {
            await RegisterAndExecuteAsync(test, slotOwner, cancellationToken, observeSlotWait, Concat(heldKeys, keys), lease).ConfigureAwait(false);
        }
        finally
        {
            lease.Release();
        }
    }

    private async ValueTask TakeKeysAsync(AbstractExecutableTest test, IReadOnlyList<string> keys, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait)
    {
        var taking = ConstraintKeyGate.TakeAsync(test.TestId, keys, priority: 0, cancellationToken);
        if (!taking.IsCompleted)
        {
            // Keys are taken before a slot, as the keyed scheduler takes them: a slot holder
            // must never wait for keys, so the slot is given back for the wait.
            var gaveSlotBack = _maxParallelismLimiter.TryGiveSlotBack(slotOwner);
            if (gaveSlotBack)
            {
                _maxParallelismLimiter.BeginDependencyWait(slotOwner);
            }

            try
            {
                await taking.ConfigureAwait(false);
            }
            finally
            {
                if (gaveSlotBack)
                {
                    _maxParallelismLimiter.EndDependencyWait(slotOwner);
                }
            }

            if (gaveSlotBack)
            {
                // The keys are released if this throws: the caller has not leased them yet.
                try
                {
                    await _maxParallelismLimiter.TakeSlotAgainAsync(slotOwner!, cancellationToken, observeSlotWait).ConfigureAwait(false);
                }
                catch
                {
                    ConstraintKeyGate.Release(keys);
                    throw;
                }
            }
        }
        else
        {
            await taking.ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<string> Concat(IReadOnlyList<string>? first, IReadOnlyList<string> second)
    {
        if (first is null || first.Count == 0)
        {
            return second;
        }

        var all = new string[first.Count + second.Count];
        for (var i = 0; i < first.Count; i++) all[i] = first[i];
        for (var i = 0; i < second.Count; i++) all[first.Count + i] = second[i];
        return all;
    }

    private ValueTask RegisterAndExecuteAsync(AbstractExecutableTest test, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait, IReadOnlyList<string>? heldKeys, ConstraintKeyLease? lease)
    {
        if (_executingTests.TryGetValue(test.TestId, out var existingTcs))
        {
            return AwaitRunningTestAsync(existingTcs.Task, slotOwner, cancellationToken, observeSlotWait);
        }
        // Continuations may re-enter scheduling paths; keep them off the thread
        // that publishes ledger completion.
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        existingTcs = _executingTests.GetOrAdd(test.TestId, tcs);

        if (existingTcs != tcs)
        {
            return AwaitRunningTestAsync(existingTcs.Task, slotOwner, cancellationToken, observeSlotWait);
        }

        // Skip the extra async state machine that a wrapper method would create. Start the
        // inner ValueTask, fast-path synchronous completion into the TCS, and otherwise fall
        // back to a minimal async helper that mirrors the outcome onto the TCS without
        // allocating a Task via AsTask().
        var innerTask = ExecuteTestInternalAsync(test, slotOwner, cancellationToken, observeSlotWait, heldKeys, lease);

        if (innerTask.IsCompletedSuccessfully)
        {
            tcs.SetResult(true);
            return default;
        }

        return WrapAsync(innerTask, tcs);
    }

    /// <summary>
    /// Waits for a test that another flow is running. That test may itself be waiting for a
    /// parallel slot, so the caller's slot is given back for the wait: holding it could leave
    /// every slot with a test that waits for one.
    /// </summary>
    private ValueTask AwaitRunningTestAsync(Task execution, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait)
    {
        if (execution.IsCompleted || !_maxParallelismLimiter.TryGiveSlotBack(slotOwner))
        {
            return new ValueTask(execution);
        }

        return AwaitWithoutSlotAsync(execution, slotOwner!, cancellationToken, observeSlotWait);
    }

    private async ValueTask AwaitWithoutSlotAsync(Task execution, AbstractExecutableTest slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait)
    {
        // This test's worker is busy without a slot from here. Its lane has as many workers
        // as there are slots, so it is told to start another: the slot that was given back
        // would otherwise stay free while the lane still has tests queued.
        _maxParallelismLimiter.BeginDependencyWait(slotOwner);

        try
        {
            await execution.ConfigureAwait(false);
        }
        finally
        {
            _maxParallelismLimiter.EndDependencyWait(slotOwner);
            await _maxParallelismLimiter.TakeSlotAgainAsync(slotOwner, cancellationToken, observeSlotWait).ConfigureAwait(false);
        }
    }

    private static async ValueTask WrapAsync(ValueTask inner, TaskCompletionSource<bool> tcs)
    {
        try
        {
            await inner.ConfigureAwait(false);
            tcs.SetResult(true);
        }
        catch (Exception ex)
        {
            tcs.SetException(ex);
            throw;
        }
    }

    private async ValueTask ExecuteTestInternalAsync(AbstractExecutableTest test, AbstractExecutableTest? slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait, IReadOnlyList<string>? heldKeys, ConstraintKeyLease? lease)
    {
        try
        {
            // First, execute all dependencies recursively (without holding the limiter
            // semaphore — avoids deadlocks in dependency chains sharing a limiter).
            var heldSlot = slotOwner is { HoldsParallelSlot: true };
            foreach (var dependency in test.Dependencies)
            {
                await ExecuteTestAsync(dependency.Test, slotOwner, cancellationToken, observeSlotWait, heldKeys).ConfigureAwait(false);

                if (dependency.Test.State != TestState.Passed && !dependency.ProceedOnFailure)
                {
                    // Use the coordinator's early-skip path so tracked objects, row scopes,
                    // completion accounting and context resources follow the normal cleanup path.
                    if (string.IsNullOrEmpty(test.Context.SkipReason))
                    {
                        test.Context.SkipReason = "Skipped due to failed dependencies";
                    }
                    break;
                }

                // A dependency run inline gives this flow's slot back while it waits for shared
                // work, and keeps none if the run is cancelled meanwhile. A test that would still
                // run is then left unstarted, like the tests the cancelled run never started.
                if (heldSlot && !slotOwner!.HoldsParallelSlot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            // The dependencies are done, so only this test's own keys are still needed.
            lease?.KeepOnly(test.ConstraintKeys);

            // Acquired here (not in the scheduler) so the limit is enforced
            // regardless of entry point — scheduler or dependency recursion.
            ParallelLimitLock? acquiredLimiter = null;
            var enteredLimiter = false;
            try
            {
                if (test.Context.ParallelLimiter is { } parallelLimiter)
                {
                    var limiter = _parallelLimitLockProvider.GetLock(parallelLimiter);

                    // A zero timeout never waits: the task is already complete, with false
                    // when the limiter is full.
                    if (!await limiter.TryEnterAsync(cancellationToken).ConfigureAwait(false))
                    {
                        // The parallel slot goes to a test that can run while this one waits
                        // (#7890). It is taken again before the global [NotInParallel] lock
                        // below, so that a test does not keep others out while it waits.
                        var gaveSlotBack = _maxParallelismLimiter.TryGiveSlotBack(slotOwner);

                        // Counted as waiting for the limiter, which is how adaptive
                        // parallelism knows that this limit holds tests back.
                        var entering = limiter.EnterAsync(cancellationToken);
                        var constraintWait = entering.IsCompleted ? null
                            : _maxParallelismLimiter.Report?.Wait(ConstraintReport.LimiterName(limiter), test.TestId);
                        var counted = limiter.BeginWait(entering);

                        try
                        {
                            await entering.ConfigureAwait(false);
                        }
                        finally
                        {
                            constraintWait?.Dispose();
                            limiter.EndWait(counted);
                        }

                        acquiredLimiter = limiter;
                        _maxParallelismLimiter.Report?.LimiterChanged(limiter);

                        if (gaveSlotBack)
                        {
                            await _maxParallelismLimiter.TakeSlotAgainAsync(slotOwner!, cancellationToken, observeSlotWait).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        acquiredLimiter = limiter;
                        _maxParallelismLimiter.Report?.LimiterChanged(limiter);
                    }
                }

                if (acquiredLimiter is not null)
                {
                    var admission = DispatchedFixtureCleanup.EnterLimiterAsync(acquiredLimiter, cancellationToken);
                    var gaveSlotBack = !admission.IsCompleted && _maxParallelismLimiter.TryGiveSlotBack(slotOwner);
                    enteredLimiter = await admission.ConfigureAwait(false);
                    if (gaveSlotBack)
                    {
                        await _maxParallelismLimiter.TakeSlotAgainAsync(slotOwner!, cancellationToken, observeSlotWait).ConfigureAwait(false);
                    }
                    if (!enteredLimiter) test.Context.SkipReason ??= "Cancelled fixtures still occupy every slot of this parallel limiter.";
                }

                // Global [NotInParallel] must run alone — phase ordering alone is not
                // sufficient because a Parallel-bucket dependent's DependsOn recursion
                // can surface the NIP test mid–parallel-phase. Acquired after dep
                // recursion so a global-NIP test depending on a Parallel test does not
                // deadlock against its own dependency.
                //
                // A test that has to queue here gives its slot back: a dynamic test that a
                // running test waits for needs one, and that running test may be what the
                // queue waits for (#8223). Taking the slot again inside the lock is safe,
                // because no test that is queued for the lock holds one.
                var enteringLock = _notInParallelLock
                    .EnterAsync(test.RequiresGlobalNotInParallelLock, cancellationToken, test.AddedBy);
                var gaveSlotBackForLock = !enteringLock.IsCompleted && _maxParallelismLimiter.TryGiveSlotBack(slotOwner);
                using var lockScope = await enteringLock.ConfigureAwait(false);
                if (gaveSlotBackForLock)
                {
                    await _maxParallelismLimiter.TakeSlotAgainAsync(slotOwner!, cancellationToken, observeSlotWait).ConfigureAwait(false);
                }

                if (!test.TryStartExecution())
                {
                    return;
                }

                using var exclusive = test.RequiresGlobalNotInParallelLock
                    ? _maxParallelismLimiter.Report?.Wait("[NotInParallel]", test.TestId)
                    : null;
                test.State = TestState.Running;
                test.StartTime = DateTimeOffset.UtcNow;
                test.BeforeHookTicks = 0;
                test.SharedWorkWaitTicks = 0;

                var recordTelemetry = _maxParallelismLimiter.Telemetry.IsObserved || _maxParallelismLimiter.Telemetry.RecordPerTestDurations;
                var executionStartTicks = recordTelemetry ? Stopwatch.GetTimestamp() : 0;
                var sessionEpoch = recordTelemetry ? _maxParallelismLimiter.SlotChanges : -1;
                var limiterEpoch = recordTelemetry && acquiredLimiter is not null ? acquiredLimiter.LimitChanges : -1;

                // TestCoordinator handles sending InProgress message
                test.IsInsideSharedLock = !test.RequiresGlobalNotInParallelLock;

                // An instance executor's test can be cancelled and left running in the background
                // while its worker moves on, so nothing would return a slot it takes again.
                if (test.Context.InternalDiscoveredTest?.TestExecutor is not ITestInstanceExecutor)
                {
                    test.SlotOwner = slotOwner;
                    test.SlotCancellationToken = cancellationToken;
                    test.ObserveSlotWait = observeSlotWait;
                }

                try
                {
                    await _testCoordinator.ExecuteTestAsync(test, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    test.IsInsideSharedLock = false;
                    test.SlotOwner = null;
                    test.ObserveSlotWait = null;

                    if (recordTelemetry)
                    {
                        // Time without a slot says nothing about how loaded the slots are.
                        var elapsedTicks = Stopwatch.GetTimestamp() - executionStartTicks - test.SharedWorkWaitTicks;
                        var failed = test.Result?.State is TestState.Failed or TestState.Timeout;
                        var isContention = failed && TestExecutionTelemetry.IsContentionFailure(test.Result, cancellationToken.IsCancellationRequested);
                        var className = test.Metadata.TestClassType.FullName ?? test.Metadata.TestClassType.Name;
                        var methodKey = GetOrCreateMethodLatencyKey(test.Metadata, className);
                        _maxParallelismLimiter.Telemetry.RecordCompletion(
                            test.TestId,
                            className,
                            elapsedTicks,
                            test.BeforeHookTicks,
                            failed,
                            isContention,
                            acquiredLimiter?.LimitType,
                            sessionEpoch,
                            limiterEpoch,
                            methodKey);
                    }
                }

                if ((_isFailFastEnabled || TUnitSettings.Default.Execution.FailFast) && test.Result?.State == TestState.Failed)
                {
                    // Capture the first failure exception before triggering cancellation
                    if (test.Result.Exception != null)
                    {
                        Interlocked.CompareExchange(ref _firstFailFastException, test.Result.Exception, null);
                    }
                    await _logger.LogErrorAsync($"Test {test.TestId} failed. Triggering fail-fast cancellation.").ConfigureAwait(false);
                    _failFastCancellationSource.Cancel();
                }
            }
            finally
            {
                // An adaptive limiter counts failures: a raise of its limit that is followed by
                // failing tests is put back.
                if (acquiredLimiter is not null)
                {
                    var limiterFailed = test.Result?.State is TestState.Failed or TestState.Timeout;
                    var limiterContention = false;
                    try
                    {
                        if (enteredLimiter) DispatchedFixtureCleanup.ExitLimiter(acquiredLimiter);
                        limiterContention = limiterFailed && TestExecutionTelemetry.IsContentionFailure(test.Result, cancellationToken.IsCancellationRequested);
                    }
                    finally
                    {
                        acquiredLimiter.Exit(testFailed: limiterFailed, isContentionFailure: limiterContention);
                    }

                    _maxParallelismLimiter.Report?.LimiterChanged(acquiredLimiter);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run was stopped (fail-fast, timeout or abort) while the test waited for a lock or
            // slot, so it never started. That is not a test failure: the scheduler reports every
            // test left unstarted once the run winds down (#7119).
            if (_logger.IsDebugEnabled)
            {
                await _logger.LogDebugAsync($"Test {test.TestId} was not started because the test run was cancelled.").ConfigureAwait(false);
            }

            if (!test.HasStartedExecution)
            {
                // TestCoordinator raises OnDispose for tests that reached it (#7205).
                await CleanupUnstartedTestAsync(test).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // TestCoordinator already handles marking as failed and sending Failed message
            // We only need to handle fail-fast logic here
            await _logger.LogErrorAsync($"Unhandled exception in test {test.TestId}: {ex}").ConfigureAwait(false);

            if (_isFailFastEnabled || TUnitSettings.Default.Execution.FailFast)
            {
                // Capture the first failure exception before triggering cancellation
                Interlocked.CompareExchange(ref _firstFailFastException, ex, null);
                await _logger.LogErrorAsync("Unhandled exception occurred. Triggering fail-fast cancellation.").ConfigureAwait(false);
                _failFastCancellationSource.Cancel();
            }
        }
        finally
        {
            test.EndTime ??= DateTimeOffset.UtcNow;
        }
    }

    internal ValueTask CleanupUnstartedTestAsync(AbstractExecutableTest test) =>
        TestOnDisposeRaiser.CleanupUnstartedTestAsync(test, _objectTracker, _logger);

    /// <summary>
    /// Gets the first exception that triggered fail-fast cancellation.
    /// </summary>
    public Exception? GetFirstFailFastException() => _firstFailFastException;

    /// <summary>
    /// Whether a failure has triggered fail-fast cancellation in this session.
    /// </summary>
    internal bool IsFailFastTriggered => _failFastCancellationSource.IsCancellationRequested;

    /// <summary>
    /// Returns a cached, overload-aware latency key shared by all data rows of a test method
    /// metadata so distinct overloads (including erased generic parameter shapes and reflection-mode
    /// closed generic instantiations) keep separate baselines without per-test allocations.
    /// </summary>
    internal static string GetOrCreateMethodLatencyKey(TestMetadata metadata, string className)
    {
        if (metadata.CachedMethodLatencyKey is { } cached)
        {
            return cached;
        }

        var methodName = metadata.TestMethodName;
        if (string.IsNullOrEmpty(methodName))
        {
            return metadata.GetOrAddMethodLatencyKey(className);
        }

        var method = metadata.MethodMetadata;
        var parameters = method?.Parameters;
        var hasGenericIdentity = !string.IsNullOrEmpty(metadata.MethodTypeArgumentsIdentity);
        var closedGenericArgs = metadata.GenericMethodTypeArguments;
        var hasGenerics = method is { GenericTypeCount: > 0 }
            || hasGenericIdentity
            || closedGenericArgs is { Length: > 0 };
        var hasParams = parameters is { Length: > 0 };

        string key;
        if (!hasGenerics && !hasParams)
        {
            key = string.Concat(className, ".", methodName);
        }
        else
        {
            var sb = new System.Text.StringBuilder(className.Length + methodName.Length + 32);
            sb.Append(className).Append('.').Append(methodName);
            if (method is { GenericTypeCount: > 0 })
            {
                sb.Append('`').Append(method.GenericTypeCount);
            }
            if (hasGenericIdentity)
            {
                sb.Append(metadata.MethodTypeArgumentsIdentity);
            }
            else if (closedGenericArgs is { Length: > 0 })
            {
                sb.Append('<');
                for (var i = 0; i < closedGenericArgs.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    sb.Append(closedGenericArgs[i].FullName ?? closedGenericArgs[i].Name);
                }
                sb.Append('>');
            }
            if (parameters is { Length: > 0 })
            {
                sb.Append('(');
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    AppendParameterTypeIdentity(sb, parameters[i]);
                }
                sb.Append(')');
            }
            key = sb.ToString();
        }

        return metadata.GetOrAddMethodLatencyKey(key);
    }

    private static void AppendParameterTypeIdentity(System.Text.StringBuilder sb, ParameterMetadata parameter)
    {
        if (parameter.TypeInfo is { } typeInfo)
        {
            AppendTypeInfoIdentity(sb, typeInfo);
            return;
        }

        var pType = parameter.Type;
        sb.Append(pType?.FullName ?? pType?.Name ?? "?");
    }

    private static void AppendTypeInfoIdentity(System.Text.StringBuilder sb, TypeInfo typeInfo)
    {
        switch (typeInfo)
        {
            case ConcreteType concrete:
                sb.Append(concrete.Type.FullName ?? concrete.Type.Name);
                break;
            case GenericParameter gp:
                sb.Append(gp.IsMethodParameter ? "!!" : "!").Append(gp.Position);
                break;
            case ConstructedGeneric constructed:
                sb.Append(constructed.GenericDefinition.FullName ?? constructed.GenericDefinition.Name).Append('<');
                for (var i = 0; i < constructed.TypeArguments.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    AppendTypeInfoIdentity(sb, constructed.TypeArguments[i]);
                }
                sb.Append('>');
                break;
            case ArrayType array:
                AppendTypeInfoIdentity(sb, array.ElementType);
                sb.Append('[');
                if (array.Rank == 1)
                {
                    if (!array.IsVector)
                    {
                        sb.Append('*');
                    }
                }
                else
                {
                    sb.Append(',', array.Rank - 1);
                }
                sb.Append(']');
                break;
            default:
                sb.Append(typeInfo.ToString());
                break;
        }
    }
}
