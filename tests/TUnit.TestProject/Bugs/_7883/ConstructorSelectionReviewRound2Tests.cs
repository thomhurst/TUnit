using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7883;

// Second round of review findings on #7883.
#pragma warning disable TUnit0052, TUnit0046

// params T[]: several array values are elements (T is int[]); a single array is the whole collection (T is int).
[EngineTest(ExpectedResult.Pass)]
[Arguments(new[] { 1 }, new[] { 2 })]
public class GenericParamsArrayOfArrays<T>(params T[] values)
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int[]));
        await Assert.That(values.Length).IsEqualTo(2);
    }
}

[EngineTest(ExpectedResult.Pass)]
[Arguments(new[] { 1, 2 })]
public class GenericParamsSingleArray<T>(params T[] values)
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(values.Length).IsEqualTo(2);
    }
}

// A [TestConstructor] whose closed parameter list matches another constructor's still compiles and builds the instance.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, 2)]
public class TestConstructorWithIdenticalClosedSignature<T>
{
    private readonly string _built;

    [TestConstructor]
    public TestConstructorWithIdenticalClosedSignature(T a, int b) => _built = "test-constructor";

    public TestConstructorWithIdenticalClosedSignature(int a, T b) => _built = "other";

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("test-constructor");
}

// A whole collection value fits a params collection before an object parameter does.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class WholeParamsCollection
{
    private readonly string _built;

    public WholeParamsCollection(params IEnumerable<int> values) => _built = $"values:{string.Join(",", values)}";

    public WholeParamsCollection(object value) => _built = "object";

    public static IEnumerable<Func<List<int>>> Rows() => [() => [1, 2]];

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("values:1,2");
}

// A single array value that is not the params array's type is one element of it.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class SingleArrayAsParamsElement
{
    private readonly string _built;

    public SingleArrayAsParamsElement(int id, params object[] values) => _built = $"params:{values.Length}";

    public SingleArrayAsParamsElement(int id, object value) => _built = "object";

    public static IEnumerable<object[]> Rows() => [[1, new[] { 2 }]];

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("params:1");
}

