using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// IsEmpty, IsNotEmpty, HasSingleItem, HasAtLeast, HasAtMost, HasCount and HasCountBetween give the result of
/// <see cref="Enumerable.Count{TSource}(IEnumerable{TSource})"/>, and read a sequence once and only up to the item that
/// decides: a passing one never further than <see cref="Enumerable.Take{TSource}(IEnumerable{TSource}, int)"/> with that
/// many items, a failing one no further than the items it counts for its message (up to 1000 and one more).
/// The expected outcome is computed with Count, so these tests also show when a later .NET version changes it.
/// </summary>
public class Count_Assertions_Decide_As_Count_Tests
{
    private static readonly int[] Sizes = [0, 1, 2, 3, 5, 10, 11, 15];

    public static IEnumerable<Func<(string Kind, Func<IEnumerable<int>, IEnumerable<int>> Create)>> Kinds()
    {
        // In memory
        yield return () => ("array", source => source.ToArray());
        yield return () => ("List", source => source.ToList());
        yield return () => ("HashSet", source => source.ToHashSet());
        yield return () => ("Queue", source => new Queue<int>(source));
        yield return () => ("LinkedList", source => new LinkedList<int>(source));
        yield return () => ("ConcurrentQueue", source => new ConcurrentQueue<int>(source));
        yield return () => ("dictionary keys", source => source.ToDictionary(item => item).Keys);
        yield return () => ("ImmutableArray", source => source.ToImmutableArray());
        yield return () => ("ImmutableQueue", source => ImmutableQueue.CreateRange(source));
        yield return () => ("Range", source => Enumerable.Range(1, source.Count()));

        // Lazy, not from LINQ
        yield return () => ("sequence", source => source);
        yield return () => ("sequence with a count", source => new SequenceWithCount<int>(source, source.Count()));
        yield return () => ("sequence that is a non-generic collection", source => new NonGenericCollection<int>(source, source.Count()));
        yield return () => ("iterator", source => Iterate(source));
        yield return () => ("iterator that throws at the end", source => Iterate(source, throwAtTheEnd: true));

        // LINQ
        yield return () => ("Select", source => source.Select(item => item));
        yield return () => ("Select on a list", source => source.ToList().Select(item => item));
        yield return () => ("Where", source => source.Where(item => item != 2));
        yield return () => ("Where, Select", source => source.Where(item => item != 2).Select(item => item));
        yield return () => ("SelectMany", source => source.SelectMany(item => new[] { item, item }));
        yield return () => ("OrderByDescending", source => source.OrderByDescending(item => item));
        yield return () => ("OrderByDescending, Take", source => source.OrderByDescending(item => item).Take(4));
        yield return () => ("Distinct", source => source.Distinct());
        yield return () => ("Union", source => source.Union([7, 8]));
        yield return () => ("Concat", source => source.Concat([7, 8]));
        yield return () => ("Append", source => source.Append(7));
        yield return () => ("Reverse", source => Enumerable.Reverse(source));
        yield return () => ("Shuffle", source => source.Shuffle());
        yield return () => ("Skip, Take", source => source.Skip(1).Take(3));
        yield return () => ("TakeWhile", source => source.TakeWhile(item => item < 5));
        yield return () => ("Cast", source => source.Cast<int>());
        yield return () => ("DefaultIfEmpty", source => source.DefaultIfEmpty());
    }

    [Test]
    [MethodDataSource(nameof(Kinds))]
    [DisplayName("$kind")]
    public async Task Same_Result_And_Reading(string kind, Func<IEnumerable<int>, IEnumerable<int>> create)
    {
        foreach (var size in Sizes)
        {
            foreach (var check in Checks())
            {
                await AssertSameAsCount(Enumerable.Range(1, size), create, check);
            }
        }
    }

    [Test]
    public async Task A_Sequence_That_Is_Only_A_Non_Generic_Collection_Is_Counted_Without_Reading()
    {
        foreach (var size in Sizes)
        {
            foreach (var check in Checks())
            {
                await AssertSameAsCount(Enumerable.Range(1, size), source => new OnlyNonGenericCollection<int>(source, source.Count()), check);
            }
        }
    }

