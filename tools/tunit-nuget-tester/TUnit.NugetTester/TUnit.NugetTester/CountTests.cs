using TUnit.Assertions.Exceptions;

namespace TUnit.NugetTester;

/// <summary>
/// IsEmpty, HasSingleItem, HasAtLeast, HasAtMost and HasCountBetween on every target framework and with Native AOT, where
/// LINQ differs: a lazy sequence is read only up to the item that decides, and a failure lists the items found.
/// The full set of cases is in TUnit.Assertions.Tests.
/// </summary>
public class CountTests
{
    // Endless for the assertions: one that reads to the end fails instead of running for minutes.
    private static IEnumerable<int> Endless()
    {
        for (var i = 1; i <= 1_000_000; i++)
        {
            yield return i;
        }

        throw new InvalidOperationException("read to the end");
    }

    private static async Task<string> FailureOf(Func<Task> assertion)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);

        return exception!.Message;
    }

    [Test]
    public async Task An_Endless_Sequence_Gets_A_Result()
    {
        await Assert.That(Endless()).HasAtLeast(3);

        await Assert.That(await FailureOf(async () => await Assert.That(Endless()).HasAtMost(2))).Contains("found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(await FailureOf(async () => await Assert.That(Endless()).HasCountBetween(1, 2))).Contains("found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(await FailureOf(async () => await Assert.That(Endless()).HasSingleItem())).Contains("received more than 1000 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await Assert.That(await FailureOf(async () => await Assert.That(Endless()).IsEmpty())).Contains("collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
    }

    [Test]
    public async Task A_Collection_And_A_Query_List_Their_Items()
    {
        var numbers = new List<int> { 1, 2, 3 };

        await Assert.That(await FailureOf(async () => await Assert.That(numbers).HasAtMost(2))).Contains("found 3: [1, 2, 3]");
        await Assert.That(await FailureOf(async () => await Assert.That(numbers).HasSingleItem())).Contains("received 3 item(s): [1, 2, 3]");
        await Assert.That(await FailureOf(async () => await Assert.That(numbers.Where(n => n > 1)).HasAtLeast(3))).Contains("found 2: [2, 3]");

        // A Select over a list knows its count on .NET, but not on .NET Framework or with Native AOT; all list the items.
        await Assert.That(await FailureOf(async () => await Assert.That(numbers.Select(n => n * 10)).HasAtMost(2))).Contains(": [10, 20, 30");
    }
}
