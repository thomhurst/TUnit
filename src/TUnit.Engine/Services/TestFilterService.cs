#pragma warning disable TPEXP

using System.Collections.Concurrent;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Requests;
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;
using TUnit.Engine.Building;
using TUnit.Engine.Extensions;
using TUnit.Engine.Logging;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Services;

internal class TestFilterService(TUnitFrameworkLogger logger, TestArgumentRegistrationService testArgumentRegistrationService)
{
    private static readonly ConcurrentDictionary<Type, bool> _explicitClassCache = new();
    private HashSet<string>? _uidFilterSet;
    public IReadOnlyCollection<AbstractExecutableTest> FilterTests(ITestExecutionFilter? testExecutionFilter, IReadOnlyCollection<AbstractExecutableTest> testNodes)
    {
        if (testExecutionFilter is null or NopFilter)
        {
            logger.LogTrace("No test filter found.");

            return FilterOutExplicitTests(testNodes);
        }

        logger.LogTrace($"Test filter is: {testExecutionFilter.GetType().Name}");

        // Pre-allocate capacity to avoid resizing during filtering
        var capacity = testNodes is ICollection<AbstractExecutableTest> col ? col.Count : 16;
        var filteredTests = new List<AbstractExecutableTest>(capacity);
        var filteredExplicitTests = new List<AbstractExecutableTest>(capacity / 4); // Estimate ~25% explicit tests

        foreach (var test in testNodes)
        {
            if (MatchesTest(testExecutionFilter, test))
            {
                if (IsExplicitTest(test))
                {
                    filteredExplicitTests.Add(test);
                }
                else
                {
                    filteredTests.Add(test);
                }
            }
        }

        if (filteredTests.Count > 0)
        {
            logger.LogTrace($"Filter matched {filteredTests.Count} non-explicit tests. Excluding {filteredExplicitTests.Count} explicit tests.");
            return filteredTests;
        }

        if (filteredExplicitTests.Count > 0)
        {
            logger.LogTrace($"Filter matched only explicit tests. Running {filteredExplicitTests.Count} explicit tests.");
            return filteredExplicitTests;
        }

        return filteredTests;
    }

