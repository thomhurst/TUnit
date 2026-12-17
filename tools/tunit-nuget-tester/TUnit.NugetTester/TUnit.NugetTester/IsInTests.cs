using TUnit.Assertions.Exceptions;

namespace TUnit.NugetTester;

/// <summary>
/// IsIn and IsNotIn on every target framework and with Native AOT, where LINQ differs: they decide as
/// <see cref="Enumerable.Contains{TSource}(IEnumerable{TSource}, TSource)"/> does, and list the items that were compared.
/// The full set of cases is in TUnit.Assertions.Tests.
/// </summary>
public class IsInTests
{
    private static IEnumerable<int> OneToThree()
    {
        yield return 1;
        yield return 2;
        yield return 3;
    }

    private static async Task<string> FailureOf(Func<Task> assertion)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);

        return exception!.Message;
    }

    [Test]
    public async Task The_Items_Are_Listed()
    {
        var numbers = new List<int> { 1, 2, 3 };
        var two = numbers[1];
        var five = numbers.Sum() - 1;

        await Assert.That(await FailureOf(async () => await Assert.That(five).IsIn(numbers))).Contains("5 is not in [1, 2, 3]");
        await Assert.That(await FailureOf(async () => await Assert.That(five).IsIn(OneToThree()))).Contains("5 is not in [1, 2, 3]");
        await Assert.That(await FailureOf(async () => await Assert.That(five).IsIn(numbers.Select(n => n * 10)))).Contains("5 is not in [10, 20, 30]");
        await Assert.That(await FailureOf(async () => await Assert.That(five).IsIn(numbers.Where(n => n > 1)))).Contains("5 is not in [2, 3]");
        await Assert.That(await FailureOf(async () => await Assert.That(two).IsNotIn(OneToThree()))).Contains("2 is in [1, 2, ...]");
    }

    [Test]
    public async Task A_Query_Over_A_Set_Decides_As_Contains_Does()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ann" };
        var name = names.First().ToUpperInvariant();
        IEnumerable<string>[] queries =
        [
            names,
            names.OrderBy(n => n),
            names.Distinct(),
            names.Select(n => n),
            names.Where(n => n.Length > 0),
            new[] { names }.SelectMany(set => set),
        ];

        foreach (var query in queries)
        {
            if (query.Contains(name))
            {
                await Assert.That(name).IsIn(query);
            }
            else
            {
                await Assert.That(name).IsNotIn(query);
            }
        }
    }
}
