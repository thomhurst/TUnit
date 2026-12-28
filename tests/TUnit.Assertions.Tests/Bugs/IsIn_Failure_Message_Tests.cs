namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for IsIn and IsNotIn naming the type of the collection instead of its items:
/// <c>Expected to satisfy IsIn(System.String[])</c>. A message lists the items that were compared, so a lazy sequence is
/// never read again for it.
/// </summary>
public class IsIn_Failure_Message_Tests
{
    private const string In = "to be in the collection";
    private const string NotIn = "to not be in the collection";

    private static async Task AssertMessage(Func<Task> assertion, string expectation, string actual)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);
        var lines = exception!.Message.Split(["\r\n", "\n"], StringSplitOptions.None);

        await Assert.That(lines[0]).IsEqualTo($"Expected {expectation}");
        await Assert.That(lines[1]).IsEqualTo($"but {actual}");
    }

    private static IEnumerable<int> Endless()
    {
        for (var i = 1; ; i++)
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

        await AssertMessage(async () => await Assert.That(value).IsIn("a", "b"), In, "c is not in [a, b]");
        await AssertMessage(async () => await Assert.That(value).IsIn(withNull!), In, "c is not in [a, null, \"\"]");
        await AssertMessage(async () => await Assert.That((string?) null).IsIn("a"), In, "null is not in [a]");
        await AssertMessage(async () => await Assert.That(5).IsIn(new List<int> { 1, 2 }), In, "5 is not in [1, 2]");
        await AssertMessage(async () => await Assert.That(5).IsIn(new List<int>()), In, "5 is not in []");
        await AssertMessage(async () => await Assert.That(5).IsIn(new Queue<int>([1, 2])), In, "5 is not in [1, 2]");
    }

    [Test]
    public async Task IsNotIn_Lists_The_Items()
    {
        var value = "a";

        await AssertMessage(async () => await Assert.That(value).IsNotIn("a", "b"), NotIn, "a is in [a, b]");
        await AssertMessage(async () => await Assert.That(1).IsNotIn(new List<int> { 1, 2 }), NotIn, "1 is in [1, 2]");
        await AssertMessage(async () => await Assert.That(1).IsNotIn(new Queue<int>([1, 2])), NotIn, "1 is in [1, and 1 more...]");
        await AssertMessage(async () => await Assert.That(2).IsNotIn(new Queue<int>([1, 2])), NotIn, "2 is in [1, 2]");
    }

    [Test]
    public async Task A_Long_Collection_Is_Shortened()
    {
        int[] items = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        const string FirstTen = "1, 2, 3, 4, 5, 6, 7, 8, 9, 10";

        await AssertMessage(async () => await Assert.That(0).IsIn(items), In, $"0 is not in [{FirstTen}, and 2 more...]");
        await AssertMessage(async () => await Assert.That(0).IsIn(Once(items)), In, $"0 is not in [{FirstTen}, and 2 more...]");
        await AssertMessage(async () => await Assert.That(0).IsIn(items.Take(10).ToArray()), In, $"0 is not in [{FirstTen}]");
        await AssertMessage(async () => await Assert.That(0).IsIn(Once(items.Take(10).ToArray())), In, $"0 is not in [{FirstTen}]");
        await AssertMessage(async () => await Assert.That(12).IsNotIn(items), NotIn, $"12 is in [{FirstTen}, and 2 more...]");
        await AssertMessage(async () => await Assert.That(11).IsNotIn(new Queue<int>(items)), NotIn, $"11 is in [{FirstTen}, and 2 more...]");
    }

    [Test]
    public async Task IsIn_Lists_The_Items_Of_A_Query()
    {
        var numbers = new List<int> { 1, 2, 3 };

        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Select(n => n * 10)), In, "5 is not in [10, 20, 30]");
        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Where(n => n > 1)), In, "5 is not in [2, 3]");
        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Where(n => n > 1).Select(n => n * 10)), In, "5 is not in [20, 30]");
        await AssertMessage(async () => await Assert.That(5).IsIn(numbers.Where(n => n > 100)), In, "5 is not in []");
    }

    [Test]
    public async Task The_Items_That_Were_Compared_Are_Listed()
    {
        var compared = new List<Guid>();
        var random = Enumerable.Range(0, 3).Select(_ =>
        {
            compared.Add(Guid.NewGuid());
            return compared[^1];
        });

        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(Guid.Empty).IsIn(random));

        await Assert.That(compared.Count).IsEqualTo(3);
        await Assert.That(exception!.Message).Contains($"is not in [{string.Join(", ", compared)}]");
    }

    [Test]
    public async Task A_Sequence_That_Can_Be_Read_Only_Once_Is_Listed()
    {
        await AssertMessage(async () => await Assert.That(5).IsIn(Once([1, 2])), In, "5 is not in [1, 2]");
        await AssertMessage(async () => await Assert.That(5).IsIn(new OnceWithCount([1, 2])), In, "5 is not in [1, 2]");
        await AssertMessage(async () => await Assert.That(2).IsNotIn(new OnceWithCount([1, 2])), NotIn, "2 is in [1, 2, ...]");
    }

    [Test]
    public async Task IsNotIn_Lists_A_Sequence_Up_To_The_Value()
    {
        await AssertMessage(async () => await Assert.That(3).IsNotIn(Endless()), NotIn, "3 is in [1, 2, 3, ...]");
        await AssertMessage(async () => await Assert.That(3).IsNotIn(ThreeItemsThenThrows()), NotIn, "3 is in [1, 2, 3, ...]");
        await AssertMessage(async () => await Assert.That(11).IsNotIn(Endless()), NotIn, "11 is in [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
    }

    [Test]
    public async Task A_Query_That_Only_Contains_Can_Decide_Is_Not_Listed()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ann" };

        await AssertMessage(async () => await Assert.That("Bob").IsIn(names.OrderBy(name => name)), In, "found Bob");
        await AssertMessage(async () => await Assert.That("Ann").IsNotIn(names.Distinct()), NotIn, "found Ann");
    }

    [Test]
    public async Task An_Item_That_Cannot_Be_Shown_Does_Not_Replace_The_Failure()
    {
        Unprintable? value = null;
        Unprintable[] items = [new()];

        await AssertMessage(async () => await Assert.That(value).IsIn(items), In, "found null");
        await AssertMessage(async () => await Assert.That(value).IsIn(items.Select(item => item)), In, "found null");
        await Assert.That(value).IsIn(items).Or.IsNull();
    }

    private sealed class Unprintable
    {
        public override string ToString() => throw new InvalidOperationException("cannot be shown");
    }

    private sealed class OnceWithCount(int[] items) : IReadOnlyCollection<int>
    {
        private readonly IEnumerable<int> _items = Once(items);

        public int Count => items.Length;

        public IEnumerator<int> GetEnumerator() => _items.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
