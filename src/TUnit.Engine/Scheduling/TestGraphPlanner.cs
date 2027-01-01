using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;
using TUnit.Engine.Services;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Builds the nodes of the scheduling graph from tests: each test's parallel constraints
/// become the resources it takes, and the order <see cref="ITestGroupingService"/> puts the
/// tests in becomes their rank. The edges are the tests' own dependencies, which the
/// <see cref="TestDispatcher"/> wires when it adds the nodes.
/// </summary>
/// <remarks>
/// Used by one thread at a time: the scheduler before the dispatcher starts, then the
/// dispatcher loop for dynamic tests.
/// </remarks>
internal sealed class TestGraphPlanner(
    ITestGroupingService groupingService,
    ParallelLimitLockProvider parallelLimitLockProvider,
    MaxParallelismLimiter maxParallelismLimiter,
    TUnitFrameworkLogger logger)
{
    private readonly ITestGroupingService _groupingService = groupingService;
    private readonly ParallelLimitLockProvider _parallelLimitLockProvider = parallelLimitLockProvider;
    private readonly MaxParallelismLimiter _maxParallelismLimiter = maxParallelismLimiter;
    private readonly TUnitFrameworkLogger _logger = logger;

    // Every node gets a unique, increasing rank, so dynamic tests follow the tests planned
    // before them in their phase.
    private long _nextRank;
    private int _nextBatch;

    /// <summary>
    /// Turns tests into graph nodes: their parallel constraints become resources, and the order
    /// <see cref="ITestGroupingService"/> puts them in becomes their rank.
    /// </summary>
    public async ValueTask<List<SchedulerNode>> PlanAsync(List<AbstractExecutableTest> tests, bool isDynamic)
    {
        AddUnscheduledDependencies(tests);

        var grouped = await _groupingService.GroupTestsByConstraintsAsync(tests).ConfigureAwait(false);
        var nodes = new List<SchedulerNode>(tests.Count);
        var batch = _nextBatch++;

        // Phase 0: keyed [NotInParallel] and unconstrained tests run side by side. Keyed tests
        // come first so serial chains claim slots early (#7915); [ExecutionPriority] still wins.
        var ungrouped = new List<(SchedulerNode Node, int Priority, int Index)>(grouped.KeyedNotInParallel.Length + grouped.Parallel.Length);
        foreach (var (test, keys, _) in grouped.KeyedNotInParallel)
        {
            var node = CreateNode(test, phase: 0, SchedulingMode.Ungrouped, group: null, keys);
            ungrouped.Add((node, (int) test.Context.ExecutionPriority, ungrouped.Count));
        }

        var parallel = grouped.Parallel;
        _maxParallelismLimiter.Profile?.OrderLongestFirst(parallel);
        foreach (var test in parallel)
        {
            var node = CreateNode(test, phase: 0, SchedulingMode.Ungrouped, group: null, keys: []);
            ungrouped.Add((node, (int) test.Context.ExecutionPriority, ungrouped.Count));
        }

        ungrouped.Sort(static (a, b) =>
        {
            var priority = b.Priority.CompareTo(a.Priority);
            return priority != 0 ? priority : a.Index.CompareTo(b.Index);
        });

        foreach (var (node, _, _) in ungrouped)
        {
            node.Rank = _nextRank++;
            nodes.Add(node);
        }

        // Phase 1: each ParallelGroup runs on its own; groups follow each other in this order.
        foreach (var group in grouped.ParallelGroups)
        {
            foreach (var order in group.Value.Values)
            {
                foreach (var test in order)
                {
                    AddRanked(nodes, CreateNode(test, phase: 1, SchedulingMode.Group, group.Key, keys: []));
                }
            }
        }

        foreach (var group in grouped.ConstrainedParallelGroups)
        {
            foreach (var (test, keys, _) in group.Value.KeyedTests)
            {
                AddRanked(nodes, CreateNode(test, phase: 1, SchedulingMode.Group, group.Key, keys));
            }

            foreach (var test in group.Value.UnconstrainedTests)
            {
                AddRanked(nodes, CreateNode(test, phase: 1, SchedulingMode.Group, group.Key, keys: []));
            }
        }

        // Phase 2: global [NotInParallel] tests, alone, in their declared order.
        foreach (var test in grouped.NotInParallel)
        {
            test.RequiresGlobalNotInParallelLock = true;
            AddRanked(nodes, CreateNode(test, phase: 2, SchedulingMode.Exclusive, group: null, keys: []));
        }

        if (isDynamic && _logger.IsTraceEnabled)
        {
            await _logger.LogTraceAsync($"Planned {nodes.Count} dynamic test(s)").ConfigureAwait(false);
        }

        foreach (var node in nodes)
        {
            node.Batch = batch;
        }

        return nodes;
    }

    /// <summary>
    /// What the test shares with other tests and its first user opens: the objects it initializes
    /// that other tests can share (everything registration tracked for it — data sources,
    /// injected properties and what they hold — except objects it only disposes and objects
    /// initialized again for every attempt), and its class and assembly if they have Before or
    /// After hooks (their Before hooks then run once, in the first test that gets there).
    /// </summary>
    internal static IReadOnlyList<object> ScopesOf(AbstractExecutableTest test)
    {
        var testClass = test.Metadata.TestClassType;
        List<object>? scopes = null;
        if (TestExecutor.HasAssemblyHooks(testClass.Assembly))
        {
            (scopes ??= []).Add(testClass.Assembly);
        }

        if (TestExecutor.HasClassHooks(testClass))
        {
            (scopes ??= []).Add(testClass);
        }

        if (test.Context.TrackedObjectsIfCreated is not { Count: > 0 } tracked)
        {
            return scopes ?? (IReadOnlyList<object>) [];
        }

        var disposalOnly = test.Context.DisposalOnlyTrackedObjects;
        foreach (var level in tracked.Values)
        {
            foreach (var obj in level)
            {
                if (ObjectInitializer.IsInitializedOnce(obj) && disposalOnly?.Contains(obj) != true)
                {
                    (scopes ??= []).Add(obj);
                }
            }
        }

        return scopes ?? (IReadOnlyList<object>) [];
    }

    private void AddRanked(List<SchedulerNode> nodes, SchedulerNode node)
    {
        node.Rank = _nextRank++;
        nodes.Add(node);
    }

    private SchedulerNode CreateNode(AbstractExecutableTest test, int phase, SchedulingMode mode, string? group, IReadOnlyList<string> keys)
    {
        var node = new SchedulerNode(test)
        {
            Phase = phase,
            Mode = mode,
            Group = group,
            Keys = keys,
            Scopes = ScopesOf(test),
        };

        if (test.Context.ParallelLimiter is { } parallelLimiter)
        {
            node.Limiter = _parallelLimitLockProvider.GetLock(parallelLimiter);
        }

        return node;
    }

    // A test runs its dependencies even when they were not selected (a filter that matches only
    // the dependent, for example): add each one that is not in the run and has not run yet.
    internal static void AddUnscheduledDependencies(List<AbstractExecutableTest> tests)
    {
        if (!tests.Exists(static test => test.Dependencies.Length != 0))
        {
            return;
        }

        var scheduled = new HashSet<AbstractExecutableTest>(tests, TUnit.Core.Helpers.ReferenceEqualityComparer<AbstractExecutableTest>.Instance);
        for (var i = 0; i < tests.Count; i++)
        {
            foreach (var dependency in tests[i].Dependencies)
            {
                var target = dependency.Test;
                if (target.State == TestState.NotStarted && !target.HasStartedExecution && scheduled.Add(target))
                {
                    tests.Add(target);
                }
            }
        }
    }
}
