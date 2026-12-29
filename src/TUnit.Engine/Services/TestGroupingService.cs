#if NET
using System.Runtime.InteropServices;
#endif
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;
using TUnit.Engine.Models;
using TUnit.Engine.Scheduling;

namespace TUnit.Engine.Services;

/// <summary>
/// Service responsible for grouping tests based on their parallel constraints
/// </summary>
internal interface ITestGroupingService
{
    ValueTask<GroupedTests> GroupTestsByConstraintsAsync(IEnumerable<AbstractExecutableTest> tests);
}

internal sealed class TestGroupingService : ITestGroupingService
{
    private readonly TUnitFrameworkLogger _logger;

    public TestGroupingService(TUnitFrameworkLogger logger)
    {
        _logger = logger;
    }

    private struct TestSortKey
    {
        public int ExecutionPriority { get; init; }
        public string ClassFullName { get; init; } // Cached to avoid repeated property access
        public int NotInParallelOrder { get; init; }
        public NotInParallelRequirement NotInParallel { get; init; }
    }

    /// <summary>
    /// Everything a test's <see cref="NotInParallelConstraint"/>s ask for, together. A test can
    /// carry more than one: <c>DiscoveredTestContext.AddParallelConstraint</c> is public, so an
    /// attribute of a user's own can add one beside the <c>[NotInParallel]</c> attribute's.
    /// Honouring only the first would let two tests that share the dropped key overlap.
    /// </summary>
    private readonly struct NotInParallelRequirement
    {
        /// <summary>Whether the test declared any <see cref="NotInParallelConstraint"/>.</summary>
        public bool Declared { get; init; }

        /// <summary>
        /// Whether a keyless constraint was declared: "not in parallel with anything", which is
        /// not a key at all and is stronger than any set of keys.
        /// </summary>
        public bool Exclusive { get; init; }

        /// <summary>The union of every constraint's keys, in the order first seen.</summary>
        public IReadOnlyList<string> Keys { get; init; }

        /// <summary>The earliest <see cref="NotInParallelConstraint.Order"/> asked for.</summary>
        public int Order { get; init; }
    }

    public ValueTask<GroupedTests> GroupTestsByConstraintsAsync(IEnumerable<AbstractExecutableTest> tests)
    {
        // Hot path: trace disabled → fully synchronous, no state machine, no allocation
        // for a trace-message list. Only pay async cost when someone actually wants traces.
        if (!_logger.IsTraceEnabled)
        {
            return new ValueTask<GroupedTests>(GroupTestsByConstraintsCore(tests, traceMessages: null));
        }

        return GroupTestsByConstraintsWithTracingAsync(tests);
    }

    private async ValueTask<GroupedTests> GroupTestsByConstraintsWithTracingAsync(IEnumerable<AbstractExecutableTest> tests)
    {
        var traceMessages = new List<string>();
        var result = GroupTestsByConstraintsCore(tests, traceMessages);
        foreach (var msg in traceMessages)
        {
            await _logger.LogTraceAsync(msg).ConfigureAwait(false);
        }
        return result;
    }