    private async Task InvokeTestRegisteredReceiver(ITestRegisteredEventReceiver receiver, TestRegisteredContext context,
        HashSet<ITestRegisteredEventReceiver> invokedReceivers)
    {
        // Record identity before invoking: a receiver can install itself as an executor.
        if (!invokedReceivers.Add(receiver))
        {
            return;
        }

        try
        {
            await receiver.OnTestRegistered(context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await logger.LogErrorAsync($"Error in test registered event receiver: {ex.Message}").ConfigureAwait(false);
            throw;
        }
    }

    private async Task InvokeTestRegisteredReceivers(ITestRegisteredEventReceiver[] receivers, TestRegisteredContext context,
        HashSet<ITestRegisteredEventReceiver> invokedReceivers)
    {
        foreach (var receiver in receivers)
        {
            await InvokeTestRegisteredReceiver(receiver, context, invokedReceivers).ConfigureAwait(false);

            // Dynamically installed executor callbacks run after their installer, regardless of their
            // own Order. The shared identity set also covers executors in the original receiver list.
            while (context.TryDequeueExecutorEventReceiver(out var executorReceiver))
            {
                await InvokeTestRegisteredReceiver(executorReceiver, context, invokedReceivers).ConfigureAwait(false);
            }
        }
    }

    private static TestRegisteredContext CreateTestRegisteredContext(TestContext testContext)
    {
        var discoveredTest = new DiscoveredTest<object>
        {
            TestContext = testContext
        };

        testContext.InternalDiscoveredTest = discoveredTest;

        return new TestRegisteredContext(testContext)
        {
            DiscoveredTest = discoveredTest
        };
    }

    private async Task RegisterTest(AbstractExecutableTest test, bool isForExecution, TestBuilderPipeline? deferredDiscovery)
    {
        try
        {
            // A failing discovery receiver must fail only this row and still track its arguments.
            if (deferredDiscovery != null)
            {
                await deferredDiscovery.InvokePostResolutionEventsAsync(test).ConfigureAwait(false);
            }

            await RegisterTestCore(test, isForExecution).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Registration callbacks are user code. Preserve the failure on this test so
            // neither sequential nor parallel registration aborts the rest of the request.
            if (isForExecution)
            {
                try
                {
                    // Track only objects that already exist. Tracking is idempotent if
                    // argument registration completed before a later callback failed.
                    testArgumentRegistrationService.TrackSkippedTestArguments(test.Context);
                }
                catch (Exception trackingException)
                {
                    logger.LogDebug($"Could not track the objects of registration-failed test '{test.TestId}' for disposal: {trackingException.Message}");
                }
            }

            // A callback failure takes precedence over an earlier request to skip.
            test.Context.SkipReason = null;
            test.SetResult(TestState.Failed, ex);
        }
        finally
        {
            // Deferred placeholders are reported as containers; only their expanded children run.
            if (!isForExecution || test is DeferredEnumerationExecutableTest)
            {
                await TestOnDisposeRaiser.CompleteRegistrationAsync(test, logger).ConfigureAwait(false);
            }
            // Callbacks may have changed display formatting before failing.
            test.Context.InvalidateDisplayNameCache();
        }
    }

    private async Task RegisterTestCore(AbstractExecutableTest test, bool isForExecution)
    {
        var registeredReceivers = test.Context.GetTestRegisteredReceivers();
        TestRegisteredContext? registeredContext = null;
        HashSet<ITestRegisteredEventReceiver>? invokedReceivers = null;

        // Invoke event receivers BEFORE argument registration so that SkipAttribute
        // and other ITestRegisteredEventReceiver implementations can set SkipReason
        // before any potentially expensive data source initialization occurs.
        // This is critical for derived SkipAttribute subclasses (e.g., skip-in-CI attributes)
        // that need to prevent ClassDataSource initialization when the test should be skipped.
        if (registeredReceivers.Length > 0)
        {
            registeredContext = CreateTestRegisteredContext(test.Context);
            invokedReceivers = new HashSet<ITestRegisteredEventReceiver>(Core.Helpers.ReferenceEqualityComparer<object>.Instance);

            await InvokeTestRegisteredReceivers(registeredReceivers, registeredContext, invokedReceivers).ConfigureAwait(false);
        }

        HashSet<AsyncEvent<TestContext>.Invocation>? invokedDelegates = null;
        await InvokeRegistrationDelegatesAsync().ConfigureAwait(false);

        async Task InvokeRegistrationDelegatesAsync()
        {
            if (test.Context.InternalEventsIfCreated?.OnTestRegistered is not { } onRegistered)
            {
                return;
            }

            // Snapshot because a handler can subscribe another handler while it runs.
            // Invocation identity preserves duplicate subscriptions while skipping the earlier pass.
            foreach (var handler in onRegistered.InvocationList)
            {
                invokedDelegates ??= [];
                if (invokedDelegates.Add(handler))
                {
                    await handler.InvokeAsync(test.Context, test.Context).ConfigureAwait(false);
                }
            }
        }

        // If the test was marked as skipped by an event receiver, skip argument registration entirely.
        // This avoids initializing expensive shared data sources (e.g., WebApplicationFactory)
        // for tests that will never execute.
        if (!string.IsNullOrEmpty(test.Context.SkipReason))
        {
            // The builder has already created this row's argument objects, so track them (without
            // resolving or initializing anything) to dispose them when the skipped test completes (#7156).
            if (isForExecution)
            {
                try
                {
                    testArgumentRegistrationService.TrackSkippedTestArguments(test.Context);
                }
                catch (Exception ex)
                {
                    // A property getter in the arguments' object graph threw. The test still never
                    // runs, so it stays skipped rather than failing the whole run. Its root objects
                    // are still tracked, so they are disposed when it completes (#7213).
                    // Tracking is synchronous and takes no cancellation token, so an
                    // OperationCanceledException here can only come from that user getter, never from
                    // run cancellation; it is contained like any other getter failure.
                    logger.LogDebug($"Could not track the objects of skipped test '{test.Context.Metadata.TestDetails.TestId}' for disposal: {ex.Message}");
                }
            }

            return;
        }

        // Argument registration creates shared data-source objects and increments their
        // reference counts. Only do this for tests that will actually execute — those counts
        // are only ever decremented on test completion, so registering during discovery-only
        // requests would create fixtures as a side effect and leak them forever (#6151).
        if (isForExecution)
        {
            var argumentsRegistered = false;

            try
            {
                await testArgumentRegistrationService.RegisterTestArgumentsAsync(test.Context).ConfigureAwait(false);
                argumentsRegistered = true;
            }
            catch (Exception ex)
            {
                // Mark the test as failed - event receivers have already run above
                test.SetResult(TestState.Failed, ex);
            }

            // Injected property values only exist now, after argument registration resolved them,
            // and those values can themselves be registered receivers (e.g. a shared fixture that
            // calls SetParallelLimiter). Argument registration dropped the receiver caches, so the
            // rebuilt list includes them; the shared identity set skips receivers that already ran (#7290).
            if (argumentsRegistered &&
                test.Context.Metadata.TestDetails.TestClassInjectedPropertyArguments.Count > 0)
            {
                registeredContext ??= CreateTestRegisteredContext(test.Context);
                invokedReceivers ??= new HashSet<ITestRegisteredEventReceiver>(Core.Helpers.ReferenceEqualityComparer<object>.Instance);

                await InvokeTestRegisteredReceivers(test.Context.GetTestRegisteredReceivers(), registeredContext, invokedReceivers).ConfigureAwait(false);
            }

            if (argumentsRegistered)
            {
                await InvokeRegistrationDelegatesAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Registers tests by invoking event receivers and argument registration.
    /// Parallelized for 8+ tests. Concurrency contract: RegisterTest operates on
    /// per-test state (TestContext), and shared services (EventReceiverRegistry,
    /// TestArgumentRegistrationService) use ConcurrentDictionary internally.
    /// ITestRegisteredEventReceiver implementations must be thread-safe.
    /// </summary>
    public async Task RegisterTestsAsync(IEnumerable<AbstractExecutableTest> tests, bool isForExecution, TestBuilderPipeline? deferredDiscovery = null)
    {
        var testList = tests as IReadOnlyList<AbstractExecutableTest> ?? tests.ToList();

        if (testList.Count < 8)
        {
            foreach (var test in testList)
            {
                await RegisterTest(test, isForExecution, deferredDiscovery).ConfigureAwait(false);
            }
            return;
        }

        await Parallel.ForEachAsync(
            testList,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            async (test, _) => await RegisterTest(test, isForExecution, deferredDiscovery).ConfigureAwait(false)
        ).ConfigureAwait(false);
    }

    public bool MatchesTest(ITestExecutionFilter? testExecutionFilter, AbstractExecutableTest executableTest)
    {
#pragma warning disable TPEXP
        var shouldRunTest = testExecutionFilter switch
        {
            null => true,
            NopFilter => true,
            TestNodeUidListFilter testNodeUidListFilter => GetOrCreateUidFilterSet(testNodeUidListFilter).Contains(executableTest.TestId),
            TreeNodeFilter treeNodeFilter => CheckTreeNodeFilter(treeNodeFilter, executableTest),
            _ => UnhandledFilter(testExecutionFilter)
        };

        return shouldRunTest;
#pragma warning restore TPEXP
    }

    private HashSet<string> GetOrCreateUidFilterSet(
#pragma warning disable TPEXP
        TestNodeUidListFilter filter
#pragma warning restore TPEXP
    )
    {
        // Fast path: avoid closure allocation when already initialized
        if (_uidFilterSet is { } cached)
        {
            return cached;
        }

        return LazyInitializer.EnsureInitialized(ref _uidFilterSet, () =>
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var uid in filter.TestNodeUids)
            {
                set.Add(uid.Value);
            }
            return set;
        })!;
    }

    private string BuildPath(AbstractExecutableTest test)
    {
        // Return cached path if available
        if (test.CachedFilterPath != null)
        {
            return test.CachedFilterPath;
        }

        var metadata = test.Metadata;

        var classMetadata = test.Context.Metadata.TestDetails.MethodMetadata.Class;
        var assemblyName = classMetadata.Assembly.Name ?? metadata.TestClassType.Assembly.GetName().Name ?? "*";
        var namespaceName = classMetadata.Namespace ?? "*";
        var classTypeName = GetNestedClassName(classMetadata);

        var path = $"/{assemblyName}/{namespaceName}/{classTypeName}/{metadata.TestMethodName}";

        // Cache the path for future calls
        test.CachedFilterPath = path;

        return path;
    }

    private bool CheckTreeNodeFilter(
#pragma warning disable TPEXP
        TreeNodeFilter treeNodeFilter,
#pragma warning restore TPEXP
        AbstractExecutableTest executableTest)
    {
        var path = BuildPath(executableTest);

        var propertyBag = BuildPropertyBag(executableTest);

        var matches = treeNodeFilter.MatchesFilter(path, propertyBag);

        if (!matches)
        {
            logger.LogTrace($"Test {executableTest.TestId} with path '{path}' did not match treenode filter");
        }

        return matches;
    }

    private bool UnhandledFilter(ITestExecutionFilter testExecutionFilter)
    {
        logger.LogWarning($"Filter is Unhandled Type: {testExecutionFilter.GetType().FullName}");
        return true;
    }

    private PropertyBag BuildPropertyBag(AbstractExecutableTest test)
    {
        // Return cached PropertyBag if available
        if (test.CachedPropertyBag is PropertyBag cachedBag)
        {
            return cachedBag;
        }

        var propertyBag = new PropertyBag();

        if (test.Context.Metadata.TestDetails.CategoriesIfCreated is { } categories)
        {
            foreach (var category in categories)
            {
                propertyBag.Add(new TestMetadataProperty(category));
                propertyBag.Add(new TestMetadataProperty("Category", category));
            }
        }

        // Replace LINQ with manual loop for better performance in hot path
        if (test.Context.Metadata.TestDetails.CustomPropertiesIfCreated is { } customProperties)
        {
            foreach (var propertyEntry in customProperties)
            {
                foreach (var value in propertyEntry.Value)
                {
                    propertyBag.Add(new TestMetadataProperty(propertyEntry.Key, value));
                }
            }
        }

        // Cache the PropertyBag for future calls
        test.CachedPropertyBag = propertyBag;

        return propertyBag;
    }

    private bool IsExplicitTest(AbstractExecutableTest test)
    {
        if (test.Context.Metadata.TestDetails.HasAttribute<ExplicitAttribute>())
        {
            return true;
        }

        var testClassType = test.Context.Metadata.TestDetails.ClassType;
        return _explicitClassCache.GetOrAdd(testClassType,
            static t => t.GetCustomAttributes(typeof(ExplicitAttribute), true).Length > 0);
    }

    private IReadOnlyCollection<AbstractExecutableTest> FilterOutExplicitTests(IReadOnlyCollection<AbstractExecutableTest> testNodes)
    {
        // Pre-allocate assuming most tests are not explicit
        var capacity = testNodes is ICollection<AbstractExecutableTest> col ? col.Count : testNodes.Count;
        var filteredTests = new List<AbstractExecutableTest>(capacity);

        foreach (var test in testNodes)
        {
            if (!IsExplicitTest(test))
            {
                filteredTests.Add(test);
            }
            else
            {
                logger.LogTrace($"Test {test.TestId} is explicit and no filter was specified, skipping.");
            }
        }

        return filteredTests;
    }

    /// <summary>
    /// Builds the nested class name from ClassMetadata by walking the Parent chain.
    /// Returns names joined with '+' (e.g., "OuterClass+InnerClass").
    /// Fills array in root-to-leaf order to avoid List + Reverse allocation.
    /// </summary>
    internal static string GetNestedClassName(ClassMetadata classMetadata)
    {
        if (classMetadata.Parent == null)
        {
            return classMetadata.Name;
        }

        // Count depth first
        var depth = 0;
        var current = classMetadata;
        while (current != null)
        {
            depth++;
            current = current.Parent;
        }

        // Fill array in root-to-leaf order (avoids Reverse)
        var hierarchy = new string[depth];
        current = classMetadata;
        for (var i = depth - 1; i >= 0; i--)
        {
            hierarchy[i] = current!.Name;
            current = current.Parent;
        }

        return string.Join('+', hierarchy);
    }
}
