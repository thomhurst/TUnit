using TUnit.Core;
using TUnit.Core.Interfaces;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Everything a test's <see cref="NotInParallelConstraint"/>s ask for, together. A test can
/// carry more than one: <c>DiscoveredTestContext.AddParallelConstraint</c> is public, so an
/// attribute of a user's own can add one beside the <c>[NotInParallel]</c> attribute's.
/// Honouring only the first would let two tests that share the dropped key overlap.
/// </summary>
internal readonly struct NotInParallelRequirement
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

    /// <summary>
    /// Collapses every <see cref="NotInParallelConstraint"/> on a test into one requirement:
    /// the union of their keys, exclusive if any of them is keyless, ordered by the earliest
    /// <see cref="NotInParallelConstraint.Order"/> any of them asked for.
    /// </summary>
    /// <remarks>
    /// The usual case is zero or one constraint whose keys are already distinct, which
    /// allocates nothing: the single constraint's own key list is handed straight on.
    /// </remarks>
    public static NotInParallelRequirement Of(IReadOnlyList<IParallelConstraint> constraints)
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
    public static void AddDistinctKeys(List<string> union, IReadOnlyList<string> keys)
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
}
