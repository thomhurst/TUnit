using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// IsIn and IsNotIn give the result of <see cref="Enumerable.Contains{TSource}(IEnumerable{TSource}, TSource)"/>, and read
/// a sequence once and no further than it does. The expected outcome is computed with Contains, so these tests also show
/// when a later .NET version changes it.
/// </summary>
public class IsIn_Decides_As_Contains_Tests
{
    public static IEnumerable<Func<(string Kind, Func<IEnumerable<int>, IEnumerable<int>> Create)>> Kinds()
    {
        // In memory
        yield return () => ("array", source => source.ToArray());
        yield return () => ("List", source => source.ToList());
        yield return () => ("HashSet", source => source.ToHashSet());
        yield return () => ("Queue", source => new Queue<int>(source));
        yield return () => ("Stack", source => new Stack<int>(source));
        yield return () => ("LinkedList", source => new LinkedList<int>(source));
        yield return () => ("ConcurrentQueue", source => new ConcurrentQueue<int>(source));
        yield return () => ("dictionary keys", source => source.ToDictionary(item => item).Keys);
        yield return () => ("ImmutableArray", source => source.ToImmutableArray());
        yield return () => ("ImmutableQueue", source => ImmutableQueue.CreateRange(source));
        yield return () => ("Range", _ => Enumerable.Range(1, 5));

        // Lazy, not from LINQ
        yield return () => ("sequence", source => source);
        yield return () => ("sequence with a count", source => new SequenceWithCount<int>(source, 5));
        yield return () => ("sequence that is a non-generic collection", source => new NonGenericCollection<int>(source, 5));
        yield return () => ("iterator", source => Iterate(source));
        yield return () => ("iterator that throws at the end", source => Iterate(source, throwAtTheEnd: true));
        yield return () => ("empty iterator", _ => Iterate<int>([]));

        // LINQ
        yield return () => ("Select", source => source.Select(item => item));
        yield return () => ("Select on a list", source => source.ToList().Select(item => item));
        yield return () => ("Where", source => source.Where(item => item != 2));
        yield return () => ("Where, Select", source => source.Where(item => item != 2).Select(item => item));
        yield return () => ("SelectMany", source => source.SelectMany(item => new[] { item, item }));
        yield return () => ("GroupBy keys", source => source.GroupBy(item => item).Select(group => group.Key));
        yield return () => ("OrderBy", source => source.OrderByDescending(item => item));
        yield return () => ("OrderBy, Select", source => source.OrderByDescending(item => item).Select(item => item));
        yield return () => ("OrderBy, Take", source => source.OrderByDescending(item => item).Take(4));
        yield return () => ("Distinct", source => source.Distinct());
        yield return () => ("Union", source => source.Union([7, 8]));
        yield return () => ("Except", source => source.Except([1]));
        yield return () => ("Intersect", source => source.Intersect([3, 4]));
        yield return () => ("Concat", source => source.Concat([7, 8]));
        yield return () => ("Append", source => source.Append(7));
        yield return () => ("Prepend", source => source.Prepend(7));
        yield return () => ("Reverse", source => Enumerable.Reverse(source));
        yield return () => ("Shuffle", source => source.Shuffle());
        yield return () => ("Skip, Take", source => source.Skip(1).Take(3));
        yield return () => ("TakeWhile", source => source.TakeWhile(item => item < 5));
        yield return () => ("Cast", source => source.Cast<int>());
        yield return () => ("OfType", source => ((IEnumerable) source).OfType<int>());
        yield return () => ("DefaultIfEmpty", source => source.DefaultIfEmpty());
    }

