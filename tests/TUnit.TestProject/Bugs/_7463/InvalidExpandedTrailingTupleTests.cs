namespace TUnit.TestProject.Bugs._7463;

public class InvalidExpandedRowAttribute : TypedDataSourceAttribute<(int[], int, string, int)>
{
    public override async IAsyncEnumerable<Func<Task<(int[], int, string, int)>>> GetTypedDataRowsAsync(DataGeneratorMetadata metadata)
    {
        await Task.Yield();
        yield return () => Task.FromResult((new[] { 1 }, 2, "a", 3));
    }
}

// Issue reproduction: the final int cannot go into IEnumerable<string>. Expected TUnit0001 at compile time;
// at run time the row should fail. No [EngineTest].
public class InvalidExpandedTrailingTuple
{
    [Test]
    [InvalidExpandedRow]
    public void Run<T>(T[] values, T value, params IEnumerable<string> rest)
    {
    }
}
