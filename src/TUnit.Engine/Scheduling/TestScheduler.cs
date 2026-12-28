using System.Runtime.CompilerServices;
using Microsoft.Testing.Platform.CommandLine;
using TUnit.Core;
using TUnit.Core.Exceptions;
using TUnit.Core.Logging;
using TUnit.Engine.CommandLineProviders;
using TUnit.Engine.Configuration;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Models;
using TUnit.Engine.Services;
using TUnit.Core.Settings;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Scheduling;

internal sealed class TestScheduler : ITestScheduler
{
    private readonly TUnitFrameworkLogger _logger;
    private readonly ITestGroupingService _groupingService;
    private readonly ITUnitMessageBus _messageBus;
    private readonly TestStateManager _testStateManager;
    private readonly TestRunner _testRunner;
    private readonly CircularDependencyDetector _circularDependencyDetector;
    private readonly IConstraintKeyScheduler _constraintKeyScheduler;
    private readonly HookExecutor _hookExecutor;
    private readonly AfterHookPairTracker _afterHookPairTracker;
    private readonly StaticPropertyHandler _staticPropertyHandler;
    private readonly IDynamicTestQueue _dynamicTestQueue;
    private readonly NotInParallelLock _notInParallelLock;
    private readonly MaxParallelismLimiter _maxParallelismLimiter;
    private readonly ParallelLimitLockProvider _parallelLimitLockProvider;

    // Cached so starting a phase does not allocate a delegate.
    private Func<AbstractExecutableTest, CancellationToken, ValueTask>? _executeScheduledTest;

    // Dynamic tests the queue processor has scheduled, so a cancelled run can report the ones
    // that never started. Null until the first dynamic test arrives.
    private List<AbstractExecutableTest>? _dynamicTests;

    // Active constraint audit tracker when --audit-parallel-constraints is enabled.
    private ConstraintAuditTracker? _auditTracker;

