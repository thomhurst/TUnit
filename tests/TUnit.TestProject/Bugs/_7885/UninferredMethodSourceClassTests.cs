namespace TUnit.TestProject.Bugs._7885;

// Expected failures, so no [EngineTest]. A [MethodDataSource] whose declared rows are object[] says nothing about
// T, and nothing else supplies the class type arguments: both modes report one failed test naming the source,
// instead of dropping the test (#7885). TUnit.Engine.Tests targets these by name.
public class StructConstraintUninferredRows<T> where T : struct
{
    public static IEnumerable<object[]> Rows() => [["a"]];

    [Test, MethodDataSource(nameof(Rows))]
    public void Run(T value)
    {
    }
}

public class ClassConstraintUninferredRows<T> where T : class
{
    public static IEnumerable<object[]> Rows() => [[1]];

    [Test, MethodDataSource(nameof(Rows))]
    public void Run(T value)
    {
    }
}