    private static GroupedTests GroupTestsByConstraintsCore(IEnumerable<AbstractExecutableTest> tests, List<string>? traceMessages)
    {
        var testCount = tests is ICollection<AbstractExecutableTest> collection ? collection.Count : 0;
        var testsWithKeys = new List<(AbstractExecutableTest Test, TestSortKey Key)>(testCount > 0 ? testCount : 16);
        var hasParallelConstraints = false;
        foreach (var test in tests)
        {
            var constraints = test.Context.ParallelConstraints;
            if (constraints.Count > 0)
            {
                hasParallelConstraints = true;
            }

            var notInParallel = MergeNotInParallel(constraints);

            var key = new TestSortKey
            {
                ExecutionPriority = (int)test.Context.ExecutionPriority,
                ClassFullName = test.Context.ClassContext?.ClassType?.FullName ?? string.Empty,
                NotInParallelOrder = notInParallel.Declared ? notInParallel.Order : int.MaxValue,
                NotInParallel = notInParallel
            };
            testsWithKeys.Add((test, key));
        }

        testsWithKeys.Sort((a, b) =>
        {
            var priorityCompare = b.Key.ExecutionPriority.CompareTo(a.Key.ExecutionPriority);
            if (priorityCompare != 0) return priorityCompare;

            var classCompare = string.CompareOrdinal(a.Key.ClassFullName, b.Key.ClassFullName);
            if (classCompare != 0) return classCompare;

            return a.Key.NotInParallelOrder.CompareTo(b.Key.NotInParallelOrder);
        });

        if (!hasParallelConstraints && traceMessages is null)
        {
            var orderedTests = new AbstractExecutableTest[testsWithKeys.Count];
            for (var i = 0; i < testsWithKeys.Count; i++)
            {
                orderedTests[i] = testsWithKeys[i].Test;
            }

            return new GroupedTests
            {
                Parallel = orderedTests,
                NotInParallel = [],
                KeyedNotInParallel = [],
                ParallelGroups = [],
                ConstrainedParallelGroups = []
            };
        }

        var estimatedCount = testsWithKeys.Count;
        var notInParallelList = new List<(AbstractExecutableTest Test, string ClassName, TestPriority Priority)>(estimatedCount / 4);
        var keyedNotInParallelList = new List<(AbstractExecutableTest Test, string ClassName, IReadOnlyList<string> ConstraintKeys, TestPriority Priority)>(estimatedCount / 8);
        var parallelTests = new List<AbstractExecutableTest>(estimatedCount / 2);
        var parallelGroups = new Dictionary<string, SortedDictionary<int, List<AbstractExecutableTest>>>(capacity: 8);
        var constrainedParallelGroups = new Dictionary<string, (List<AbstractExecutableTest> Unconstrained, List<(AbstractExecutableTest, string, IReadOnlyList<string>, TestPriority)> Keyed)>(capacity: 8);

        foreach (var (test, sortKey) in testsWithKeys)
        {
            var constraints = test.Context.ParallelConstraints;
            ParallelGroupConstraint? parallelGroup = null;
            foreach (var constraint in constraints)
            {
                if (constraint is ParallelGroupConstraint pg)
                {
                    parallelGroup = pg;
                    break;
                }
            }
            var notInParallel = sortKey.NotInParallel;

            if (parallelGroup != null && notInParallel.Declared)
            {
                traceMessages?.Add($"Test '{test.TestId}': → ConstrainedParallelGroup '{parallelGroup.Group}' + NotInParallel{FormatParallelLimiterInfo(test)}");
                ProcessCombinedConstraints(test, sortKey.ClassFullName, parallelGroup, notInParallel, constrainedParallelGroups);
            }
            else if (parallelGroup != null)
            {
                traceMessages?.Add($"Test '{test.TestId}': → ParallelGroup '{parallelGroup.Group}'{FormatParallelLimiterInfo(test)}");
                ProcessParallelGroupConstraint(test, parallelGroup, parallelGroups);
            }
            else if (notInParallel.Declared)
            {
                if (traceMessages != null)
                {
                    var keys = notInParallel.Exclusive || notInParallel.Keys.Count == 0 ? "" : $" (keys: {string.Join(", ", notInParallel.Keys)})";
                    traceMessages.Add($"Test '{test.TestId}': → NotInParallel{keys}{FormatParallelLimiterInfo(test)}");
                }
                ProcessNotInParallelConstraint(test, sortKey.ClassFullName, notInParallel, notInParallelList, keyedNotInParallelList);
            }
            else
            {
                traceMessages?.Add($"Test '{test.TestId}': → Parallel (no constraints){FormatParallelLimiterInfo(test)}");
                parallelTests.Add(test);
            }
        }

        notInParallelList.Sort((a, b) =>
        {
            var classCompare = string.CompareOrdinal(a.ClassName, b.ClassName);
            if (classCompare != 0) return classCompare;

            var priorityCompare = b.Priority.Priority.CompareTo(a.Priority.Priority);
            if (priorityCompare != 0) return priorityCompare;

            return a.Priority.Order.CompareTo(b.Priority.Order);
        });

        var sortedNotInParallel = new AbstractExecutableTest[notInParallelList.Count];
        for (int i = 0; i < notInParallelList.Count; i++)
        {
            sortedNotInParallel[i] = notInParallelList[i].Test;
        }

        // Keyed tests are handed to ConstraintKeyScheduler with an int sort key. It must be a rank
        // derived from TestPriority's ordering: a hash code does not preserve that ordering (#7088).
        keyedNotInParallelList.Sort(static (a, b) => CompareKeyed(a.Priority, a.ClassName, b.Priority, b.ClassName));

        var keyedArrays = new (AbstractExecutableTest, IReadOnlyList<string>, int)[keyedNotInParallelList.Count];
        var keyedRank = 0;
        for (int i = 0; i < keyedNotInParallelList.Count; i++)
        {
            var item = keyedNotInParallelList[i];
            if (i > 0 && item.Priority != keyedNotInParallelList[i - 1].Priority)
            {
                keyedRank++;
            }

            keyedArrays[i] = (item.Test, item.ConstraintKeys, keyedRank);
        }

        // Convert constrained parallel groups to the final format
        var finalConstrainedGroups = new Dictionary<string, GroupedConstrainedTests>(capacity: constrainedParallelGroups.Count);
        foreach (var kvp in constrainedParallelGroups)
        {
            var groupName = kvp.Key;
            var unconstrained = kvp.Value.Unconstrained;
            var keyed = kvp.Value.Keyed;

            keyed.Sort(static (a, b) => CompareKeyed(a.Item4, a.Item2, b.Item4, b.Item2));

            var sortedKeyed = new (AbstractExecutableTest, IReadOnlyList<string>, int)[keyed.Count];
            var groupRank = 0;
            for (int i = 0; i < keyed.Count; i++)
            {
                var item = keyed[i];
                if (i > 0 && item.Item4 != keyed[i - 1].Item4)
                {
                    groupRank++;
                }

                sortedKeyed[i] = (item.Item1, item.Item3, groupRank);
            }

            finalConstrainedGroups[groupName] = new GroupedConstrainedTests
            {
                UnconstrainedTests = unconstrained.ToArray(),
                KeyedTests = sortedKeyed
            };
        }

        var result = new GroupedTests
        {
            Parallel = parallelTests.ToArray(),
            NotInParallel = sortedNotInParallel,
            KeyedNotInParallel = keyedArrays,
            ParallelGroups = parallelGroups,
            ConstrainedParallelGroups = finalConstrainedGroups
        };

        if (traceMessages != null)
        {
            traceMessages.Add("═══ Test Grouping Summary ═══");
            traceMessages.Add($"  Parallel (no constraints): {parallelTests.Count} tests");
            traceMessages.Add($"  ParallelGroups: {parallelGroups.Count} groups");
            traceMessages.Add($"  ConstrainedParallelGroups: {finalConstrainedGroups.Count} groups");
            traceMessages.Add($"  NotInParallel (global): {sortedNotInParallel.Length} tests");
            traceMessages.Add($"  KeyedNotInParallel: {keyedArrays.Length} tests");
            traceMessages.Add("════════════════════════════");
        }

        return result;
    }