    /// <summary>
    /// The assertions with the counts they are checked with, how many items of a lazy sequence decide them, how many
    /// may be read, and when they pass for a sequence of a given length.
    /// </summary>
    private static IEnumerable<Check> Checks()
    {
        // When an assertion fails, a lazy sequence is read on to count its items for the message, up to 1000 and one more.
        yield return new("IsEmpty", 1, count => count == 0, async source => await Assert.That(source).IsEmpty()) { ReadLimit = MessageReadLimit };
        yield return new("IsNotEmpty", 1, count => count > 0, async source => await Assert.That(source).IsNotEmpty());
        yield return new("HasSingleItem", 2, count => count == 1, async source => await Assert.That(source).HasSingleItem()) { ReadLimit = MessageReadLimit };

        foreach (var minimum in new[] { -1, 0, 1, 3, 5, 16, int.MaxValue })
        {
            yield return new($"HasAtLeast({minimum})", minimum, count => count >= minimum, async source => await Assert.That(source).HasAtLeast(minimum));
        }

        foreach (var maximum in new[] { -1, 0, 2, 5, 15, int.MaxValue })
        {
            yield return new($"HasAtMost({maximum})", OnePast(maximum), count => count <= maximum, async source => await Assert.That(source).HasAtMost(maximum))
            {
                ReadLimit = Math.Max(OnePast(maximum), MessageReadLimit),
            };
        }

        foreach (var expected in new[] { -1, 0, 3, 5, 15, int.MaxValue })
        {
            yield return new($"HasCount({expected})", OnePast(expected), count => count == expected, async source => await Assert.That(source).HasCount(expected))
            {
                ReadLimit = Math.Max(OnePast(expected), MessageReadLimit),
            };
        }

        foreach (var (minimum, maximum) in new[] { (0, 0), (2, 5), (5, 15), (6, 4), (-1, int.MaxValue) })
        {
            yield return new($"HasCountBetween({minimum}, {maximum})", OnePast(maximum), count => count >= minimum && count <= maximum,
                async source => await Assert.That(source).HasCountBetween(minimum, maximum))
            {
                ReadLimit = Math.Max(OnePast(maximum), MessageReadLimit),
            };
        }
    }

    private static long OnePast(int count) => Math.Max(count + 1L, 1L);

    /// <summary>The most items a failing assertion reads of a lazy sequence for its message: 1000 counted, and one more
    /// that shows the sequence goes on.</summary>
    private const long MessageReadLimit = 1001;

    private static Reading ReadThrough(IEnumerable<int> items, Func<IEnumerable<int>, IEnumerable<int>> create, long limit)
    {
        var counted = new CountedSequence<int>(items);
        var sequence = create(counted);
        var before = counted.Reading;
        _ = Enumerate(sequence, limit);
        return counted.Reading - before;
    }

    private static async Task AssertSameAsCount(IEnumerable<int> items, Func<IEnumerable<int>, IEnumerable<int>> create, Check check)
    {
        var (decidingCount, decidingThrows) = Enumerate(create(new CountedSequence<int>(items)), check.Limit);

        // What a lazy sequence gives up to the deciding items (a passing assertion reads no more), and up to the items a
        // failing one reads for its message.
        var byDecidingTake = ReadThrough(items, create, check.Limit);
        var byTake = ReadThrough(items, create, check.ReadLimit);

        string expected;
        try
        {
            expected = check.Passes(create(new CountedSequence<int>(items)).Count()) ? "passes" : "fails";
        }
        catch (Exception) when (decidingThrows is null)
        {
            // The sequence throws after the items that decide, so it counts as if it ended there.
            expected = check.Passes(decidingCount) ? "passes" : "fails";
        }
        catch (Exception)
        {
            expected = decidingThrows!;
        }

        var forAssertion = new CountedSequence<int>(items);
        var asserted = create(forAssertion);
        var knowsCount = KnowsCount(asserted);
        var beforeAssertion = forAssertion.Reading;
        var outcome = await Outcome(() => check.Assert(asserted));
        var byAssertion = forAssertion.Reading - beforeAssertion;

        // A sequence that knows its count is only read for the single item, and when failing for the items in the
        // message; a lazy sequence no further than the items that decide.
        var mayRead = !knowsCount ? (outcome == "passes" ? byDecidingTake.Items : byTake.Items)
            : outcome == "passes" ? (check.Name == "HasSingleItem" ? 1 : 0)
            : 10;

        var because = $"{check.Name} on {items.Count()} item(s)";
        await Assert.That(outcome).IsEqualTo(expected).Because(because);
        await Assert.That(byAssertion.Reads).IsLessThanOrEqualTo(1).Because(because);
        await Assert.That(byAssertion.Items).IsLessThanOrEqualTo(mayRead).Because(because);
        await Assert.That(byAssertion.Ended).IsEqualTo(byAssertion.Reads).Because(because);
    }

