using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7597;

// Finding 1: a reference tuple wrapping TestDataRow<int> unwraps like a value tuple. Expected C<int>.Run(42), 1 test.
[EngineTest(ExpectedResult.Pass)]
public class ReferenceTupleWrappedRowClassInference<T>
{
    public static IEnumerable<Tuple<TestDataRow<int>>> Rows() => [System.Tuple.Create(new TestDataRow<int>(42))];

    [Test, MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)42);
    }
}

// Finding 2: a nullable tuple row infers no scalar class type. Expected only the explicit C<int>.Run(1, "one"),
// 1 test, and no C<(int, string)?> test.
[EngineTest(ExpectedResult.Pass)]
[GenerateGenericTest(typeof(int))]
public class NullableTupleRowExplicitClass<T>
{
    public static IEnumerable<(int, string)?> Rows() => [(1, "one")];

#pragma warning disable TUnit0001 // Analyzer rejects the nullable tuple row (triage finding).
    [Test, MethodDataSource(nameof(Rows))]
    public async Task Run(T value, string name)
#pragma warning restore TUnit0001
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)1);
        await Assert.That(name).IsEqualTo("one");
    }
}

public abstract class InheritedRowsBase
{
    public static IEnumerable<int> Rows() => [1];
}

// "Inherited" acceptance row: a member inherited from a non-generic base infers C<int>, 1 test.
[EngineTest(ExpectedResult.Pass)]
public class InheritedMemberClassInference<T> : InheritedRowsBase
{
    [Test, MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo((T)(object)1);
    }
}