    /// <summary>
    /// Orders keyed NotInParallel tests by <see cref="TestPriority"/> (highest priority first, then
    /// ascending Order), with class name as a deterministic tie-break. Tests that compare equal on
    /// priority share a scheduler rank, so ConstraintKeyScheduler's stable sort keeps this order.
    /// </summary>
    private static int CompareKeyed(TestPriority a, string aClassName, TestPriority b, string bClassName)
    {
        var priorityCompare = a.CompareTo(b);
        return priorityCompare != 0 ? priorityCompare : string.CompareOrdinal(aClassName, bClassName);
    }

    /// <summary>
    /// Collapses every <see cref="NotInParallelConstraint"/> on a test into one requirement:
    /// the union of their keys, exclusive if any of them is keyless, ordered by the earliest
    /// <see cref="NotInParallelConstraint.Order"/> any of them asked for.
    /// </summary>
    /// <remarks>
    /// The usual case is zero or one constraint whose keys are already distinct, which
    /// allocates nothing: the single constraint's own key list is handed straight on.
    /// </remarks>
    private static NotInParallelRequirement MergeNotInParallel(IReadOnlyList<IParallelConstraint> constraints)
    {
        NotInParallelConstraint? first = null;
        List<string>? merged = null;
        var exclusive = false;
        var order = 0;

        for (var i = 0; i < constraints.Count; i++)
        {
            if (constraints[i] is not NotInParallelConstraint nip)
            {
                continue;
            }

            var keys = nip.NotInParallelConstraintKeys;

            if (first is null && merged is null)
            {
                first = nip;
                order = nip.Order;
                exclusive = keys.Count == 0;
                continue;
            }

            order = Math.Min(order, nip.Order);

            if (first is not null)
            {
                // A second constraint: stop sharing the first one's list and start a union.
                // The first one's keys go through the same gate as the rest, because a
                // constraint may name the same key twice.
                merged = new List<string>(first.NotInParallelConstraintKeys.Count + keys.Count);
                AddDistinctKeys(merged, first.NotInParallelConstraintKeys);
                first = null;
            }

            if (keys.Count == 0)
            {
                exclusive = true;
                continue;
            }

            AddDistinctKeys(merged!, keys);
        }

        if (first is null && merged is null)
        {
            return default;
        }

        return new NotInParallelRequirement
        {
            Declared = true,
            Exclusive = exclusive,
            Keys = first is not null ? DistinctKeys(first.NotInParallelConstraintKeys) : merged!,
            Order = order
        };
    }

