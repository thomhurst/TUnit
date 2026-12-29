using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Requests;
using TUnit.Core;
using TUnit.Engine.Building;
using TUnit.Engine.Building.Interfaces;
using TUnit.Engine.Constants;
using TUnit.Engine.Services;

namespace TUnit.Engine;

internal sealed class TestDiscoveryResult
{
    public List<AbstractExecutableTest> Tests { get; }
    public ExecutionContext? ExecutionContext { get; }

    public TestDiscoveryResult(List<AbstractExecutableTest> tests, ExecutionContext? executionContext)
    {
        Tests = tests;
        ExecutionContext = executionContext;
    }
}

/// Unified test discovery service using the pipeline architecture with streaming support
internal sealed class TestDiscoveryService : IDataProducer
{
    private readonly TestShard? _shard;
    private readonly TestExecutor _testExecutor;
    private readonly TestBuilderPipeline _testBuilderPipeline;
    private readonly TestFilterService _testFilterService;
    private readonly MetadataDependencyExpander _dependencyExpander;
    private readonly ConcurrentQueue<AbstractExecutableTest> _cachedTests = new();
    private readonly TestDependencyResolver _dependencyResolver;
    private readonly EagerFixtureInitializer _eagerFixtureInitializer;

#if NET
    internal ImpactSession Impact { get; set; } = null!;
#endif

    public string Uid => "TUnit";
    public string Version => "2.0.0";
    public string DisplayName => "TUnit Test Discovery";
    public string Description => "TUnit Unified Test Discovery Service";
    public Type[] DataTypesProduced => [typeof(TestNodeUpdateMessage)];

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public TestDiscoveryService(
        TestExecutor testExecutor,
        TestBuilderPipeline testBuilderPipeline,
        TestFilterService testFilterService,
        MetadataDependencyExpander dependencyExpander,
        TestDependencyResolver dependencyResolver,
        EagerFixtureInitializer eagerFixtureInitializer,
        TestShard? shard)
    {
        _shard = shard;
        _testExecutor = testExecutor;
        _dependencyResolver = dependencyResolver;
        _eagerFixtureInitializer = eagerFixtureInitializer;
        _testBuilderPipeline = testBuilderPipeline ?? throw new ArgumentNullException(nameof(testBuilderPipeline));
        _testFilterService = testFilterService;
        _dependencyExpander = dependencyExpander ?? throw new ArgumentNullException(nameof(dependencyExpander));
    }

    public async Task<TestDiscoveryResult> DiscoverTests(string testSessionId, ITestExecutionFilter? filter, CancellationToken cancellationToken, bool isForExecution)
    {
        await _testExecutor.ExecuteBeforeTestDiscoveryHooksAsync(cancellationToken).ConfigureAwait(false);

#if NET
        // Start session activity early so discovery spans can parent under it.
        if (isForExecution)
        {
            _testExecutor.TryStartSessionActivity();
        }
#endif

        var contextProvider = _testExecutor.GetContextProvider();
        contextProvider.BeforeTestDiscoveryContext.RestoreExecutionContext();

        var discoveryFilter = filter;
#if NET
        // Plan validation and shadow comparison need the inventory before type-level filtering.
        if (Impact.RequiresFullDiscovery)
        {
            discoveryFilter = null;
        }
#endif
        var allTests = await DiscoverAndResolveTestsAsync(testSessionId, discoveryFilter, isForExecution, cancellationToken).ConfigureAwait(false);

        // Add tests to context and run After(TestDiscovery) hooks before event receivers
        // This marks the end of the discovery phase, before registration begins
        contextProvider.TestDiscoveryContext.AddTests(ToContextList(allTests));
        await _testExecutor.ExecuteAfterTestDiscoveryHooksAsync(cancellationToken).ConfigureAwait(false);
        contextProvider.TestDiscoveryContext.RestoreExecutionContext();

        // Now invoke event receivers (registration phase)
        // ITestRegisteredEventReceiver can access dependency information and any state set by After(TestDiscovery) hooks
        await InvokePostResolutionEventsInParallelAsync(allTests).ConfigureAwait(false);

#if NET
        await Impact.PrepareAsync(allTests, cancellationToken).ConfigureAwait(false);
#endif
        // Apply the filter during discovery too — not just execution — so `--list-tests
        // --treenode-filter X` lists exactly the tests a run with X would execute. Only filter
        // when a real filter is present: bare `--list-tests` and IDE Test Explorer discovery send
        // null/NopFilter and must keep listing everything (including [Explicit] tests, which
        // FilterTests would otherwise strip). Filtering is side-effect-free (MatchesTest only
        // compares paths/properties), so unlike argument registration it is safe outside execution.
#pragma warning disable TPEXP
        var hasRealFilter = filter is not (null or NopFilter);
#pragma warning restore TPEXP
        var filteredTests = (isForExecution || hasRealFilter || _shard.HasValue)
            ? _testFilterService.FilterTests(filter, allTests)
            : allTests;

        if (isForExecution)
        {
            // Apply Impact before expanding dependencies so prerequisites still run.
            var excluded = Environment.GetEnvironmentVariable("TUNIT_IMPACT_EXCLUDED_COMPONENTS");
            if (!string.IsNullOrEmpty(excluded))
            {
                var inactive = new HashSet<string>(excluded.Split(';'), StringComparer.OrdinalIgnoreCase);
                filteredTests = filteredTests.Where(test =>
                    ImpactFilter.Include(test.Context.Metadata.TestDetails.CustomPropertiesIfCreated, inactive)).ToArray();
            }
        }
#if NET
        if (Impact.IsFiltering)
        {
            var matching = filteredTests.Count;
            filteredTests = filteredTests.Where(Impact.Include).ToArray();
            if (matching > 0 && filteredTests.Count == 0)
            {
                Impact.ReportEmptyIntersection();
            }
        }
#endif
        if (isForExecution || _shard.HasValue)
        {
            var expanded = ExpandPrerequisites(filteredTests);
#if NET
            Impact.Expect(filteredTests, expanded);
#endif
            filteredTests = [.. expanded];
        }

        var finalTests = filteredTests as List<AbstractExecutableTest> ?? [.. filteredTests];

        // Partition the full dependency closure before pruning hook contexts and registering tests.
        if (_shard is { Count: > 1 } shard)
        {
            shard.Apply(finalTests);
        }

        if (isForExecution && finalTests.Count != allTests.Count)
        {
            RemoveExcludedTestsFromHookContexts(allTests, finalTests);
        }

        await _testFilterService.RegisterTestsAsync(finalTests, isForExecution).ConfigureAwait(false);

        if (isForExecution)
        {
            // Last, so nothing here can fail and leave them running without the session that ends them.
            _eagerFixtureInitializer.Start(finalTests);
        }

        var finalContext = ExecutionContext.Capture();
        return new TestDiscoveryResult(finalTests, finalContext);
    }