    /// <summary>
    /// Enumerates up to <paramref name="limit"/> items with <see cref="Enumerable.Take{TSource}(IEnumerable{TSource}, int)"/>.
    /// Enumerated, not counted: Count() on a Take of some queries (Shuffle) answers without reading what an enumeration reads.
    /// </summary>
    private static (int Count, string? Throws) Enumerate(IEnumerable<int> sequence, long limit)
    {
        var count = 0;
        try
        {
            foreach (var _ in limit <= 0 ? [] : limit > int.MaxValue ? sequence : sequence.Take((int) limit))
            {
                count++;
            }

            return (count, null);
        }
        catch (Exception exception)
        {
            return (count, $"throws {exception.GetType().Name}");
        }
    }

    private static bool KnowsCount(IEnumerable<int> sequence)
        => sequence is ICollection<int> or IReadOnlyCollection<int> or ICollection || sequence.TryGetNonEnumeratedCount(out _);

    private static async Task<string> Outcome(Func<Task> assertion)
    {
        try
        {
            await assertion();
            return "passes";
        }
        catch (AssertionException)
        {
            return "fails";
        }
        catch (Exception exception)
        {
            return $"throws {exception.GetType().Name}";
        }
    }

    private static IEnumerable<T> Iterate<T>(IEnumerable<T> source, bool throwAtTheEnd = false)
    {
        foreach (var item in source)
        {
            yield return item;
        }

        if (throwAtTheEnd)
        {
            throw new InvalidOperationException("read to the end");
        }
    }

    private sealed record Check(string Name, long Limit, Func<int, bool> Passes, Func<IEnumerable<int>, Task> Assert)
    {
        public long ReadLimit { get; init; } = Limit;
    }

    private readonly record struct Reading(int Reads, int Items, int Ended)
    {
        public static Reading operator -(Reading after, Reading before)
            => new(after.Reads - before.Reads, after.Items - before.Items, after.Ended - before.Ended);
    }

    private class SequenceWithCount<T>(IEnumerable<T> source, int count) : IReadOnlyCollection<T>
    {
        public int Count => count;

        public IEnumerator<T> GetEnumerator() => source.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class NonGenericCollection<T>(IEnumerable<T> source, int count) : SequenceWithCount<T>(source, count), ICollection
    {
        bool ICollection.IsSynchronized => false;

        object ICollection.SyncRoot => this;

        void ICollection.CopyTo(Array array, int index) => throw new NotSupportedException();
    }

    private sealed class OnlyNonGenericCollection<T>(IEnumerable<T> source, int count) : IEnumerable<T>, ICollection
    {
        public int Count => count;

        bool ICollection.IsSynchronized => false;

        object ICollection.SyncRoot => this;

        void ICollection.CopyTo(Array array, int index) => throw new NotSupportedException();

        public IEnumerator<T> GetEnumerator() => source.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Counts how often it is read, how many items are taken and how often reading is ended.</summary>
    private sealed class CountedSequence<T>(IEnumerable<T> items) : IEnumerable<T>
    {
        private int _reads;
        private int _items;
        private int _ended;

        public Reading Reading => new(_reads, _items, _ended);

        public IEnumerator<T> GetEnumerator()
        {
            _reads++;

            return Read();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private IEnumerator<T> Read()
        {
            try
            {
                foreach (var item in items)
                {
                    _items++;
                    yield return item;
                }
            }
            finally
            {
                _ended++;
            }
        }
    }
}
