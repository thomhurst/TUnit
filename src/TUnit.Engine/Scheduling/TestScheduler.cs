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
    private readonly ITUnitMessageBus _messageBus;
    private readonly TestStateManager _testStateManager;
    private readonly TestRunner _testRunner;
    private readonly CircularDependencyDetector _circularDependencyDetector;
    private readonly HookExecutor _hookExecutor;
    private readonly AfterHookPairTracker _afterHookPairTracker;
    private readonly StaticPropertyHandler _staticPropertyHandler;
    private readonly IDynamicTestQueue _dynamicTestQueue;
    private readonly MaxParallelismLimiter _maxParallelismLimiter;
    private readonly ParallelLimitLockProvider _parallelLimitLockProvider;

    // Dynamic tests the dispatcher has scheduled, or left in the queue, so the ones that never
    // started are released (and reported, in a cancelled run). Null until the first dynamic test
    // arrives. Written by the dispatcher loop, and by the scheduler once the loop has finished.
    private List<AbstractExecutableTest>? _dynamicTests;

    private readonly TestGraphPlanner _planner;

    // Active constraint audit tracker when --audit-parallel-constraints is enabled.
    private ConstraintAuditTracker? _auditTracker;

    private readonly IScopeOpenings _scopeOpenings;

    public TestScheduler(
        TUnitFrameworkLogger logger,
        ITUnitMessageBus messageBus,
        MaxParallelismLimiter maxParallelismLimiter,
        TestStateManager testStateManager,
        TestRunner testRunner,
        CircularDependencyDetector circularDependencyDetector,
        HookExecutor hookExecutor,
        AfterHookPairTracker afterHookPairTracker,
        StaticPropertyHandler staticPropertyHandler,
        IDynamicTestQueue dynamicTestQueue,
        ParallelLimitLockProvider parallelLimitLockProvider,
        IScopeOpenings scopeOpenings)
    {
        _scopeOpenings = scopeOpenings;
        _logger = logger;
        _parallelLimitLockProvider = parallelLimitLockProvider;
        _messageBus = messageBus;
        _testStateManager = testStateManager;
        _testRunner = testRunner;
        _circularDependencyDetector = circularDependencyDetector;
        _hookExecutor = hookExecutor;
        _afterHookPairTracker = afterHookPairTracker;
        _staticPropertyHandler = staticPropertyHandler;
        _dynamicTestQueue = dynamicTestQueue;

        _maxParallelismLimiter = maxParallelismLimiter;
        _planner = new TestGraphPlanner(parallelLimitLockProvider, maxParallelismLimiter, logger);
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
            await _staticPropertyHandler.InitializeStaticPropertiesAsync(cancellationToken).ConfigureAwait(false);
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
            // Build the graph once: every test with its resources and its place in the order.
            var nodes = await _planner.PlanAsync(executableTests, isDynamic: false).ConfigureAwait(false);

            var dispatcher = new TestDispatcher(
                _testRunner,
                _maxParallelismLimiter,
                _dynamicTestQueue,
                _planDynamicTests ??= tests => PlanDynamicTestsAsync(tests, cancellationToken),
                ReportUnschedulableAsync,
                _logger,
                _scopeOpenings);

            await dispatcher.RunAsync(nodes, cancellationToken).ConfigureAwait(false);

            // Stopped by fail-fast or an abort before every test ran: the tests left are reported
            // below, and the framework reports the cancelled session. A run that had nothing left
            // to start completes normally, as before.
            if (dispatcher.StoppedWithTestsLeft)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            // The dispatcher has closed the queue: tests still in it never ran. They are reported
            // and released below with the dynamic tests it did not start.
            while (_dynamicTestQueue.TryDequeue(out var queued))
            {
                if (queued != null)
                {
                    (_dynamicTests ??= []).Add(queued);
                }
            }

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

    private Func<List<AbstractExecutableTest>, ValueTask<List<SchedulerNode>>>? _planDynamicTests;

    private async ValueTask<List<SchedulerNode>> PlanDynamicTestsAsync(List<AbstractExecutableTest> dynamicTests, CancellationToken cancellationToken)
    {
        TrackDynamicTests(dynamicTests);

        // Strip constraints on dynamically added tests too when auditing so they are
        // included in the audit report rather than silently obeying constraints.
        _auditTracker?.StripConstraints(dynamicTests);

        var tests = dynamicTests;
        if (HasDependencies(dynamicTests))
        {
            try
            {
                tests = await RemoveCircularDependenciesAsync(dynamicTests, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return [];
            }
        }

        // Planning appends dependencies the run did not select; a cancelled run reports and
        // releases them too.
        var selected = tests.Count;
        var nodes = await _planner.PlanAsync(tests, isDynamic: true).ConfigureAwait(false);
        if (tests.Count > selected)
        {
            TrackDynamicTests(tests.GetRange(selected, tests.Count - selected));
        }

        return nodes;
    }

    // Only the dispatcher loop writes this, and the cancelled-run report reads it after the
    // loop has finished, so it needs no locking.
    private void TrackDynamicTests(List<AbstractExecutableTest> dynamicTests)
    {
        (_dynamicTests ??= []).AddRange(dynamicTests);
    }

    private async ValueTask ReportUnschedulableAsync(List<AbstractExecutableTest> tests, Exception? reason)
    {
        foreach (var test in tests)
        {
            var exception = reason ?? new InvalidOperationException(
                $"Test {test.TestId} could not be scheduled: a test it depends on can never complete.");
            _testStateManager.MarkFailed(test, exception);
            TestSessionContext.Current?.MarkFailure();
            await _testRunner.CleanupUnstartedTestAsync(test).ConfigureAwait(false);
            await _messageBus.Failed(test.Context, exception, DateTimeOffset.UtcNow).ConfigureAwait(false);
        }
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
        return new ParallelismLimits(Math.Max(initial, minimum), minimum, maximum);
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