    public TestScheduler(
        TUnitFrameworkLogger logger,
        ITestGroupingService groupingService,
        ITUnitMessageBus messageBus,
        MaxParallelismLimiter maxParallelismLimiter,
        TestStateManager testStateManager,
        TestRunner testRunner,
        CircularDependencyDetector circularDependencyDetector,
        IConstraintKeyScheduler constraintKeyScheduler,
        HookExecutor hookExecutor,
        AfterHookPairTracker afterHookPairTracker,
        StaticPropertyHandler staticPropertyHandler,
        IDynamicTestQueue dynamicTestQueue,
        NotInParallelLock notInParallelLock,
        ParallelLimitLockProvider parallelLimitLockProvider)
    {
        _logger = logger;
        _parallelLimitLockProvider = parallelLimitLockProvider;
        _groupingService = groupingService;
        _messageBus = messageBus;
        _testStateManager = testStateManager;
        _testRunner = testRunner;
        _circularDependencyDetector = circularDependencyDetector;
        _constraintKeyScheduler = constraintKeyScheduler;
        _hookExecutor = hookExecutor;
        _afterHookPairTracker = afterHookPairTracker;
        _staticPropertyHandler = staticPropertyHandler;
        _dynamicTestQueue = dynamicTestQueue;
        _notInParallelLock = notInParallelLock;

        _maxParallelismLimiter = maxParallelismLimiter;
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    public async Task<bool> ScheduleAndExecuteAsync(
        List<AbstractExecutableTest> testList,
        CancellationToken cancellationToken)
    {
        if (testList == null)
        {
            throw new ArgumentNullException(nameof(testList));
        }

        if (testList.Count == 0)
        {
            await _logger.LogDebugAsync("No executable tests found").ConfigureAwait(false);
            return true;
        }

        if (_logger.IsDebugEnabled)
            await _logger.LogDebugAsync($"Scheduling execution of {testList.Count} tests").ConfigureAwait(false);

        var hasDependencies = HasDependencies(testList);
        List<AbstractExecutableTest> executableTests;
        try
        {
            executableTests = hasDependencies
                ? await RemoveCircularDependenciesAsync(testList, cancellationToken).ConfigureAwait(false)
                : testList;
        }
        catch
        {
            // Cancelled (or failed) before any test reaches TestCoordinator, so release what each
            // test's data sources hold (a dependency injection scope, for example) now (#7205).
            await RaiseOnDisposeForUnstartedTestsAsync(testList).ConfigureAwait(false);
            throw;
        }

        if (executableTests.Count == 0)
        {
            await _logger.LogDebugAsync("No executable tests found after removing circular dependencies").ConfigureAwait(false);
            return true;
        }

        // Covers every phase that runs user code (static property initializers, tests,
        // session hooks) so blocking tests do not delay timers in other tests.
        // Sized for the starting limit: the monitor doubles its raise while starvation continues,
        // which covers an adaptive limit that has grown since.
        using var starvationMonitor = ThreadPoolStarvationMonitor.Start(_maxParallelismLimiter.Limits.Initial, _logger, _maxParallelismLimiter);

        // A [ParallelLimiter] with a fixed limit keeps it as a ceiling under adaptive
        // parallelism: the limit can come down while its tests overload the machine, and
        // never goes above what was declared. Set before any lock is created.
        _parallelLimitLockProvider.FixedLimitsAreCeilings = _maxParallelismLimiter.Limits.IsAdaptive;

        // Joined only now, so a process that is still building or discovering tests takes
        // no part of a budget it shares with other test processes. Before adaptive
        // parallelism starts, which takes the limit over from this process's part.
        using var sharedParallelBudget = SharedParallelBudget.Start(_maxParallelismLimiter, _logger, _parallelLimitLockProvider);

        // Load optional cross-run execution profile for warm-start concurrency and LPT scheduling.
        AdaptiveExecutionProfile? executionProfile = null;
        if (_maxParallelismLimiter.Limits.ProfilePath is { Length: > 0 } profilePath)
        {
            executionProfile = AdaptiveExecutionProfile.Load(profilePath, Environment.ProcessorCount);
            _maxParallelismLimiter.Profile = executionProfile;
            _maxParallelismLimiter.Telemetry.RecordPerTestDurations = true;
            _maxParallelismLimiter.Telemetry.SeedProfileBaselines(executionProfile.TestDurationsMs);
        }

        // Disposed before the shared budget and the starvation monitor, and only after the
        // session hooks have run.
        using var report = _maxParallelismLimiter.Limits.ReportConstraints ? new ConstraintReport(_logger) : null;
        _maxParallelismLimiter.Report = report;
        using var adaptiveParallelism = AdaptiveParallelismController.Start(_maxParallelismLimiter, _logger, _parallelLimitLockProvider);

        ConstraintAuditTracker? auditTracker = null;
        if (_maxParallelismLimiter.Limits.AuditConstraints)
        {
            auditTracker = new ConstraintAuditTracker();
            _auditTracker = auditTracker;
            auditTracker.StripConstraints(executableTests);
        }

        // Initialize static properties before tests run
        try
        {
            await _staticPropertyHandler.InitializeStaticPropertiesForTypesAsync(executableTests.SelectMany(GetStaticPropertyOwnerTypes), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The session ends here, before any test reaches TestCoordinator, so release what each test's
            // data sources hold (a dependency injection scope, for example) now (#7205).
            await RaiseOnDisposeForUnstartedTestsAsync(executableTests).ConfigureAwait(false);
            await _staticPropertyHandler.ReleaseSessionCallbacksAfterFailedInitializationAsync().ConfigureAwait(false);
            throw;
        }

        // Track static properties for disposal at session end
        _staticPropertyHandler.TrackStaticProperties();

        bool sessionHooksSucceeded;
        try
        {
            // Group tests by their parallel constraints
            var groupedTests = await _groupingService.GroupTestsByConstraintsAsync(executableTests).ConfigureAwait(false);

            if (hasDependencies)
            {
                MarkDependencyRelatedTestsForExecutionDedup(executableTests);
            }

            // Suites with no global [NotInParallel] tests skip the runtime exclusion
            // lock entirely. Once enabled, the flag is monotonic — dynamic batches
            // that introduce NIP later (see ExecuteDynamicBatchAsync) keep it on.
            MarkGlobalNotInParallelTests(groupedTests);
            MarkKeyedNotInParallelTests(groupedTests);

            // Execute tests according to their grouping
            await ExecuteGroupedTestsAsync(groupedTests, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Before the session hooks, so every selected test has a result by the time the
            // session ends.
            if (cancellationToken.IsCancellationRequested)
            {
                await ReportTestsNotStartedAsync(executableTests).ConfigureAwait(false);
            }

            // Independent of reporting, which can fail when the platform rejects a message: every test
            // that never reached TestCoordinator still releases what its data sources hold (#7205).
            await RaiseOnDisposeForUnstartedTestsAsync(executableTests).ConfigureAwait(false);

            if (_dynamicTests is { } dynamicTests)
            {
                await RaiseOnDisposeForUnstartedTestsAsync(dynamicTests).ConfigureAwait(false);
            }

            // Also on the fail-fast path, where cancelled tests make the phases throw: the
            // cancellation callback only starts the session hooks, so await them (and the
            // static property disposal that follows them) here, before the caller disposes
            // shared fixtures the hooks may still be using.
            if (_afterHookPairTracker.FixtureCleanup.HasPending)
            {
                _afterHookPairTracker.FixtureCleanup.Defer(() => RunAfterTestSessionAsync(CancellationToken.None));
                // The cancelled test has reported its result. Session hooks run once its resources are safe.
                sessionHooksSucceeded = true;
            }
            else
            {
                sessionHooksSucceeded = await RunAfterTestSessionAsync(cancellationToken).ConfigureAwait(false);
            }

            _auditTracker = null;
            auditTracker?.LogReport(_logger, runCancelled: cancellationToken.IsCancellationRequested || _testRunner.IsFailFastTriggered);

            if (executionProfile is not null && !cancellationToken.IsCancellationRequested)
            {
                int? convergedLimit = _maxParallelismLimiter.Limits.IsAdaptive ? _maxParallelismLimiter.StableMeasuredLimit : null;
                executionProfile.UpdateAndSave(convergedLimit, _maxParallelismLimiter.Telemetry.ObservedTestDurations, _logger);
            }
        }

        return sessionHooksSucceeded;
    }

    // A cancelled run (fail-fast, timeout or abort) stops tests before they start: the scheduler
    // stops handing out slots and the global [NotInParallel] phase never runs. Without a result
    // those tests would vanish from the run's totals, so give each one a result now (#7119). Tests
    // that started report their own result, so only those still waiting are reported here.
    private async ValueTask ReportTestsNotStartedAsync(List<AbstractExecutableTest> executableTests)
    {
        // Fail-fast is the user's request to stop after a failure, so its unstarted tests are
        // skipped; any other cancellation aborted the run, so those tests are cancelled.
        var skipReason = _testRunner.IsFailFastTriggered
            ? "Test was not run because --fail-fast stopped the test run after a failure"
            : null;

        foreach (var test in executableTests)
        {
            await TryReportIfNotStartedAsync(test, skipReason).ConfigureAwait(false);
        }

        if (_dynamicTests is { } dynamicTests)
        {
            foreach (var test in dynamicTests)
            {
                await TryReportIfNotStartedAsync(test, skipReason).ConfigureAwait(false);
            }
        }

        // Dynamic tests still queued when the processor stopped on the cancelled token.
        while (_dynamicTestQueue.TryDequeue(out var test))
        {
            if (test != null)
            {
                await TryReportIfNotStartedAsync(test, skipReason).ConfigureAwait(false);
            }
        }
    }

    // Best effort for each test: the platform can stop accepting messages once its own token is
    // cancelled. That must neither replace the run's outcome nor stop the remaining tests from being
    // reported and releasing what their data sources hold (#7205).
    private async ValueTask TryReportIfNotStartedAsync(AbstractExecutableTest test, string? skipReason)
    {
        try
        {
            await ReportIfNotStartedAsync(test, skipReason).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _logger.LogDebugAsync($"Could not report test {test.TestId}, which was not started: {ex}").ConfigureAwait(false);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "The definition and its arguments come from a test that already uses the constructed type.")]
    private static Type GetClosedClassType(TestDetails details)
    {
        if (!details.ClassType.IsGenericTypeDefinition || details.ClassGenericArguments.Length == 0)
        {
            return details.ClassType;
        }

#if NET
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            return details.ClassType;
        }
#endif

        return details.ClassType.MakeGenericType(details.ClassGenericArguments);
    }

    // The test class and every type whose static data sources the test can depend on: the objects it already
    // holds, and the declared parameter types, because a deferred source has not created its values yet.
    private static IEnumerable<Type> GetStaticPropertyOwnerTypes(AbstractExecutableTest test)
    {
        var details = test.Context.Metadata.TestDetails;
        yield return GetClosedClassType(details);

        foreach (var parameter in details.MethodMetadata.Class.Parameters)
        {
            yield return parameter.Type;
        }

        foreach (var parameter in details.MethodMetadata.Parameters)
        {
            yield return parameter.Type;
        }

        if (test.Context.TrackedObjectsIfCreated is { } trackedObjects)
        {
            foreach (var objects in trackedObjects.Values)
            {
                foreach (var obj in objects)
                {
                    yield return obj.GetType();
                }
            }
        }
    }

    // TestCoordinator raises OnDispose for every test that reaches it; this covers the rest. Raising is
    // once per test, so tests already released on an earlier path are skipped.
    private async ValueTask RaiseOnDisposeForUnstartedTestsAsync(List<AbstractExecutableTest> tests)
    {
        foreach (var test in tests)
        {
            if (!test.HasStartedExecution)
            {
                await _testRunner.CleanupUnstartedTestAsync(test).ConfigureAwait(false);
            }
        }
    }

    // Reads State and then writes the result without an atomic transition. That is safe because
    // this runs only after every phase task and the dynamic queue processor have completed, on
    // the success and the exception paths alike, so no test can still be moving between states.
    private async ValueTask ReportIfNotStartedAsync(AbstractExecutableTest test, string? skipReason)
    {
        if (!test.HasStartedExecution)
        {
            // The test never reached TestCoordinator, which raises OnDispose for every test it runs, so
            // release what its data sources hold here (a dependency injection scope, for example) (#7205).
            await _testRunner.CleanupUnstartedTestAsync(test).ConfigureAwait(false);
        }

        if (test.State == TestState.Failed && !test.HasStartedExecution)
        {
            // Failed before execution (data source, argument registration or dependency
            // resolution error). TestCoordinator normally publishes that failure, but the test
            // never reached it, so publish it here: it is a real failure, not a skip.
            var exception = test.Result?.Exception
                ?? new InvalidOperationException("Test failed before it could be executed");
            var failedAt = DateTimeOffset.UtcNow;
            test.StartTime ??= failedAt;
            test.EndTime ??= failedAt;
            TestSessionContext.Current?.MarkFailure();
            await _messageBus.Failed(test.Context, exception, test.StartTime.GetValueOrDefault()).ConfigureAwait(false);
            return;
        }

        if (test.State is not (TestState.NotStarted or TestState.WaitingForDependencies or TestState.Queued))
        {
            return;
        }

        // Skipped tests do not fail the session, so this branch leaves the session outcome alone.
        // The cancelled branch below marks a failure, matching how TestCoordinator reports a
        // cancelled test.
        if (skipReason is not null)
        {
            _testStateManager.MarkSkipped(test, skipReason);
            await _messageBus.Skipped(test.Context, skipReason).ConfigureAwait(false);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        test.StartTime ??= now;
        test.EndTime = now;
        test.SetResult(TestState.Cancelled);
        TestSessionContext.Current?.MarkFailure();
        await _messageBus.Cancelled(test.Context, test.StartTime.GetValueOrDefault()).ConfigureAwait(false);
    }

    private async Task<bool> RunAfterTestSessionAsync(CancellationToken cancellationToken)
    {
        var sessionHookExceptions = await _afterHookPairTracker.GetOrCreateAfterTestSessionTask(
            () => _hookExecutor.ExecuteAfterTestSessionHooksAsync(cancellationToken)).ConfigureAwait(false) ?? [];

        await _staticPropertyHandler.DisposeStaticPropertiesAsync(sessionHookExceptions).ConfigureAwait(false);

        if (sessionHookExceptions.Count > 0)
        {
            foreach (var ex in sessionHookExceptions)
            {
                await _logger.LogErrorAsync($"Error executing After(TestSession) hook: {ex}").ConfigureAwait(false);
            }
            return false;
        }

        return true;
    }

    private static bool HasDependencies(List<AbstractExecutableTest> tests)
    {
        foreach (var test in tests)
        {
            if (test.Dependencies.Length != 0)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<List<AbstractExecutableTest>> RemoveCircularDependenciesAsync(
        List<AbstractExecutableTest> tests,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var circularDependencies = _circularDependencyDetector.DetectCircularDependencies(tests, cancellationToken);
        HashSet<AbstractExecutableTest>? testsInCircularDependencies = null;

        foreach (var (_, dependencyChain) in circularDependencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            testsInCircularDependencies ??= [];

            var simpleNames = new List<string>(dependencyChain.Count);
            foreach (var test in dependencyChain)
            {
                cancellationToken.ThrowIfCancellationRequested();
                simpleNames.Add($"{test.Metadata.TestClassType.Name}.{test.Metadata.TestMethodName}");
            }

            var exception = new CircularDependencyException(
                $"DependsOn Conflict: {string.Join(" > ", simpleNames)}");

            foreach (var test in dependencyChain)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (testsInCircularDependencies.Add(test))
                {
                    _testStateManager.MarkCircularDependencyFailed(test, exception);
                    TestSessionContext.Current?.MarkFailure();

                    // Removed before execution, so the test never reaches TestCoordinator. Release what its
                    // data sources hold (a dependency injection scope, for example) before publishing, so a
                    // rejected message cannot skip it (#7205).
                    await _testRunner.CleanupUnstartedTestAsync(test).ConfigureAwait(false);
                    await _messageBus.Failed(test.Context, exception, DateTimeOffset.UtcNow).ConfigureAwait(false);
                }
            }
        }

        if (testsInCircularDependencies is null)
        {
            return tests;
        }

        var executableTests = new List<AbstractExecutableTest>(tests.Count - testsInCircularDependencies.Count);
        foreach (var test in tests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!testsInCircularDependencies.Contains(test))
            {
                executableTests.Add(test);
            }
        }

        return executableTests;
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private async Task ExecuteGroupedTestsAsync(
        GroupedTests groupedTests,
        CancellationToken cancellationToken)
    {
        // Start dynamic test queue processing in background
        var dynamicTestProcessingTask = ProcessDynamicTestQueueAsync(cancellationToken);

        try
        {
            await ExecuteAllPhasesAsync(groupedTests, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // On the fail-fast path the phases throw while dynamic tests may still be running.
            // Wait for them before the caller runs session teardown; the phase failure wins.
            _dynamicTestQueue.Complete();
            try
            {
                await dynamicTestProcessingTask.ConfigureAwait(false);
            }
            catch
            {
                // Swallowed: rethrowing the phase exception below.
            }

            throw;
        }

        // Mark the queue as complete and wait for remaining dynamic tests to finish
        _dynamicTestQueue.Complete();
        await dynamicTestProcessingTask.ConfigureAwait(false);
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    /// <param name="groupedTests">The tests to run.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <param name="earlierGroups">
    /// Completes once the ParallelGroups of earlier dynamic batches have finished; this batch's
    /// groups start only then, so different groups never overlap. <c>null</c> for the main set.
    /// </param>
    /// <param name="groupsDone">Completed once this batch's groups have finished.</param>
    /// <param name="keyedQueued">
    /// Completed once this batch's keyed tests (outside ParallelGroups) have taken or queued
    /// for their keys.
    /// </param>
    private async Task ExecuteAllPhasesAsync(GroupedTests groupedTests, CancellationToken cancellationToken, Task? earlierGroups = null, TaskCompletionSource? groupsDone = null, TaskCompletionSource? keyedQueued = null)
    {
        // Unconstrained Parallel and KeyedNotInParallel buckets share no state — keyed tests
        // only block other tests sharing a key (per docs/parallelism.md). Running them
        // sequentially makes a `[Test] T1` always run before `[Test, NotInParallel("k")] T2`
        // which is observable as "Test1 never overlaps Test2" (discussion #5700). Run them
        // concurrently instead. ParallelGroups still serialize (cross-group exclusion).
        // Global NotInParallel runs last in declared [NotInParallel(Order)] order; the
        // "alone" semantic is enforced at runtime by NotInParallelLock, not by this phase.
        if (groupedTests.KeyedNotInParallel.Length > 0)
        {
            _maxParallelismLimiter.EnableKeyedAdmission();
        }

        var profile = _maxParallelismLimiter.Profile;

        // Start keyed [NotInParallel] chains before unconstrained parallel workers so
        // critical-path serial chains claim initial slots at t=0 instead of queueing (#7915).
        Task? keyedPhase = null;
        if (groupedTests.KeyedNotInParallel.Length > 0)
        {
            if (_logger.IsTraceEnabled)
                await _logger.LogTraceAsync($"Starting {groupedTests.KeyedNotInParallel.Length} keyed NotInParallel tests").ConfigureAwait(false);
            keyedPhase = _constraintKeyScheduler.ExecuteTestsWithConstraintsAsync(groupedTests.KeyedNotInParallel, cancellationToken, keyedQueued).AsTask();
        }
        else
        {
            keyedQueued?.TrySetResult();
        }

        Task? parallelPhase = null;
        if (groupedTests.Parallel.Length > 0)
        {
            profile?.OrderLongestFirst(groupedTests.Parallel);
            if (_logger.IsTraceEnabled)
                await _logger.LogTraceAsync($"Starting {groupedTests.Parallel.Length} parallel tests").ConfigureAwait(false);
            parallelPhase = ExecuteTestsAsync(groupedTests.Parallel, cancellationToken);
        }

        await RunPhasesConcurrentlyAsync(keyedPhase, parallelPhase).ConfigureAwait(false);

        if (earlierGroups is not null && (groupedTests.ParallelGroups.Count > 0 || groupedTests.ConstrainedParallelGroups.Count > 0))
        {
            await earlierGroups.ConfigureAwait(false);
        }

        // Each ParallelGroup runs to completion before the next — tests are bucketed
        // into a group precisely because they must not overlap with tests in another group.
        foreach (var group in groupedTests.ParallelGroups)
        {
            var totalCount = 0;
            foreach (var list in group.Value.Values) totalCount += list.Count;
            var orderedTestsArray = new AbstractExecutableTest[totalCount];
            var idx = 0;
            foreach (var list in group.Value.Values)
            {
                foreach (var t in list)
                {
                    orderedTestsArray[idx++] = t;
                }
            }

            if (_logger.IsTraceEnabled)
                await _logger.LogTraceAsync($"Starting parallel group '{group.Key}' with {orderedTestsArray.Length} orders").ConfigureAwait(false);
            await ExecuteTestsAsync(orderedTestsArray, cancellationToken).ConfigureAwait(false);
        }

        foreach (var kvp in groupedTests.ConstrainedParallelGroups)
        {
            var constrainedTests = kvp.Value;
            if (_logger.IsTraceEnabled)
                await _logger.LogTraceAsync($"Starting constrained parallel group '{kvp.Key}' with {constrainedTests.UnconstrainedTests.Length} unconstrained and {constrainedTests.KeyedTests.Length} keyed tests").ConfigureAwait(false);

            var groupKeyedPhase = constrainedTests.KeyedTests.Length > 0
                ? _constraintKeyScheduler.ExecuteTestsWithConstraintsAsync(constrainedTests.KeyedTests, cancellationToken).AsTask()
                : null;
            if (constrainedTests.UnconstrainedTests.Length > 0)
            {
                profile?.OrderLongestFirst(constrainedTests.UnconstrainedTests);
            }
            var unconstrainedPhase = constrainedTests.UnconstrainedTests.Length > 0
                ? ExecuteTestsAsync(constrainedTests.UnconstrainedTests, cancellationToken)
                : null;
            await RunPhasesConcurrentlyAsync(groupKeyedPhase, unconstrainedPhase).ConfigureAwait(false);
        }

        groupsDone?.TrySetResult();

        if (groupedTests.NotInParallel.Length > 0)
        {
            if (_logger.IsTraceEnabled)
                await _logger.LogTraceAsync($"Starting {groupedTests.NotInParallel.Length} global NotInParallel tests").ConfigureAwait(false);
            await ExecuteSequentiallyAsync(groupedTests.NotInParallel, cancellationToken).ConfigureAwait(false);
        }
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private async Task ProcessDynamicTestQueueAsync(CancellationToken cancellationToken)
    {
        // Batches run side by side rather than one after another: a batch can wait for a
        // [NotInParallel] key, or the global lock, held by a running test that in turn waits
        // for a dynamic test that arrives in a later batch. Awaiting each batch before reading
        // the queue again would then never schedule that later test.
        var batches = new List<Task>();

        // ParallelGroups still run one batch after another: each batch's groups wait for
        // those of the batches before it (see ExecuteAllPhasesAsync). Keyed tests queue for
        // their keys in batch order too, so a later batch's test cannot take a key ahead of
        // an earlier batch's: queueing never waits for a test, so this cannot block a batch.
        var tail = (Groups: Task.CompletedTask, KeyedQueued: Task.CompletedTask);
        try
        {
            // Use async signaling instead of polling to eliminate IOCP overhead
            while (await WaitForDynamicTestsAsync(cancellationToken).ConfigureAwait(false))
            {
                tail = StartDynamicBatch(batches, tail, "Executing {0} dynamic test(s)", cancellationToken);
                batches.RemoveAll(static batch => batch.Status == TaskStatus.RanToCompletion);
            }

            // Cancelled (fail-fast or run abort): the queued tests would only be cancelled too,
            // and the phases would throw on the cancelled token, so stop here.
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            // Process any remaining tests after queue completion
            _ = StartDynamicBatch(batches, tail, "Executing {0} remaining dynamic test(s)", cancellationToken);
        }
        finally
        {
            await Task.WhenAll(batches).ConfigureAwait(false);
        }
    }

    // Returns the tasks that complete once this batch's ParallelGroups have finished, and once
    // its keyed tests have queued for their keys, each also covering every batch before it.
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private (Task Groups, Task KeyedQueued) StartDynamicBatch(List<Task> batches, (Task Groups, Task KeyedQueued) earlier, string traceFormat, CancellationToken cancellationToken)
    {
        List<AbstractExecutableTest>? dynamicTests = null;

        // Dequeue all currently available tests (batch processing)
        while (_dynamicTestQueue.TryDequeue(out var test))
        {
            if (test != null)
            {
                (dynamicTests ??= []).Add(test);
            }
        }

        if (dynamicTests is null)
        {
            return earlier;
        }

        TrackDynamicTests(dynamicTests);
        var groupsDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var keyedQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        batches.Add(ExecuteDynamicBatchAsync(dynamicTests, traceFormat, earlier.Groups, groupsDone, earlier.KeyedQueued, keyedQueued, cancellationToken));
        return (groupsDone.Task, keyedQueued.Task);
    }

    // Only the queue processor writes this, and the cancelled-run report reads it after the
    // processor has finished, so it needs no locking.
    private void TrackDynamicTests(List<AbstractExecutableTest> dynamicTests)
    {
        (_dynamicTests ??= []).AddRange(dynamicTests);
    }

    // Ends the wait loop instead of faulting when the token is cancelled. The phases can finish
    // without throwing after fail-fast fires (the failing test was the last to run), and
    // ExecuteGroupedTestsAsync then awaits this processor on its normal path, so a cancelled
    // wait would surface as the scheduler's exception.
    private async ValueTask<bool> WaitForDynamicTestsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _dynamicTestQueue.WaitToReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private async Task ExecuteDynamicBatchAsync(
        List<AbstractExecutableTest> dynamicTests,
        string traceFormat,
        Task earlierGroups,
        TaskCompletionSource groupsDone,
        Task earlierKeyedQueued,
        TaskCompletionSource keyedQueued,
        CancellationToken cancellationToken)
    {
        try
        {
            // Off the queue processor's thread, so it can read the next batch while this one runs.
            await Task.Yield();

            if (_logger.IsTraceEnabled)
                await _logger.LogTraceAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, traceFormat, dynamicTests.Count)).ConfigureAwait(false);

            // Strip constraints on dynamically added tests too when auditing so they are
            // included in the audit report rather than silently obeying constraints.
            _auditTracker?.StripConstraints(dynamicTests);

            // Route through the same phase pipeline as the main test set so dynamically-added
            // tests with [NotInParallel(key)], [ParallelGroup(...)] etc. honour their constraints
            // instead of being silently dropped.
            var groupedDynamicTests = await _groupingService.GroupTestsByConstraintsAsync(dynamicTests.ToArray()).ConfigureAwait(false);
            MarkDependencyRelatedTestsForExecutionDedup(dynamicTests);
            MarkGlobalNotInParallelTests(groupedDynamicTests);
            MarkKeyedNotInParallelTests(groupedDynamicTests);

            // A later batch's groups wait for this one's and, through it, for every earlier one.
            // A batch without groups hands on the earlier task at once, so later groups do not
            // wait for its other tests (which may wait for a key that a later test frees).
            var hasGroups = groupedDynamicTests.ParallelGroups.Count > 0 || groupedDynamicTests.ConstrainedParallelGroups.Count > 0;
            if (!hasGroups)
            {
                _ = CompleteAfterAsync(earlierGroups, groupsDone);
            }

            // The earlier batches' keyed tests have only to queue, not to run, so this wait
            // is short and never waits on a test.
            await earlierKeyedQueued.ConfigureAwait(false);

            // With groups, ExecuteAllPhasesAsync awaits the earlier task before them and
            // completes groupsDone after them.
            await ExecuteAllPhasesAsync(groupedDynamicTests, cancellationToken, earlierGroups, hasGroups ? groupsDone : null, keyedQueued).ConfigureAwait(false);
        }
        finally
        {
            // Failure paths. The earlier tasks never fault: each batch completes its own.
            await CompleteAfterAsync(earlierKeyedQueued, keyedQueued).ConfigureAwait(false);
            await CompleteAfterAsync(earlierGroups, groupsDone).ConfigureAwait(false);
        }
    }

    private static async Task CompleteAfterAsync(Task earlier, TaskCompletionSource done)
    {
        await earlier.ConfigureAwait(false);
        done.TrySetResult();
    }

    internal static void MarkDependencyRelatedTestsForExecutionDedup(IEnumerable<AbstractExecutableTest> tests)
    {
        HashSet<AbstractExecutableTest>? visitedDependencyTargets = null;
        Stack<AbstractExecutableTest>? pendingDependencyTargets = null;

        foreach (var test in tests)
        {
            if (test.Dependencies.Length == 0)
            {
                continue;
            }

            test.RequiresExecutionDedup = true;

            visitedDependencyTargets ??= [];
            // Shared across roots so a common dependency target is marked once even
            // when multiple scheduled tests reference it.
            pendingDependencyTargets ??= [];

            foreach (var dependency in test.Dependencies)
            {
                pendingDependencyTargets.Push(dependency.Test);
            }

            while (pendingDependencyTargets.Count > 0)
            {
                var dependencyTarget = pendingDependencyTargets.Pop();

                if (!visitedDependencyTargets.Add(dependencyTarget))
                {
                    continue;
                }

                if (dependencyTarget.State == TestState.Failed &&
                    dependencyTarget.Result?.Exception is CircularDependencyException)
                {
                    dependencyTarget.ExecutionTask ??= Task.CompletedTask;
                    continue;
                }

                dependencyTarget.RequiresExecutionDedup = true;

                foreach (var nestedDependency in dependencyTarget.Dependencies)
                {
                    pendingDependencyTargets.Push(nestedDependency.Test);
                }
            }
        }
    }

    private void MarkGlobalNotInParallelTests(GroupedTests grouped)
    {
        if (grouped.NotInParallel.Length == 0)
        {
            return;
        }

        _notInParallelLock.Enable();

        for (var i = 0; i < grouped.NotInParallel.Length; i++)
        {
            grouped.NotInParallel[i].RequiresGlobalNotInParallelLock = true;
        }
    }

    // Records each keyed test's keys before any test runs: a test that depends on a keyed test
    // runs it inline, outside the keyed scheduler, and takes these keys for it (TestRunner).
    private static void MarkKeyedNotInParallelTests(GroupedTests grouped)
    {
        foreach (var (test, keys, _) in grouped.KeyedNotInParallel)
        {
            test.ConstraintKeys = keys;
        }

        foreach (var group in grouped.ConstrainedParallelGroups.Values)
        {
            foreach (var (test, keys, _) in group.KeyedTests)
            {
                test.ConstraintKeys = keys;
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private Task ExecuteTestsAsync(
        AbstractExecutableTest[] tests,
        CancellationToken cancellationToken)
    {
        // All paths run through the shared limiter so the DOP cap is unified in
        // GetMaxParallelism. "Unlimited" is resolved to the default cap
        // (ProcessorCount * 2) there rather than being a separate code path.
        // Tests with a [ParallelLimiter] get workers of their own, so the ones waiting for
        // their limiter do not keep the other tests from starting.
        return ParallelLimiterLanes.RunAsync(tests, _maxParallelismLimiter, _executeScheduledTest ??= ExecuteScheduledTestAsync, cancellationToken, _parallelLimitLockProvider);
    }

    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Test execution involves reflection for hooks and initialization")]
    private async Task ExecuteSequentiallyAsync(
        AbstractExecutableTest[] tests,
        CancellationToken cancellationToken)
    {
        // Read by adaptive parallelism: while these run one at a time, no limit holds a test back.
        var activity = _maxParallelismLimiter.Activity;
        activity.EnterSequentialPhase();

        try
        {
            foreach (var test in tests)
            {
                // Stop on a cancelled run instead of walking every remaining test into a cancelled
                // lock wait. The tests left behind are reported once the run winds down.
                cancellationToken.ThrowIfCancellationRequested();
                await ExecuteScheduledTestAsync(test, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            activity.ExitSequentialPhase();
        }
    }

    private async ValueTask ExecuteScheduledTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
    {
        if (!test.RequiresExecutionDedup)
        {
            await _testRunner.ExecuteTestAsync(test, slotOwner: test, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Dependency recursion is the re-entrant path. Only those tests reuse the
        // scheduler task slot; independent tests may also use it for constraint wrappers.
        test.ExecutionTask ??= _testRunner.ExecuteTestAsync(test, slotOwner: test, cancellationToken).AsTask();
        await test.ExecutionTask.ConfigureAwait(false);
    }

    // The phases are already started and carry the token themselves. When fail-fast stops them,
    // the cancellation propagates as-is: the failing test already has its own result, and
    // re-throwing its exception here made the framework report it a second time as an
    // "Unhandled exception" node (#7119).
    private static Task RunPhasesConcurrentlyAsync(Task? a, Task? b)
    {
        if (a is null) return b ?? Task.CompletedTask;
        if (b is null) return a;
        return Task.WhenAll(a, b);
    }

    /// <summary>
    /// Resolves the limits the parallel test budget moves between. They are all the configured
    /// maximum unless adaptive parallelism is enabled.
    /// </summary>
    internal static ParallelismLimits GetParallelismLimits(ILogger logger, ICommandLineOptions commandLineOptions)
    {
        var profilePath = GetAdaptiveProfilePath(commandLineOptions);
        var auditConstraints = commandLineOptions.IsOptionSet(AdaptiveParallelismCommandProvider.AuditConstraints)
            || EnvironmentFlags.IsSet(EnvironmentConstants.AuditParallelConstraints);

        var limits = GetOwnParallelismLimits(logger, commandLineOptions, out var maxParallelism) with
        {
            ReportConstraints = commandLineOptions.IsOptionSet(AdaptiveParallelismCommandProvider.ConstraintReport),
            AuditConstraints = auditConstraints,
            ProfilePath = profilePath,
        };

        // Warm-start the initial limit from the saved execution profile when available so
        // short suites and repeated runs start immediately at their converged concurrency (#7915).
        if (limits.IsAdaptive && profilePath is { Length: > 0 })
        {
            var profile = AdaptiveExecutionProfile.Load(profilePath, Environment.ProcessorCount);
            if (profile.Runs > 0 && profile.OptimalLimit > 0)
            {
                var warmStart = Math.Clamp(profile.OptimalLimit, limits.Minimum, limits.Maximum);
                if (warmStart != limits.Initial)
                {
                    logger.LogDebug($"Adaptive parallelism warm-starting at limit {warmStart} from execution profile '{profilePath}' ({profile.Runs} prior run(s))");
                    limits = limits with { Initial = warmStart };
                }
            }
        }

        // The budget is the fixed limit, not the adaptive start: adaptive bounds can move the
        // start, and differ between processes that otherwise agree.
        return SharedParallelBudget.GetConfiguredName(limits.IsAdaptive) is null ? limits : limits with { SharedBudget = maxParallelism };
    }

    private static string? GetAdaptiveProfilePath(ICommandLineOptions commandLineOptions)
    {
        string? configured = null;
        if (commandLineOptions.TryGetOptionArgumentList(AdaptiveParallelismCommandProvider.AdaptiveProfile, out var args)
            && args.Length > 0
            && !string.IsNullOrWhiteSpace(args[0]))
        {
            configured = args[0].Trim();
        }
        else if (Environment.GetEnvironmentVariable(EnvironmentConstants.AdaptiveProfile) is { Length: > 0 } envPath
            && !string.IsNullOrWhiteSpace(envPath))
        {
            configured = envPath.Trim();
        }

        if (configured is null
            || configured.Equals("0", StringComparison.OrdinalIgnoreCase)
            || configured.Equals("false", StringComparison.OrdinalIgnoreCase)
            || configured.Equals("off", StringComparison.OrdinalIgnoreCase)
            || configured.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return AdaptiveExecutionProfile.ResolvePath(configured, Environment.ProcessorCount);
    }

    private static ParallelismLimits GetOwnParallelismLimits(ILogger logger, ICommandLineOptions commandLineOptions, out int maxParallelism)
    {
        maxParallelism = GetMaxParallelism(logger, commandLineOptions, out var isConfigured);

        var adaptive = commandLineOptions.IsOptionSet(AdaptiveParallelismCommandProvider.AdaptiveParallelism)
            || EnvironmentFlags.IsSet(EnvironmentConstants.AdaptiveParallelism)
#pragma warning disable TUNITEXP001 // Adaptive parallelism is experimental
            || TUnitSettings.Default.Parallelism.Adaptive;
#pragma warning restore TUNITEXP001

        if (!adaptive)
        {
            return ParallelismLimits.Fixed(maxParallelism);
        }

        if (!AdaptiveParallelismController.IsSupported)
        {
            // An adaptive limit starts at the default and relies on the controller to raise
            // it, so without a controller it would hold a configured maximum down.
            logger.LogDebug("Adaptive parallelism requires .NET 8 or later on Windows, Linux or macOS; the parallel test limit stays fixed");
            return ParallelismLimits.Fixed(maxParallelism);
        }

#pragma warning disable TUNITEXP001 // Adaptive parallelism is experimental
        var adaptiveMinimum = GetAdaptiveBound(
            commandLineOptions,
            AdaptiveParallelismCommandProvider.AdaptiveMinParallelTests,
            EnvironmentConstants.AdaptiveMinParallelTests,
            TUnitSettings.Default.Parallelism.AdaptiveMinimumParallelTests);

        var adaptiveMaximum = GetAdaptiveBound(
            commandLineOptions,
            AdaptiveParallelismCommandProvider.AdaptiveMaxParallelTests,
            EnvironmentConstants.AdaptiveMaxParallelTests,
            TUnitSettings.Default.Parallelism.AdaptiveMaximumParallelTests);
#pragma warning restore TUNITEXP001

        return GetAdaptiveLimits(isConfigured ? maxParallelism : null, Environment.ProcessorCount, adaptiveMinimum, adaptiveMaximum);
    }

    // Command line, then environment variable, then TUnitSettings: the order every limit uses.
    private static int? GetAdaptiveBound(ICommandLineOptions commandLineOptions, string optionName, string variableName, int? setting)
    {
        if (commandLineOptions.TryGetOptionArgumentList(optionName, out var args)
            && args.Length > 0
            && int.TryParse(args[0], out var fromCommandLine)
            && fromCommandLine > 0)
        {
            return fromCommandLine;
        }

        if (int.TryParse(Environment.GetEnvironmentVariable(variableName), out var fromEnvironment) && fromEnvironment > 0)
        {
            return fromEnvironment;
        }

        return setting;
    }

    /// <summary>
    /// The run starts at the limit a fixed run would use: the configured maximum, or 2 per
    /// processor. A configured maximum is also a hard upper bound; without one the limit may
    /// grow to 8 per processor. The limit never goes below a quarter of the default (or of a
    /// lower configured maximum), so pressure from elsewhere on the machine cannot stall the run.
    /// </summary>
    /// <remarks>
    /// The adaptive bounds replace the upper and the lower of those. The upper one wins when
    /// they cross, and the start moves inside them.
    /// </remarks>
    internal static ParallelismLimits GetAdaptiveLimits(
        int? configuredMaxParallelism,
        int processorCount,
        int? adaptiveMinimum = null,
        int? adaptiveMaximum = null)
    {
        var maximum = adaptiveMaximum ?? configuredMaxParallelism ?? processorCount * 8;
        var initial = Math.Min(configuredMaxParallelism ?? processorCount * 2, maximum);
        var minimum = Math.Min(adaptiveMinimum ?? Math.Max(1, Math.Min(initial, processorCount * 2) / 4), maximum);
        return new ParallelismLimits(Math.Max(initial, minimum), minimum, maximum) { PreferKeyedChains = true };
    }

    private static int GetMaxParallelism(ILogger logger, ICommandLineOptions commandLineOptions, out bool isConfigured)
    {
        // "Unlimited" (0) and no configuration both leave the choice of limit to TUnit.
        isConfigured = false;

        // "Unlimited" (caller passed 0) resolves to the same cap as the default path.
        // Parallel.ForEachAsync with MaxDegreeOfParallelism = -1 is truly unbounded —
        // with thousands of tests this saturates IOCP threads, so we always apply a cap.
        var defaultLimit = MaxParallelismLimiter.DefaultMaxParallelism;

        // Check command line argument first (highest priority)
        if (commandLineOptions.TryGetOptionArgumentList(
                MaximumParallelTestsCommandProvider.MaximumParallelTests,
                out var args) && args.Length > 0 && int.TryParse(args[0], out var maxParallelTests))
        {
            if (maxParallelTests == 0)
            {
                // 0 historically meant "unlimited"; we now treat it the same as the
                // default cap so the unlimited path is not a regression against the
                // default path.
                logger.LogDebug($"Maximum parallel tests: unlimited requested from command line, capped to default {defaultLimit} to avoid IOCP saturation");
                return defaultLimit;
            }

            if (maxParallelTests > 0)
            {
                logger.LogDebug($"Maximum parallel tests limit set to {maxParallelTests} (from command line)");
                isConfigured = true;
                return maxParallelTests;
            }
        }

        // Check environment variable (second priority)
        if (Environment.GetEnvironmentVariable(EnvironmentConstants.MaxParallelTests) is string envVar
            && int.TryParse(envVar, out var envLimit))
        {
            if (envLimit == 0)
            {
                logger.LogDebug($"Maximum parallel tests: unlimited requested from TUNIT_MAX_PARALLEL_TESTS, capped to default {defaultLimit} to avoid IOCP saturation");
                return defaultLimit;
            }

            if (envLimit > 0)
            {
                logger.LogDebug($"Maximum parallel tests limit set to {envLimit} (from TUNIT_MAX_PARALLEL_TESTS environment variable)");
                isConfigured = true;
                return envLimit;
            }
        }

        // Check TUnitSettings (third priority — code-level project defaults)
        if (TUnitSettings.Default.Parallelism.MaximumParallelTests is { } codeLimit)
        {
            if (codeLimit == 0)
            {
                logger.LogDebug($"Maximum parallel tests: unlimited requested from TUnitSettings, capped to default {defaultLimit} to avoid IOCP saturation");
                return defaultLimit;
            }

            logger.LogDebug($"Maximum parallel tests limit set to {codeLimit} (from TUnitSettings)");
            isConfigured = true;
            return codeLimit;
        }

        // Default: 2x CPU cores (see MaxParallelismLimiter.DefaultMaxParallelism)
        // Users can override via --maximum-parallel-tests or TUNIT_MAX_PARALLEL_TESTS
        logger.LogDebug($"Maximum parallel tests limit defaulting to {defaultLimit} ({Environment.ProcessorCount} processors * 2)");
        return defaultLimit;
    }
}
