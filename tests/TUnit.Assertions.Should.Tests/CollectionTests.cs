using TUnit.Assertions.Exceptions;
using TUnit.Assertions.Should;
using TUnit.Assertions.Should.Extensions;

namespace TUnit.Assertions.Should.Tests;

public class CollectionTests
{
    [Test]
    public async Task List_Contain()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().Contain(2);
    }

    [Test]
    public async Task List_NotContain()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().NotContain(99);
    }

    [Test]
    public async Task IReadOnlyList_Contain_infers_element_type()
    {
        IReadOnlyList<string> list = new[] { "a", "b", "c" };
        await list.Should().Contain("b");
    }

    [Test]
    public async Task Array_Contain()
    {
        var arr = new[] { 1, 2, 3 };
        await arr.Should().Contain(2);
    }

    [Test]
    public async Task IEnumerable_Contain()
    {
        IEnumerable<int> seq = Enumerable.Range(1, 5);
        await seq.Should().Contain(3);
    }

    [Test]
    public async Task BeInOrder()
    {
        var list = new List<int> { 1, 2, 3, 4, 5 };
        await list.Should().BeInOrder();
    }

    [Test]
    public async Task BeInDescendingOrder()
    {
        var list = new List<int> { 5, 4, 3, 2, 1 };
        await list.Should().BeInDescendingOrder();
    }

    [Test]
    public async Task All_predicate()
    {
        var list = new List<int> { 2, 4, 6 };
        await list.Should().All(x => x % 2 == 0);
    }

    [Test]
    public async Task Any_predicate()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().Any(x => x > 2);
    }

    [Test]
    public async Task HaveSingleItem()
    {
        var list = new List<int> { 42 };
        await list.Should().HaveSingleItem();
    }

    [Test]
    public async Task HaveSingleItem_returns_the_single_item()
    {
        var item = await new int[1] { 1 }.Should().HaveSingleItem();
        await Assert.That(item).IsEqualTo(1);
        await (await new int[1] { 1 }.Should().HaveSingleItem()).Should().BeOfType(typeof(int));
    }

    [Test]
    public async Task HaveSingleItem_after_And_returns_the_single_item()
    {
        var item = await new int[] { 1 }.Should().HaveCount(1).And.HaveSingleItem();
        await Assert.That(item).IsEqualTo(1);
    }

    [Test]
    public async Task HaveSingleItem_returns_the_item_for_list_and_hash_set()
    {
        var listItem = await new List<int> { 1 }.Should().HaveSingleItem();
        await Assert.That(listItem).IsEqualTo(1);

        var setItem = await new HashSet<int> { 1 }.Should().HaveSingleItem();
        await Assert.That(setItem).IsEqualTo(1);
    }

    [Test]
    public async Task HaveSingleItem_throws_when_not_exactly_one_item()
    {
        await Assert.That(async () => await new int[0].Should().HaveSingleItem())
            .Throws<TUnit.Assertions.Exceptions.AssertionException>();
        await Assert.That(async () => await new int[] { 1, 2 }.Should().HaveSingleItem())
            .Throws<TUnit.Assertions.Exceptions.AssertionException>();
    }

    [Test]
    public async Task Dictionary_HaveSingleItem_returns_the_dictionary()
    {
        var dictionary = new Dictionary<string, int> { ["only"] = 1 };
        var result = await dictionary.Should().HaveSingleItem();
        await Assert.That(result).IsSameReferenceAs(dictionary);
    }

    [Test]
    public async Task HaveSingleItem_with_predicate()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().HaveSingleItem(x => x == 2);
    }

    [Test]
    public async Task HaveDistinctItems()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().HaveDistinctItems();
    }

    [Test]
    public async Task HaveCount()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().HaveCount(3);
    }

    [Test]
    public async Task Count_assertions_stop_reading_an_endless_sequence()
    {
        await Endless().Should().HaveAtLeast(3);
        await Endless().Should().NotBeEmpty();

        await Assert.That(async () => await Endless().Should().HaveAtMost(2))
            .Throws<AssertionException>().WithMessageContaining("found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(async () => await Endless().Should().HaveCount(2))
            .Throws<AssertionException>().WithMessageContaining("received more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(async () => await Endless().Should().HaveCountBetween(1, 2))
            .Throws<AssertionException>().WithMessageContaining("found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(async () => await Endless().Should().HaveSingleItem())
            .Throws<AssertionException>().WithMessageContaining("received more than 1000 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(async () => await Endless().Should().BeEmpty())
            .Throws<AssertionException>().WithMessageContaining("collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
    }

    // Endless for the assertions: one that reads to the end fails instead of running for minutes.
    private static IEnumerable<int> Endless()
    {
        for (var i = 1; i <= 1_000_000; i++)
        {
            yield return i;
        }

        throw new InvalidOperationException("read to the end");
    }

    [Test]
    public async Task Dictionary_ContainKeyWithValue()
    {
        IReadOnlyDictionary<string, int> dict = new Dictionary<string, int>
        {
            ["one"] = 1,
            ["two"] = 2,
        };

        await dict.Should().ContainKeyWithValue("one", 1);
    }

    [Test]
    public async Task Dictionary_size_and_count_methods()
    {
        IReadOnlyDictionary<string, int> dict = new Dictionary<string, int>
        {
            ["one"] = 1,
            ["two"] = 2,
        };

        await dict.Should().NotBeEmpty();
        await dict.Should().HaveAtLeast(1);
        await dict.Should().HaveAtMost(5);
        await dict.Should().HaveCountBetween(1, 3);

        IReadOnlyDictionary<string, int> empty = new Dictionary<string, int>();
        await empty.Should().BeEmpty();

        IReadOnlyDictionary<string, int> single = new Dictionary<string, int> { ["only"] = 1 };
        await single.Should().HaveSingleItem();
    }

    [Test]
    public async Task MutableDictionary_size_and_count_methods()
    {
        IDictionary<string, int> dict = new Dictionary<string, int>
        {
            ["one"] = 1,
            ["two"] = 2,
        };

        await dict.Should().NotBeEmpty();
        await dict.Should().HaveAtLeast(1);
        await dict.Should().HaveAtMost(5);
        await dict.Should().HaveCountBetween(1, 3);

        IDictionary<string, int> single = new Dictionary<string, int> { ["only"] = 1 };
        await single.Should().HaveSingleItem();
    }

    [Test]
    public async Task HashSet_BeSupersetOf()
    {
        var set = new HashSet<string> { "apple", "banana", "cherry" };
        await set.Should().BeSupersetOf(["banana"]);
    }

    [Test]
    public async Task HashSet_HaveCount()
    {
        var set = new HashSet<string> { "apple", "banana", "cherry" };
        await set.Should().HaveCount(3);
    }

    [Test]
    public async Task Func_collection_HaveAtLeast()
    {
        Func<int[]> func = () => [1, 2];
        await func.Should().HaveAtLeast(2);
    }

    [Test]
    public async Task Contain_predicate()
    {
        var list = new List<int> { 1, 2, 3 };
        await list.Should().Contain(x => x > 2);
    }

    [Test]
    public async Task Empty_list_NotContain()
    {
        var list = new List<int>();
        await list.Should().NotContain(1);
    }

    [Test]
    public async Task Failure_message_contains_collection_method()
    {
        var list = new List<int> { 1, 2, 3 };
        var ex = await Assert.That(async () => await list.Should().Contain(99))
            .Throws<TUnit.Assertions.Exceptions.AssertionException>();
        await Assert.That(ex.Message).Contains("Contain");
    }

    [Test]
    public async Task Failure_message_uses_Should_flavored_expression()
    {
        var list = new List<int> { 1, 2, 3 };
        var ex = await Assert.That(async () => await list.Should().Contain(99))
            .Throws<TUnit.Assertions.Exceptions.AssertionException>();
        // Collection entry must mirror the value entry's expression style — ".Should().Method(...)"
        // rather than the underlying CollectionAssertion's "Assert.That(...)" form.
        await Assert.That(ex.Message).Contains(".Should().Contain(");
    }
}
