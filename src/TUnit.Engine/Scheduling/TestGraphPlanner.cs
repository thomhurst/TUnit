using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;
using TUnit.Engine.Services;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Builds the nodes of the scheduling graph from tests: each test's parallel constraints
/// become the resources it takes, and the order described at <see cref="PlanAsync"/> becomes
/// their rank. The edges are the tests' own dependencies, which the
/// <see cref="TestDispatcher"/> wires when it adds the nodes.
/// </summary>
/// <remarks>
/// Used by one thread at a time: the scheduler before the dispatcher starts, then the
/// dispatcher loop for dynamic tests.
/// </remarks>
internal sealed class TestGraphPlanner(
    ParallelLimitLockProvider parallelLimitLockProvider,
    MaxParallelismLimiter maxParallelismLimiter,
    TUnitFrameworkLogger logger)
{
    private readonly ParallelLimitLockProvider _parallelLimitLockProvider = parallelLimitLockProvider;
    private readonly MaxParallelismLimiter _maxParallelismLimiter = maxParallelismLimiter;
    private readonly TUnitFrameworkLogger _logger = logger;

    // Every node gets a unique, increasing rank, so dynamic tests follow the tests planned
    // before them in their phase.
    private long _nextRank;
    private int _nextBatch;

    /// <summary>
    /// Turns tests into graph nodes: their parallel constraints become the resources they take,
    /// and the order below becomes their rank.
    /// </summary>
    /// <remarks>
    /// Order (the rules users rely on):
    /// <list type="bullet">
    /// <item>All tests are first sorted by [ExecutionPriority] (highest first), class name, then
    /// [NotInParallel] Order; each phase keeps that order unless stated otherwise.</item>
    /// <item>Phase 0: keyed [NotInParallel] tests (by priority, then ascending Order, then class:
    /// #7088, #1033) before unconstrained tests so serial chains claim slots early (#7915);
    /// unconstrained tests optionally longest-first (adaptive profile); then a stable sort by
    /// priority, so [ExecutionPriority] wins over both.</item>
    /// <item>Phase 1: each ParallelGroup in the order its first test appears, its tests by the
    /// group's Order; then the [NotInParallel] tests of each group, keyed like phase 0 (a
    /// keyless [NotInParallel] in a group is a key of the group's own), apart from the group's
    /// other tests.</item>
    /// <item>Phase 2: global [NotInParallel] tests alone, by class, priority, then Order
    /// (#3001, #3002, #3015).</item>
    /// </list>
    /// </remarks>
    public async ValueTask<List<SchedulerNode>> PlanAsync(List<AbstractExecutableTest> tests, bool isDynamic)
    {
        AddUnscheduledDependencies(tests);

        var trace = _logger.IsTraceEnabled ? new List<string>() : null;
        // Counted while reading the constraints, so the lists below are sized once: each can
        // hold most of a large run.
        var sorted = new List<Candidate>(tests.Count);
        int keyedCount = 0, exclusiveCount = 0, parallelCount = 0;
        foreach (var test in tests)
        {
            var candidate = new Candidate(test);
            sorted.Add(candidate);
            if (candidate.Group is not null)
            {
                continue;
            }

            if (!candidate.NotInParallel.Declared)
            {
                parallelCount++;
            }
            else if (candidate.NotInParallel.Exclusive)
            {
                exclusiveCount++;
            }
            else
            {
                keyedCount++;
            }
        }

        sorted.Sort(static (a, b) =>
        {
            var priority = ((int) b.Priority.Priority).CompareTo((int) a.Priority.Priority);
            if (priority != 0)
            {
                return priority;
            }

            var className = string.CompareOrdinal(a.ClassName, b.ClassName);
            return className != 0 ? className : a.SortOrder.CompareTo(b.SortOrder);
        });

        var keyed = new List<Candidate>(keyedCount);
        var parallel = new AbstractExecutableTest[parallelCount];
        parallelCount = 0;
        var groups = new Dictionary<string, SortedDictionary<int, List<AbstractExecutableTest>>>();
        var keyedInGroups = new Dictionary<string, List<Candidate>>();
        var exclusive = new List<Candidate>(exclusiveCount);
        foreach (var candidate in sorted)
        {
            var test = candidate.Test;
            if (candidate.Group is { } group)
            {
                if (candidate.NotInParallel.Declared)
                {
                    trace?.Add($"Test '{test.TestId}': → ConstrainedParallelGroup '{group.Group}' + NotInParallel{LimiterInfo(test)}");
                    GetOrAdd(keyedInGroups, group.Group).Add(candidate);
                }
                else
                {
                    trace?.Add($"Test '{test.TestId}': → ParallelGroup '{group.Group}'{LimiterInfo(test)}");
                    var byOrder = GetOrAdd(groups, group.Group);
                    if (!byOrder.TryGetValue(group.Order, out var inOrder))
                    {
                        byOrder.Add(group.Order, inOrder = []);
                    }

                    inOrder.Add(test);
                }
            }
            else if (candidate.NotInParallel.Declared)
            {
                trace?.Add(candidate.NotInParallel.Exclusive || candidate.NotInParallel.Keys.Count == 0
                    ? $"Test '{test.TestId}': → NotInParallel{LimiterInfo(test)}"
                    : $"Test '{test.TestId}': → NotInParallel (keys: {string.Join(", ", candidate.NotInParallel.Keys)}){LimiterInfo(test)}");
                (candidate.NotInParallel.Exclusive ? exclusive : keyed).Add(candidate);
            }
            else
            {
                trace?.Add($"Test '{test.TestId}': → Parallel (no constraints){LimiterInfo(test)}");
                parallel[parallelCount++] = test;
            }
        }

        var nodes = new List<SchedulerNode>(tests.Count);
        var batch = _nextBatch++;

        // Phase 0: keyed [NotInParallel] and unconstrained tests run side by side.
        keyed.Sort(CompareKeyed);
        var ungrouped = new List<(SchedulerNode Node, int Priority, int Index)>(keyed.Count + parallel.Length);
        foreach (var candidate in keyed)
        {
            var node = CreateNode(candidate.Test, phase: 0, SchedulingMode.Ungrouped, group: null, candidate.NotInParallel.Keys);
            ungrouped.Add((node, (int) candidate.Priority.Priority, ungrouped.Count));
        }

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
            AddRanked(nodes, node);
        }

        // Phase 1: each ParallelGroup runs on its own; groups follow each other in this order.
        foreach (var group in groups)
        {
            foreach (var inOrder in group.Value.Values)
            {
                foreach (var test in inOrder)
                {
                    AddRanked(nodes, CreateNode(test, phase: 1, SchedulingMode.Group, group.Key, keys: []));
                }
            }
        }

        // A group's [NotInParallel] tests run after its other tests, never beside them: a group
        // of their own, whose keys keep them apart from each other.
        foreach (var group in keyedInGroups)
        {
            group.Value.Sort(CompareKeyed);
            var constrained = ConstraintReport.ParallelGroupKey(group.Key);
            foreach (var candidate in group.Value)
            {
                AddRanked(nodes, CreateNode(candidate.Test, phase: 1, SchedulingMode.Group, constrained, KeysInGroup(group.Key, candidate.NotInParallel)));
            }
        }

        // Phase 2: global [NotInParallel] tests, alone.
        exclusive.Sort(static (a, b) =>
        {
            var className = string.CompareOrdinal(a.ClassName, b.ClassName);
            return className != 0 ? className : a.Priority.CompareTo(b.Priority);
        });

        foreach (var candidate in exclusive)
        {
            candidate.Test.RequiresGlobalNotInParallelLock = true;
            AddRanked(nodes, CreateNode(candidate.Test, phase: 2, SchedulingMode.Exclusive, group: null, keys: []));
        }

        // The tests of one mode share its key, rather than each making the same string.
        string? ungroupedKey = null;
        Dictionary<string, string>? groupKeys = null;
        foreach (var node in nodes)
        {
            node.Batch = batch;
            if (node.Mode == SchedulingMode.Ungrouped)
            {
                node.ModeKey = ungroupedKey ??= node.ModeKey;
            }
            else if (node.Mode == SchedulingMode.Group)
            {
                groupKeys ??= new Dictionary<string, string>(StringComparer.Ordinal);
                var group = node.Group ?? string.Empty;
                if (groupKeys.TryGetValue(group, out var key))
                {
                    node.ModeKey = key;
                }
                else
                {
                    groupKeys.Add(group, node.ModeKey);
                }
            }
        }

        if (trace is not null)
        {
            trace.Add($"Planned {nodes.Count} {(isDynamic ? "dynamic " : "")}test(s): {parallel.Length} unconstrained, {keyed.Count} keyed [NotInParallel], {exclusive.Count} global [NotInParallel], {groups.Count + keyedInGroups.Count} ParallelGroup(s)");
            foreach (var message in trace)
            {
                await _logger.LogTraceAsync(message).ConfigureAwait(false);
            }
        }

        return nodes;
    }

    /// <summary>
    /// Keyed tests by priority (highest first), then ascending Order, with class name as a
    /// deterministic tie-break.
    /// </summary>
    private static int CompareKeyed(Candidate a, Candidate b)
    {
        var priority = a.Priority.CompareTo(b.Priority);
        return priority != 0 ? priority : string.CompareOrdinal(a.ClassName, b.ClassName);
    }

    /// <summary>
    /// A keyless [NotInParallel] inside a ParallelGroup means one at a time within the group: a
    /// key of the group's own, which no [NotInParallel("key")] and no other group can name.
    /// Keys the test asked for as well are kept beside it — they still exclude keyed tests
    /// outside this group.
    /// </summary>
    private static IReadOnlyList<string> KeysInGroup(string group, NotInParallelRequirement notInParallel)
    {
        if (!notInParallel.Exclusive)
        {
            return notInParallel.Keys;
        }

        var keys = new List<string>(notInParallel.Keys.Count + 1) { ConstraintReport.ParallelGroupKey(group) };
        NotInParallelRequirement.AddDistinctKeys(keys, notInParallel.Keys);
        return keys;
    }

    private static TValue GetOrAdd<TValue>(Dictionary<string, TValue> dictionary, string key)
        where TValue : new()
    {
        if (!dictionary.TryGetValue(key, out var value))
        {
            dictionary.Add(key, value = new TValue());
        }

        return value;
    }

    private static string LimiterInfo(AbstractExecutableTest test)
    {
        if (test.Context.ParallelLimiter is not { } limiter)
        {
            return "";
        }

        string limit;
        try
        {
            limit = limiter.Limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            // Fails the test when its node is made (see CreateNode), not the trace.
            limit = ex.GetType().Name;
        }

        return $" [ParallelLimiter: {limiter.GetType().Name} (limit: {limit})]";
    }

    /// <summary>A test with what its constraints ask for, read once for sorting.</summary>
    private readonly struct Candidate
    {
        public Candidate(AbstractExecutableTest test)
        {
            Test = test;
            ClassName = test.Context.ClassContext?.ClassType?.FullName ?? string.Empty;
            var constraints = test.Context.ParallelConstraints;
            NotInParallel = NotInParallelRequirement.Of(constraints);
            Priority = new TestPriority(test.Context.ExecutionPriority, NotInParallel.Order);
            // By index: a foreach over the interface would allocate an enumerator per test.
            for (var i = 0; i < constraints.Count; i++)
            {
                if (constraints[i] is ParallelGroupConstraint group)
                {
                    Group = group;
                    break;
                }
            }
        }

        public AbstractExecutableTest Test { get; }

        public string ClassName { get; }

        public NotInParallelRequirement NotInParallel { get; }

        /// <summary>[ExecutionPriority] and the earliest [NotInParallel] Order.</summary>
        public TestPriority Priority { get; }

        public ParallelGroupConstraint? Group { get; }

        /// <summary>The [NotInParallel] Order, after every test that declared one.</summary>
        public int SortOrder => NotInParallel.Declared ? NotInParallel.Order : int.MaxValue;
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

        // By index: a foreach over SortedList.Values would allocate an enumerator per test.
        var disposalOnly = test.Context.DisposalOnlyTrackedObjects;
        var levels = tracked.Values;
        for (var i = 0; i < levels.Count; i++)
        {
            foreach (var obj in levels[i])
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
            try
            {
                node.Limiter = _parallelLimitLockProvider.GetLock(parallelLimiter);
            }
            catch (Exception ex)
            {
                // An invalid [ParallelLimiter] (a limit that is not positive, or that throws)
                // fails only its own tests: the coordinator reports a test that failed before
                // it ran, as it does for a failed registration.
                test.SetResult(TestState.Failed, ex);
            }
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
