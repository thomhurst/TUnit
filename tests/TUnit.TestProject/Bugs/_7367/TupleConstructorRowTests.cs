using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7367;

// A class row binds to the constructor the way a method row binds to the method: a tuple row stays whole for a sole
// tuple parameter and spreads across several parameters, in both modes (#7367, #7680).

[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class NonGenericSingleTuple((int, string) row)
{
    public static IEnumerable<(int, string)> Rows() => [(5, "b")];

    [Test]
    public async Task Test()
    {
        await Assert.That(row.Item1).IsEqualTo(5);
        await Assert.That(row.Item2).IsEqualTo("b");
    }
}

[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class GenericSingleTuple<T>((T, string) row)
{
    public static IEnumerable<(int, string)> Rows() => [(5, "b")];

    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)row.Item1).IsEqualTo(5);
        await Assert.That(row.Item2).IsEqualTo("b");
    }
}

// #7680: a tuple wrapped in TestDataRow<T> stays whole too.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class WrappedReferenceTuple(Tuple<int> value)
{
    public static IEnumerable<object?[]> Rows() => [[new TestDataRow<Tuple<int>>(Tuple.Create(1))]];

    [Test]
    public async Task Test() => await Assert.That(value.Item1).IsEqualTo(1);
}

// A tuple row for a constructor with several parameters still spreads.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class SpreadTuple(int number, string text)
{
    public static IEnumerable<(int, string)> Rows() => [(7, "c")];

    [Test]
    public async Task Test()
    {
        await Assert.That(number).IsEqualTo(7);
        await Assert.That(text).IsEqualTo("c");
    }
}
