namespace TUnit.TestProject.Bugs._7463;

public class InvalidExpandedRowAttribute : TypedDataSourceAttribute<(int[], int, string, int)>
{
    public override async IAsyncEnumerable<Func<Task<(int[], int, string, int)>>> GetTypedDataRowsAsync(DataGeneratorMetadata metadata)
    {
        await Task.Yield();
        yield return () => Task.FromResult((new[] { 1 }, 2, "a", 3));
    }
}

// Issue reproduction: the final int cannot go into IEnumerable<string>. TUnit0001 reports it at compile time;
// both modes infer T = int and convert the value at run time, as for any other row. No [EngineTest].
public class InvalidExpandedTrailingTuple
{
    [Test]
#pragma warning disable TUnit0001 // Expected: the analyzer rejects the final int (#7463); suppressed to check run time.
    [InvalidExpandedRow]
#pragma warning restore TUnit0001
    public void Run<T>(T[] values, T value, params IEnumerable<string> rest)
    {
    }
}