    internal static HashSet<AbstractExecutableTest> ExpandPrerequisites(IEnumerable<AbstractExecutableTest> filteredTests)
    {
        var testsToInclude = new HashSet<AbstractExecutableTest>(filteredTests);
        var queue = new Queue<AbstractExecutableTest>(testsToInclude);

        while (queue.Count > 0)
        {
            var test = queue.Dequeue();
            foreach (var resolvedDep in test.Dependencies)
            {
                var dependency = resolvedDep.Test;
                if (testsToInclude.Add(dependency))
                {
                    queue.Enqueue(dependency);
                }
            }
        }

        return testsToInclude;
    }

    // Every built test was added to its ClassHookContext when its TestContext was created. Filters
    // that can only be evaluated after building (e.g. on properties added at discovery time) leave
    // tests in those contexts that will never run, so hooks would otherwise see them through
    // TestClasses/AllTests/TestCount and fire work for classes that are not part of the run.
    private static void RemoveExcludedTestsFromHookContexts(
        List<AbstractExecutableTest> allTests,
        List<AbstractExecutableTest> finalTests)
    {
        var testsToKeep = new HashSet<TestContext>(TUnit.Core.Helpers.ReferenceEqualityComparer<TestContext>.Instance);
        foreach (var test in finalTests)
        {
            testsToKeep.Add(test.Context);
        }

        var visitedClasses = new HashSet<ClassHookContext>(TUnit.Core.Helpers.ReferenceEqualityComparer<ClassHookContext>.Instance);
        foreach (var test in allTests)
        {
            var classContext = test.Context.ClassContext;
            if (!testsToKeep.Contains(test.Context) && visitedClasses.Add(classContext))
            {
                classContext.RetainTests(testsToKeep);
            }
        }
    }

    // Project the resolved tests onto their contexts into a pre-sized list.
    // TestDiscoveryContext.AddTests stores its argument directly when it is already an
    // IReadOnlyList<TestContext> and only calls ToArray() otherwise. A List<TestContext>
    // satisfies IReadOnlyList<TestContext>, so passing one means AddTests stores it as-is —
    // we pay a single pre-sized list allocation here instead of a lazy Select() enumerator
    // plus the ToArray() copy that a Select(...) projection would have forced inside AddTests.
    private static List<TestContext> ToContextList(List<AbstractExecutableTest> tests)
    {
        var contexts = new List<TestContext>(tests.Count);
        foreach (var test in tests)
        {
            contexts.Add(test.Context);
        }

        return contexts;
    }

