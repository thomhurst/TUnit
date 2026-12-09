using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7463;

public class ValidExpandedRowAttribute : TypedDataSourceAttribute<(int[], int, string, string)>
{
    public override async IAsyncEnumerable<Func<Task<(int[], int, string, string)>>> GetTypedDataRowsAsync(DataGeneratorMetadata metadata)
    {
        await Task.Yield();
        yield return () => Task.FromResult((new[] { 1 }, 2, "a", "b"));
    }
}

// All-string trailing values: T = int, values = [1], value = 2, rest = ["a", "b"]. 1 test in both modes.
[EngineTest(ExpectedResult.Pass)]
public class ValidExpandedTrailingTuple
{
    [Test]
    [ValidExpandedRow]
    public async Task Run<T>(T[] values, T value, params IEnumerable<string> rest)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(values.Cast<int>().ToArray()).IsEquivalentTo(new[] { 1 });
        await Assert.That((object?)value).IsEqualTo(2);
        await Assert.That(rest.ToArray()).IsEquivalentTo(new[] { "a", "b" });
    }
}

// Excess column for a non-collecting signature: (1, 2, 3) for Run(int, int). Expected failure in both modes
// (row rejected); no [EngineTest].
public class ExcessNonCollectingTuple
{
    public static IEnumerable<(int, int, int)> Rows() => [(1, 2, 3)];

    [Test]
#pragma warning disable TUnit0001 // Expected: the analyzer rejects the excess column; suppressed to check run time.
    [MethodDataSource(nameof(Rows))]
#pragma warning restore TUnit0001
    public void Run(int first, int second)
    {
    }
}
