using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8070;

// A typed generator source whose row type explains a parameter through the parameter's own
// shape infers the method type argument from that shape, not from the row type as a whole
// (#8070): an IEnumerable<U> parameter takes a List<int> row as U = int.

public class RowsAttribute : DataSourceGeneratorAttribute<List<int>>
{
    protected override IEnumerable<Func<List<int>>> GenerateDataSources(DataGeneratorMetadata metadata)
    {
        yield return () => [];
    }
}

// A multi-column source's first column is a column, not the row: with one type parameter the
// first column still binds whole, even when it is itself a tuple.
public class PairRowsAttribute : DataSourceGeneratorAttribute<(int, int), int>
{
    protected override IEnumerable<Func<((int, int), int)>> GenerateDataSources(DataGeneratorMetadata metadata)
    {
        yield return () => ((1, 2), 3);
    }
}

// The reported shape: the row binds through the parameter's IEnumerable<U> interface.
[EngineTest(ExpectedResult.Pass)]
public class TypedGeneratorSourceInfersThroughEnumerableParameter
{
    [Test, Rows]
    public async Task Check<U>(IEnumerable<U> value)
    {
        // The row is a List<int>, so the enumerable's element type infers U.
        await Assert.That(typeof(U)).IsEqualTo(typeof(int));
        await Assert.That(value).IsNotNull();
    }
}

// A plain T parameter still binds the row type whole: the fallback the fix keeps.
[EngineTest(ExpectedResult.Pass)]
public class TypedGeneratorSourceStillBindsWholeToBareTypeParameter
{
    [Test, Rows]
    public async Task Run<T>(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(List<int>));
        await Assert.That((object?)value).IsNotNull();
    }
}

// The nested shape infers too: List<T> parameter with a List<int> row takes T = int.
[EngineTest(ExpectedResult.Pass)]
public class TypedGeneratorSourceInfersThroughNestedTypeArgument
{
    [Test, Rows]
    public async Task Run<T>(List<T> value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsNotNull();
    }
}

// The multi-column source keeps binding its first column whole to the lone type parameter,
// so the tuple column arrives as a tuple, not spread into T = int.
[EngineTest(ExpectedResult.Pass)]
public class TypedGeneratorSourceMultiColumnBindsFirstColumnWhole
{
    [Test, PairRows]
    public async Task Run<T>(T value, int n)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof((int, int)));
        await Assert.That(n).IsEqualTo(3);
    }
}
