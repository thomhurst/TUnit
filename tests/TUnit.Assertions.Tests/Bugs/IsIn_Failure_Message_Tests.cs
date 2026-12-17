namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for IsIn and IsNotIn naming the type of the collection instead of its items:
/// <c>Expected to satisfy IsIn(System.String[])</c>.
/// </summary>
public class IsIn_Failure_Message_Tests
{
    private static async Task AssertMessage(Func<Task> assertion, string expectation, string actual)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);
        var lines = exception!.Message.Split(["\r\n", "\n"], StringSplitOptions.None);

        await Assert.That(lines[0]).IsEqualTo($"Expected {expectation}");
        await Assert.That(lines[1]).IsEqualTo($"but {actual}");
    }

    private static IEnumerable<int> Endless()
    {
        for (var i = 0; ; i++)
        {
            yield return i;
        }
    }

    private static IEnumerable<int> ThreeItemsThenThrows()
    {
        yield return 1;
        yield return 2;
        yield return 3;

        throw new InvalidOperationException("read too far");
    }

    private static IEnumerable<int> Once(int[] items)
    {
        var reads = 0;

        return Read();

        IEnumerable<int> Read()
        {
            if (++reads > 1)
            {
                throw new InvalidOperationException("read twice");
            }

            foreach (var item in items)
            {
                yield return item;
            }
        }
    }

    [Test]
    public async Task IsIn_Lists_The_Items()
    {
        var value = "c";
        string?[] withNull = ["a", null, ""];

        await AssertMessage(async () => await Assert.That(value).IsIn("a", "b"), "to be in the collection", "c is not in [a, b]");
        await AssertMessage(async () => await Assert.That(5).IsIn(new List<int> { 1, 2 }), "to be in the collection", "5 is not in [1, 2]");
        await AssertMessage(async () => await Assert.That(value).IsIn(withNull!), "to be in the collection", "c is not in [a, null, \"\"]");
        await AssertMessage(async () => await Assert.That((string?) null).IsIn("a"), "to be in the collection", "null is not in [a]");
        await AssertMessage(async () => await Assert.That(5).IsIn(new List<int>()), "to be in the collection", "5 is not in []");
        await AssertMessage(async () => await Assert.That(5).IsIn(new Queue<int>([1, 2])), "to be in the collection", "5 is not in [1, 2]");
    }

    [Test]
    public async Task IsNotIn_Lists_The_Items()
    {
        var value = "a";

        await AssertMessage(async () => await Assert.That(value).IsNotIn("a", "b"), "to not be in the collection", "a is in [a, b]");
        await AssertMessage(async () => await Assert.That(1).IsNotIn(new List<int> { 1, 2 }), "to not be in the collection", "1 is in [1, 2]");
    }

    [Test]
    public async Task A_Long_Collection_Is_Shortened()
    {
        int[] items = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

        await AssertMessage(async () => await Assert.That(0).IsIn(items), "to be in the collection", "0 is not in [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 2 more...]");
        await AssertMessage(async () => await Assert.That(12).IsNotIn(items), "to not be in the collection", "12 is in [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 2 more...]");
        await AssertMessage(async () => await Assert.That(10).IsNotIn(items.Take(10).ToArray()), "to not be in the collection", "10 is in [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]");
    }

    [Test]
    public async Task A_Sequence_Is_Read_Up_To_The_Value()
    {
        await Assert.That(3).IsIn(Endless());
        await Assert.That(3).IsIn(ThreeItemsThenThrows());
        await Assert.That(async () => await Assert.That(4).IsIn(ThreeItemsThenThrows())).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(4).IsNotIn(ThreeItemsThenThrows())).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task IsIn_Lists_The_Items_Of_A_Query()
    {
        var numbers = new List<int> { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };

        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Take(2).Select(n => n * 10)), "to be in the collection", "5 is not in [10, 20]");
        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Select(n => n * 10)), "to be in the collection", "5 is not in [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, and 2 more...]");
        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Where(n => n > 100)), "to be in the collection", "5 is not in []");
    }

    [Test]
    public async Task A_Sequence_That_Is_Read_Only_Once_Still_Fails_With_A_Message()
    {
        await AssertMessage(async () => await Assert.That(5).IsIn(Once([1, 2])), "to be in the collection", "found 5");
        await AssertMessage(async () => await Assert.That(5).IsIn(new OnceWithCount([1, 2])), "to be in the collection", "found 5");
        await AssertMessage(async () => await Assert.That(2).IsNotIn(new OnceWithCount([1, 2])), "to not be in the collection", "found 2");
    }

    [Test]
    public async Task IsNotIn_Does_Not_Read_Past_The_Value()
    {
        await AssertMessage(async () => await Assert.That(3).IsNotIn(Endless()), "to not be in the collection", "found 3");
        await AssertMessage(async () => await Assert.That(3).IsNotIn(ThreeItemsThenThrows()), "to not be in the collection", "found 3");
        await AssertMessage(async () => await Assert.That(2).IsNotIn(new Queue<int>([1, 2])), "to not be in the collection", "2 is in [1, 2]");
    }

    [Test]
    public async Task A_Null_Array_Is_Empty_And_Another_Null_Collection_Throws_As_Before()
    {
        await Assert.That(1).IsNotIn((int[]) null!);
        await Assert.That(async () => await Assert.That(1).IsIn((int[]) null!)).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(1).IsIn((IEnumerable<int>) null!)).Throws<ArgumentNullException>();
        await Assert.That(async () => await Assert.That(1).IsNotIn((IEnumerable<int>) null!)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task The_Comparer_Of_The_Collection_Is_Used()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ann" };

        await Assert.That("ANN").IsIn(names);
        await AssertMessage(async () => await Assert.That("ANN").IsNotIn(names), "to not be in the collection", "ANN is in [Ann]");
    }

    [Test]
    public async Task A_Query_Decides_As_Contains_Does()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ann" };

        foreach (var query in new[] { names.OrderBy(name => name), names.Distinct() })
        {
            await Assert.That("ANN").IsIn(query);
            await Assert.That(async () => await Assert.That("ANN").IsNotIn(query)).Throws<AssertionException>();
        }
    }

    private sealed class OnceWithCount(int[] items) : IReadOnlyCollection<int>
    {
        private readonly IEnumerable<int> _items = Once(items);

        public int Count => items.Length;

        public IEnumerator<int> GetEnumerator() => _items.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
