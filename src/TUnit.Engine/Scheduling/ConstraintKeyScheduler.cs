using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Scheduling;

internal sealed class ConstraintKeyScheduler : IConstraintKeyScheduler
{
    private readonly TestRunner _testRunner;
    private readonly TUnitFrameworkLogger _logger;

    // Constraint keys only exclude tests that share a key, so without this cap distinct
    // keys would all run at once (#7074). The limiter is the session-wide budget that the
    // unconstrained phase also draws from, because both phases run concurrently.
    private readonly MaxParallelismLimiter _maxParallelismLimiter;

    public ConstraintKeyScheduler(
        TestRunner testRunner,
        TUnitFrameworkLogger logger,
        MaxParallelismLimiter maxParallelismLimiter)
    {
        _testRunner = testRunner;
        _logger = logger;
        _maxParallelismLimiter = maxParallelismLimiter;
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    public async ValueTask ExecuteTestsWithConstraintsAsync(
        (AbstractExecutableTest Test, IReadOnlyList<string> ConstraintKeys, int Priority)[] tests,
        CancellationToken cancellationToken,
        TaskCompletionSource? queued = null)
    {
        if (tests == null || tests.Length == 0)
        {
            queued?.TrySetResult();
            return;
        }

        // Sort tests by priority. Defensive copy so we don't mutate the caller's array.
        // Pack (Priority, OriginalIndex) into a long key to preserve OrderBy's stability
        // (Array.Sort itself is not stable) while using the fast default Int64 comparer.
        // Replaces `tests.OrderBy(...).ToArray()` which allocates iterator + buffer + array.
        var sortedTests = new (AbstractExecutableTest Test, IReadOnlyList<string> ConstraintKeys, int Priority)[tests.Length];
        var sortKeys = new long[tests.Length];
        for (var i = 0; i < tests.Length; i++)
        {
            sortedTests[i] = tests[i];
            sortKeys[i] = ((long)tests[i].Priority << 32) | (uint)i;
        }
        Array.Sort(sortKeys, sortedTests);

        _maxParallelismLimiter.EnableKeyedAdmission();
        var report = _maxParallelismLimiter.Report;
        var profile = _maxParallelismLimiter.Profile;
        Dictionary<string, int>? remaining = _maxParallelismLimiter.Limits.PreferKeyedChains ? new(StringComparer.Ordinal) : null;
        if (remaining is not null || report is not null)
        {
            foreach (var (t, keys, _) in sortedTests)
            {
                var weight = profile is not null ? Math.Max(1, profile.GetEstimatedDurationMs(t.TestId, defaultMs: 100)) : 1;
                foreach (var key in keys)
                {
                    report?.Include(ConstraintReport.KeyName(key));
                    if (remaining is not null)
                    {
                        var current = remaining.GetValueOrDefault(key);
                        remaining[key] = current > int.MaxValue - weight ? int.MaxValue : current + weight;
                    }
                }
            }
        }

        // Keys are held session-wide, not per call: dynamic batches schedule their own keyed
        // tests, and dependency recursion in TestRunner runs keyed tests inline.
        var gate = _testRunner.ConstraintKeyGate;
        var remainingLock = new Lock();

        // Active test tasks
        var activeTasks = new List<Task>();

        try
        {
            // Process each test
            foreach (var (test, constraintKeys, priority) in sortedTests)
            {
                // Run continuations asynchronously: a releasing test signals waiters from its
                // finally block, and an inline continuation would run the next (possibly
                // synchronous) test on that thread before the remaining waiters are signalled.
                var startSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                // The grouping step records the keys on the test; a caller that schedules
                // directly (unit tests) may not have.
                if (test.ConstraintKeys.Count == 0)
                {
                    test.ConstraintKeys = constraintKeys;
                }

                // The keys of the dependencies too: TestRunner runs those inline in this flow,
                // which must then never wait for keys while it holds these (see ConstraintKeyGate).
                // Not those of a dependency another flow has already started or finished: this
                // flow awaits that one instead of running it, so it does not need its keys.
                var heldKeys = _testRunner.GetUnstartedSubtreeKeys(test);

                var canStart = gate.TryTakeOrQueue(new WaitingTest
                {
                    TestId = test.TestId,
                    ConstraintKeys = heldKeys,
                    StartSignal = startSignal,
                    Priority = priority
                });

                // The keys are taken (or will be given to the waiter), and only the test task's
                // finally block releases them: start that task even when a trace write throws.
                if (canStart)
                {
                    try
                    {
                        if (_logger.IsTraceEnabled)
                            await _logger.LogTraceAsync($"Starting test {test.TestId} with constraint keys: {string.Join(", ", constraintKeys)}").ConfigureAwait(false);
                    }
                    finally
                    {
                        // Start the test immediately
                        startSignal.SetResult(true);

                        // Dispatch to the thread pool: invoking directly would run a synchronous
                        // test body on this loop's thread, serializing every test with distinct keys.
                        // Pass CancellationToken.None so the delegate always runs: the keys are already
                        // taken, and only its finally block releases them and signals waiting tests.
                        var testTask = Task.Run(
                            () => ExecuteTestAndReleaseKeysAsync(test, constraintKeys, heldKeys, gate, remainingLock, remaining, wasQueued: false, cancellationToken),
                            CancellationToken.None);
                        test.ExecutionTask = testTask;
                        activeTasks.Add(testTask);
                    }
                }
                else
                {
                    try
                    {
                        // Test was already added to the waiting index inside the lock above
                        if (_logger.IsTraceEnabled)
                            await _logger.LogTraceAsync($"Queueing test {test.TestId} waiting for constraint keys: {string.Join(", ", constraintKeys)}").ConfigureAwait(false);
                    }
                    finally
                    {
                        var testTask = WaitAndExecuteTestAsync(test, constraintKeys, heldKeys, startSignal, gate, remainingLock, remaining, cancellationToken);
                        test.ExecutionTask = testTask;
                        activeTasks.Add(testTask);
                    }
                }
            }
        }
        catch
        {
            // A trace write failed after some tests were dispatched: they still run, and must
            // finish before the failure reaches session teardown, which disposes what they use.
            // Signal first: a later dynamic batch waits for it, and these tests may wait for
            // that batch's tests.
            queued?.TrySetResult();
            await JoinAsync(activeTasks).ConfigureAwait(false);
            throw;
        }
        finally
        {
            queued?.TrySetResult();
        }

        // Wait for all tests to complete
        await Task.WhenAll(activeTasks).ConfigureAwait(false);
    }

    // Their own failures are reported through their results; the scheduling failure is the
    // one that propagates.
    private static async Task JoinAsync(List<Task> tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // Reported by the tests themselves.
        }
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private async Task WaitAndExecuteTestAsync(
        AbstractExecutableTest test,
        IReadOnlyList<string> constraintKeys,
        IReadOnlyList<string> heldKeys,
        TaskCompletionSource<bool> startSignal,
        ConstraintKeyGate gate,
        Lock remainingLock,
        Dictionary<string, int>? remaining,
        CancellationToken cancellationToken)
    {
        // Wait for signal to start, always yielding. The scheduling loop calls this method
        // directly, and a running test can release our keys between the loop queueing us and
        // this await. Awaiting that completed signal normally would run a synchronous test
        // body on the loop's thread and stall every test after it (#7075).
#if NET8_0_OR_GREATER
        await startSignal.Task.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
#else
        await new ForceYieldingTaskAwaitable(startSignal.Task);
#endif

        await ExecuteTestAndReleaseKeysAsync(test, constraintKeys, heldKeys, gate, remainingLock, remaining, wasQueued: true, cancellationToken).ConfigureAwait(false);
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private async Task ExecuteTestAndReleaseKeysAsync(
        AbstractExecutableTest test,
        IReadOnlyList<string> constraintKeys,
        IReadOnlyList<string> heldKeys,
        ConstraintKeyGate gate,
        Lock remainingLock,
        Dictionary<string, int>? remaining,
        bool wasQueued,
        CancellationToken cancellationToken)
    {
        try
        {
            // Inside the try, so a failing trace write still releases the keys.
            if (wasQueued && _logger.IsTraceEnabled)
                await _logger.LogTraceAsync($"Starting previously queued test {test.TestId} with constraint keys: {string.Join(", ", constraintKeys)}").ConfigureAwait(false);

            // Take a parallelism slot only after the constraint keys are held: slot holders
            // are always running tests, never waiting on keys, so the two never deadlock.
            // Acquired before entering TestRunner so a dependency that reaches this test
            // first runs it inline instead of waiting behind a slot.
            var backlog = 0;
            if (remaining is not null)
            {
                var profile = _maxParallelismLimiter.Profile;
                var weight = profile is not null ? Math.Max(1, profile.GetEstimatedDurationMs(test.TestId, defaultMs: 100)) : 1;
                lock (remainingLock)
                {
                    foreach (var key in constraintKeys)
                    {
                        var updated = Math.Max(0, remaining[key] - weight);
                        remaining[key] = updated;
                        backlog = Math.Max(backlog, updated);
                    }
                }
            }
            // Kept on the test, which ranks the same when it waits for a slot again.
            test.SlotBacklog = backlog;
            var observeSlotWait = _maxParallelismLimiter.Report?.SlotWaitObserver(constraintKeys, gate.Waiting);
            var wait = _maxParallelismLimiter.WaitAsync(cancellationToken, test);
            var slotWait = wait.IsCompleted ? null : observeSlotWait?.Invoke();
            var counted = _maxParallelismLimiter.BeginWait(wait);

            try
            {
                await wait.ConfigureAwait(false);
            }
            finally
            {
                slotWait?.Dispose();
                _maxParallelismLimiter.EndWait(counted);
            }

            test.HoldsParallelSlot = true;
            try
            {
                await _testRunner.ExecuteTestWithoutExecutionTaskAsync(test, slotOwner: test, cancellationToken, observeSlotWait, heldKeys).ConfigureAwait(false);
            }
            finally
            {
                ParallelLimiterLanes.ReleaseSlot(test, _maxParallelismLimiter);
            }
        }
        finally
        {
            // Release the constraint keys; the gate starts the waiting tests that can now run
            var started = gate.Release(heldKeys);

            if (_logger.IsTraceEnabled)
            {
                await _logger.LogTraceAsync($"Released constraint keys for test {test.TestId}: {string.Join(", ", heldKeys)}").ConfigureAwait(false);

                if (started is not null)
                {
                    foreach (var startedTest in started)
                    {
                        await _logger.LogTraceAsync($"Unblocking waiting test {startedTest.TestId} with constraint keys: {string.Join(", ", startedTest.ConstraintKeys)}").ConfigureAwait(false);
                    }
                }
            }
        }
    }
}