    private async Task<List<AbstractExecutableTest>> DiscoverAndResolveTestsAsync(
        string testSessionId,
        ITestExecutionFilter? filter,
        bool isForExecution,
        CancellationToken cancellationToken)
    {
#if NET
        Activity? discoveryActivity = null;
        if (TUnitActivitySource.LifecycleSource.HasListeners())
        {
            var sessionActivity = _testExecutor.GetContextProvider().TestSessionContext.Activity;
            discoveryActivity = TUnitActivitySource.StartLifecycleActivity(
                "test discovery",
                ActivityKind.Internal,
                sessionActivity?.Context ?? default);
        }
#endif

        var allTests = new List<AbstractExecutableTest>();

        try
        {
#pragma warning disable TPEXP
            var isNopFilter = filter is NopFilter;
#pragma warning restore TPEXP
            if (filter == null || !isForExecution || isNopFilter)
            {
                var buildingContext = new Building.TestBuildingContext(isForExecution, Filter: null);
                await foreach (var test in DiscoverTestsStreamAsync(testSessionId, buildingContext, cancellationToken).ConfigureAwait(false))
                {
                    allTests.Add(test);
                }
            }
            else
            {
                // Use filter-aware collection to pre-filter by type before materializing all metadata
                var allMetadata = await _testBuilderPipeline.CollectTestMetadataAsync(testSessionId, filter).ConfigureAwait(false);
                var allMetadataList = allMetadata.ToList();

                var metadataToInclude = _dependencyExpander.ExpandToIncludeDependencies(allMetadataList, filter);

                // Apply 5-minute discovery timeout matching the streaming path (#4715)
                using var filterCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                filterCts.CancelAfter(EngineDefaults.DiscoveryTimeout);

                var buildingContext = new Building.TestBuildingContext(isForExecution, Filter: null);
                var tests = await _testBuilderPipeline.BuildTestsFromMetadataAsync(
                    metadataToInclude,
                    buildingContext,
                    filterCts.Token).ConfigureAwait(false);

                var testsList = tests.ToList();

                foreach (var test in testsList)
                {
                    _cachedTests.Enqueue(test);
                    _dependencyResolver.RegisterTest(test);
                }

                allTests.AddRange(testsList);
            }

            _dependencyResolver.BatchResolveDependencies(allTests);
            _testBuilderPipeline.PopulateAllDependencies(allTests);

            return allTests;
        }
#if NET
        catch (Exception ex)
        {
            TUnitActivitySource.RecordException(discoveryActivity, ex);
            throw;
        }
#else
        catch
        {
            throw;
        }
#endif
        finally
        {
#if NET
            discoveryActivity?.SetTag(TUnitActivitySource.TagTestCount, allTests.Count);
            TUnitActivitySource.StopActivity(discoveryActivity);
#endif
        }
    }

    private async IAsyncEnumerable<AbstractExecutableTest> DiscoverTestsStreamAsync(
        string testSessionId,
        Building.TestBuildingContext buildingContext,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(EngineDefaults.DiscoveryTimeout);

        var tests = await _testBuilderPipeline.BuildTestsAsync(testSessionId, buildingContext, metadataFilter: null, cts.Token).ConfigureAwait(false);

        foreach (var test in tests)
        {
            _dependencyResolver.RegisterTest(test);
            _cachedTests.Enqueue(test);
            yield return test;
        }
    }