    public static IEnumerable<Func<(string Kind, Func<HashSet<string>, IEnumerable<string>> Create)>> KindsOverASetWithAComparer()
    {
        yield return () => ("set", names => names);
        yield return () => ("Select", names => names.Select(name => name));
        yield return () => ("Where", names => names.Where(name => name.Length > 0));
        yield return () => ("Where, Select", names => names.Where(name => name.Length > 0).Select(name => name));
        yield return () => ("SelectMany", names => new[] { names, names }.SelectMany(set => set));
        yield return () => ("SelectMany, Where", names => new[] { names, names }.SelectMany(set => set).Where(name => name.Length > 0));
        yield return () => ("GroupBy, SelectMany", names => names.GroupBy(_ => 0).SelectMany(_ => names));
        yield return () => ("OrderBy", names => names.OrderBy(name => name));
        yield return () => ("OrderBy, Select", names => names.OrderBy(name => name).Select(name => name));
        yield return () => ("OrderBy, Where", names => names.OrderBy(name => name).Where(name => name.Length > 0));
        yield return () => ("Distinct", names => names.Distinct());
        yield return () => ("Distinct with a comparer", names => names.Distinct(StringComparer.OrdinalIgnoreCase));
        yield return () => ("Union with a comparer", names => names.Union(["Zoe"], StringComparer.OrdinalIgnoreCase));
        yield return () => ("Except with a comparer", names => names.Except(["Zoe"], StringComparer.OrdinalIgnoreCase));
        yield return () => ("Take", names => names.Take(1));
        yield return () => ("Reverse", names => Enumerable.Reverse(names));
        yield return () => ("Shuffle", names => names.Shuffle());
        yield return () => ("Concat", names => names.Concat(["Zoe"]));
        yield return () => ("Append", names => names.Append("Zoe"));
        yield return () => ("Cast", names => names.Cast<string>());
        yield return () => ("OfType", names => names.OfType<string>());
        yield return () => ("DefaultIfEmpty", names => names.DefaultIfEmpty("Zoe"));
        yield return () => ("iterator", names => Iterate(names));
    }

    [Test]
    [MethodDataSource(nameof(Kinds))]
    [DisplayName("$kind")]
    public async Task Same_Result_And_Reading(string kind, Func<IEnumerable<int>, IEnumerable<int>> create)
    {
        foreach (var value in new[] { 1, 3, 5, 99 })
        {
            await AssertSameAsContains([1, 2, 3, 4, 5], create, value);
        }
    }

    [Test]
    [MethodDataSource(nameof(KindsOverASetWithAComparer))]
    [DisplayName("$kind over a set with a comparer")]
    public async Task Same_Result_Over_A_Set_With_A_Comparer(string kind, Func<HashSet<string>, IEnumerable<string>> create)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ann", "Bob" };

        foreach (var value in new[] { "Ann", "ANN", "Carl" })
        {
            await AssertSameAsContains([], _ => create(names), value);
        }
    }

    [Test]
    public async Task NaN_And_Null_Are_Found()
    {
        await AssertSameAsContains([1, double.NaN], source => source, double.NaN);
        await AssertSameAsContains([1, double.NaN], source => source.ToArray(), double.NaN);
        await AssertSameAsContains(["a", null], source => source, (string?) null);
        await AssertSameAsContains(["a", null], source => source.ToArray(), (string?) null);
    }

    [Test]
    public async Task An_Endless_Sequence_Is_Read_Up_To_The_Value()
    {
        await AssertSameAsContains(Enumerable.Repeat(0, int.MaxValue).Select((_, index) => index), source => source, 1_000);
    }

    [Test]
    public async Task A_Null_Array_Is_Empty_And_Another_Null_Collection_Throws()
    {
        await Assert.That(1).IsNotIn((int[]) null!);
        await Assert.That(async () => await Assert.That(1).IsIn((int[]) null!)).Throws<AssertionException>();

        await Assert.That(async () => await Assert.That(1).IsIn((IEnumerable<int>) null!)).ThrowsExactly<ArgumentNullException>();
        await Assert.That(async () => await Assert.That(1).IsNotIn((List<int>) null!)).ThrowsExactly<ArgumentNullException>();
    }

    private static async Task AssertSameAsContains<T>(IEnumerable<T> items, Func<IEnumerable<T>, IEnumerable<T>> create, T value)
    {
        var forContains = new CountedSequence<T>(items);
        var forIsIn = new CountedSequence<T>(items);
        var forIsNotIn = new CountedSequence<T>(items);

        var contains = await Outcome(() => create(forContains).Contains(value)
            ? Task.CompletedTask
            : throw new AssertionException("not found"));
        var isIn = await Outcome(async () => await Assert.That(value).IsIn(create(forIsIn)));
        var isNotIn = await Outcome(async () => await Assert.That(value).IsNotIn(create(forIsNotIn)));

        await Assert.That(isIn).IsEqualTo(contains);
        await Assert.That(isNotIn).IsEqualTo(contains switch
        {
            "passes" => "fails",
            "fails" => "passes",
            _ => contains,
        });

        await Assert.That(forIsIn.Reading).IsEqualTo(forContains.Reading);
        await Assert.That(forIsNotIn.Reading).IsEqualTo(forContains.Reading);
    }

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

    /// <summary>Counts how often it is read, how many items are taken and how often reading is ended.</summary>
    private sealed class CountedSequence<T>(IEnumerable<T> items) : IEnumerable<T>
    {
        private int _reads;
        private int _items;
        private int _ended;

        public string Reading => $"{_reads} read(s), {_items} item(s), {_ended} ended";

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