    /// <summary>
    /// Appends the keys of <paramref name="keys"/> that <paramref name="union"/> does not
    /// already hold, keeping the order they were first seen in.
    /// </summary>
    private static void AddDistinctKeys(List<string> union, IReadOnlyList<string> keys)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (!union.Contains(keys[i], StringComparer.Ordinal))
            {
                union.Add(keys[i]);
            }
        }
    }

    /// <summary>
    /// <paramref name="keys"/> without repeats. Nothing upstream removes a key a test named
    /// twice — <see cref="NotInParallelConstraint"/> copies the keys and rejects nulls, but
    /// keeps a repeat — and the scheduler must be given each key once: it reports the key a
    /// test waits for and indexes the waiter by key.
    /// </summary>
    /// <remarks>
    /// The list itself is returned when it holds no repeat, which is the usual case, so a
    /// single constraint still allocates nothing.
    /// </remarks>
    private static IReadOnlyList<string> DistinctKeys(IReadOnlyList<string> keys)
    {
        for (var i = 1; i < keys.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (!string.Equals(keys[i], keys[j], StringComparison.Ordinal))
                {
                    continue;
                }

                var distinct = new List<string>(keys.Count - 1);
                AddDistinctKeys(distinct, keys);
                return distinct;
            }
        }

        return keys;
    }

    private static void ProcessNotInParallelConstraint(
        AbstractExecutableTest test,
        string className,
        NotInParallelRequirement notInParallel,
        List<(AbstractExecutableTest Test, string ClassName, TestPriority Priority)> notInParallelList,
        List<(AbstractExecutableTest Test, string ClassName, IReadOnlyList<string> ConstraintKeys, TestPriority Priority)> keyedNotInParallelList)
    {
        var priority = test.Context.ExecutionPriority;
        var testPriority = new TestPriority(priority, notInParallel.Order);

        // A keyless constraint runs the test alone under the global exclusion lock, which keeps
        // out every other test — including anything holding the keys the test also asked for.
        if (notInParallel.Exclusive)
        {
            notInParallelList.Add((test, className, testPriority));
        }
        else
        {
            keyedNotInParallelList.Add((test, className, notInParallel.Keys, testPriority));
        }
    }

    private static void ProcessParallelGroupConstraint(
        AbstractExecutableTest test,
        ParallelGroupConstraint constraint,
        Dictionary<string, SortedDictionary<int, List<AbstractExecutableTest>>> parallelGroups)
    {
#if NET
        ref var orderGroups = ref CollectionsMarshal.GetValueRefOrAddDefault(parallelGroups, constraint.Group, out _);
        orderGroups ??= new SortedDictionary<int, List<AbstractExecutableTest>>();
#else
        if (!parallelGroups.TryGetValue(constraint.Group, out var orderGroups))
        {
            orderGroups = new SortedDictionary<int, List<AbstractExecutableTest>>();
            parallelGroups[constraint.Group] = orderGroups;
        }
#endif

        // SortedDictionary is not supported by CollectionsMarshal, so keep the two-lookup pattern here.
        if (!orderGroups.TryGetValue(constraint.Order, out var tests))
        {
            tests = [];
            orderGroups[constraint.Order] = tests;
        }

        tests.Add(test);
    }

    private static string FormatParallelLimiterInfo(AbstractExecutableTest test) =>
        test.Context.ParallelLimiter != null
            ? $" [ParallelLimiter: {test.Context.ParallelLimiter.GetType().Name} (limit: {test.Context.ParallelLimiter.Limit})]"
            : "";

    private static void ProcessCombinedConstraints(
        AbstractExecutableTest test,
        string className,
        ParallelGroupConstraint parallelGroup,
        NotInParallelRequirement notInParallel,
        Dictionary<string, (List<AbstractExecutableTest> Unconstrained, List<(AbstractExecutableTest, string, IReadOnlyList<string>, TestPriority)> Keyed)> constrainedGroups)
    {
#if NET
        ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(constrainedGroups, parallelGroup.Group, out _);
        group.Unconstrained ??= [];
        group.Keyed ??= [];
#else
        if (!constrainedGroups.TryGetValue(parallelGroup.Group, out var group))
        {
            group = ([], []);
            constrainedGroups[parallelGroup.Group] = group;
        }
#endif

        // Add to keyed tests within the parallel group
        var priority = test.Context.ExecutionPriority;
        var testPriority = new TestPriority(priority, notInParallel.Order);

        if (!notInParallel.Exclusive)
        {
            group.Keyed.Add((test, className, notInParallel.Keys, testPriority));
            return;
        }

        // NotInParallel without keys means sequential within the group: a key of the
        // group's own, which no [NotInParallel("key")] and no other group can name. Keys
        // the test asked for as well are kept beside it — the gate is session-wide, so
        // they still exclude keyed tests outside this group.
        var keys = new List<string>(notInParallel.Keys.Count + 1) { ConstraintReport.ParallelGroupKey(parallelGroup.Group) };
        AddDistinctKeys(keys, notInParallel.Keys);
        group.Keyed.Add((test, className, keys, testPriority));
    }
}
