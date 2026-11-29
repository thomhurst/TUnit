using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7224;

// Issue example: each method infers C<int>; 3 tests in both modes.
[EngineTest(ExpectedResult.Pass)]
public class GenericClassInference<T>
{
    public static IEnumerable<int> SingleRows() { yield return 1; }
    public static IEnumerable<(int, string)> TupleRows() { yield return (1, "one"); }

    [Test, Arguments(1)]
    public async Task FromArguments(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)1);
    }

    [Test, MethodDataSource(nameof(TupleRows))]
    public async Task FromTupleRows(T value, string name)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)1);
        await Assert.That(name).IsEqualTo("one");
    }

    [Test, MethodDataSource(nameof(SingleRows))]
    public async Task FromSingleRows(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)1);
    }
}

public class ExternalIntRows
{
    public static IEnumerable<int> Rows() => [1];
}

// Shapes from the issue comment: each method infers C<int> and runs once with value 1; 9 tests in both modes.
[EngineTest(ExpectedResult.Pass)]
public class GenericClassInferenceShapes<T>
{
    public static IEnumerable<Func<int>> FuncRows() => [() => 1];
    public static Task<IEnumerable<int>> TaskRows() => Task.FromResult<IEnumerable<int>>([1]);
    public static async IAsyncEnumerable<int> AsyncRows()
    {
        await Task.Yield();
        yield return 1;
    }
    public static int[] ArrayRows() => [1];
    public static IEnumerable<int> PropertyRows => [1];
    public static IEnumerable<int> FieldRows = [1];
    public static IEnumerable<int> OverloadedRows(int value) => [value];
    public static IEnumerable<string> OverloadedRows(string value) => [value];

    [Test, MethodDataSource(nameof(FuncRows))]
    public async Task Func(T value) => await Verify(value);

    [Test, MethodDataSource(nameof(TaskRows))]
    public async Task TaskSource(T value) => await Verify(value);

    [Test, MethodDataSource(nameof(AsyncRows))]
    public async Task AsyncEnumerable(T value) => await Verify(value);

    [Test, MethodDataSource(nameof(ArrayRows))]
    public async Task Array(T value) => await Verify(value);

    [Test, MethodDataSource(nameof(PropertyRows))]
    public async Task Property(T value) => await Verify(value);

    [Test, MethodDataSource(nameof(FieldRows))]
    public async Task Field(T value) => await Verify(value);

    [Test, MethodDataSource(nameof(OverloadedRows), Arguments = [1])]
    public async Task Overloaded(T value) => await Verify(value);

    [Test, MethodDataSource(typeof(ExternalIntRows), nameof(ExternalIntRows.Rows))]
    public async Task External(T value) => await Verify(value);

    [Test, MethodDataSource<ExternalIntRows>(nameof(ExternalIntRows.Rows))]
    public async Task ExternalGeneric(T value) => await Verify(value);

    private static async Task Verify(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)1);
    }
}