    // NOTE: This streaming path never calls _testFilterService.RegisterTestsAsync, so yielded
    // tests have NOT had argument registration (shared-object creation + reference counting).
    // It currently has no callers; if it is ever wired into an execution path, tests must be
    // registered with isForExecution: true before they run, or property injection and shared
    // fixture disposal will silently break.
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Generic test instantiation requires MakeGenericType")]
    public async IAsyncEnumerable<AbstractExecutableTest> DiscoverTestsFullyStreamingAsync(
        string testSessionId,
        ITestExecutionFilter? filter,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await _testExecutor.ExecuteBeforeTestDiscoveryHooksAsync(cancellationToken).ConfigureAwait(false);

        var contextProvider = _testExecutor.GetContextProvider();

        var allTests = await DiscoverAndResolveTestsAsync(
            testSessionId, filter: null, isForExecution: false, cancellationToken).ConfigureAwait(false);

        // Add tests to context and run After(TestDiscovery) hooks before event receivers
        // This marks the end of the discovery phase, before registration begins
        contextProvider.TestDiscoveryContext.AddTests(ToContextList(allTests));
        await _testExecutor.ExecuteAfterTestDiscoveryHooksAsync(cancellationToken).ConfigureAwait(false);
        contextProvider.TestDiscoveryContext.RestoreExecutionContext();

        // Now invoke event receivers (registration phase)
        // ITestRegisteredEventReceiver can access dependency information and any state set by After(TestDiscovery) hooks
        await InvokePostResolutionEventsInParallelAsync(allTests).ConfigureAwait(false);

        var independentTests = new List<AbstractExecutableTest>();
        var dependentTests = new List<AbstractExecutableTest>();

        foreach (var test in allTests)
        {
            if (test.Dependencies.Length == 0)
            {
                independentTests.Add(test);
            }
            else
            {
                dependentTests.Add(test);
            }
        }

        foreach (var test in independentTests)
        {
            if (_testFilterService.MatchesTest(filter, test))
            {
                yield return test;
            }
        }

        var yieldedTests = new HashSet<string>(independentTests.Select(static t => t.TestId));

        // Kahn's algorithm: build in-degree map and reverse-dependency map for O(V+E) topological sort
        var inDegree = new Dictionary<string, int>(dependentTests.Count);
        var reverseDeps = new Dictionary<string, List<AbstractExecutableTest>>();

        foreach (var test in dependentTests)
        {
            var pendingCount = 0;
            foreach (var dep in test.Dependencies)
            {
                if (!yieldedTests.Contains(dep.Test.TestId))
                {
                    pendingCount++;
                }

                // Build reverse map: when dep.Test is yielded, this test's in-degree decreases
                var depId = dep.Test.TestId;
                if (!reverseDeps.TryGetValue(depId, out var dependents))
                {
                    dependents = [];
                    reverseDeps[depId] = dependents;
                }
                dependents.Add(test);
            }

            inDegree[test.TestId] = pendingCount;
        }

        // Seed queue with dependent tests whose dependencies are all already yielded
        var readyQueue = new Queue<AbstractExecutableTest>();
        foreach (var test in dependentTests)
        {
            if (inDegree[test.TestId] == 0)
            {
                readyQueue.Enqueue(test);
            }
        }

        var yieldedCount = 0;
        while (readyQueue.Count > 0)
        {
            var test = readyQueue.Dequeue();
            yieldedCount++;

            if (_testFilterService.MatchesTest(filter, test))
            {
                yield return test;
            }

            yieldedTests.Add(test.TestId);

            // Decrement in-degree for all tests that depend on this one
            if (reverseDeps.TryGetValue(test.TestId, out var dependentsOfTest))
            {
                foreach (var dependent in dependentsOfTest)
                {
                    var newDegree = --inDegree[dependent.TestId];
                    if (newDegree == 0)
                    {
                        readyQueue.Enqueue(dependent);
                    }
                }
            }
        }

        // Cycle-break fallback: if some tests remain, their dependency graph has a cycle.
        // Yield them without respecting order — CircularDependencyDetector will report
        // the cycle with a proper error during scheduling.
        if (yieldedCount < dependentTests.Count)
        {
            foreach (var test in dependentTests)
            {
                if (!yieldedTests.Contains(test.TestId))
                {
                    if (_testFilterService.MatchesTest(filter, test))
                    {
                        yield return test;
                    }
                }
            }
        }
    }



    private Task InvokePostResolutionEventsInParallelAsync(List<AbstractExecutableTest> allTests)
    {
        return Utilities.ParallelMap.ForEachParallelAsync(
            allTests,
            test => _testBuilderPipeline.InvokePostResolutionEventsAsync(test),
            Environment.ProcessorCount);
    }

    private Dictionary<AbstractExecutableTest, IReadOnlyList<AbstractExecutableTest>> _deferredReplacements = new();
    internal int CachedTestsVersion { get; private set; }

    internal void ReplaceDeferredTests(
        IReadOnlyList<(AbstractExecutableTest Placeholder, IReadOnlyList<AbstractExecutableTest> Children)> expansions)
    {
        // Publish replacements before scheduling. Keep the original discovery queue so later
        // discovery requests and unselected tests remain visible as well.
        var replacements = new Dictionary<AbstractExecutableTest, IReadOnlyList<AbstractExecutableTest>>(_deferredReplacements);
        foreach (var (placeholder, children) in expansions)
        {
            if (children.Count > 0)
            {
                replacements[placeholder] = children;
            }
        }

        if (replacements.Count == _deferredReplacements.Count)
        {
            return;
        }

        _deferredReplacements = replacements;
        CachedTestsVersion++;
    }

    public IEnumerable<TestContext> GetCachedTestContexts()
    {
        var list = new List<TestContext>(_cachedTests.Count);
        var replacements = _deferredReplacements;
        foreach (var test in _cachedTests)
        {
            if (replacements.TryGetValue(test, out var children))
            {
                foreach (var child in children)
                {
                    list.Add(child.Context);
                }
            }
            else
            {
                // Empty and failed placeholders remain completed lookup targets.
                list.Add(test.Context);
            }
        }
        return list;
    }
}
