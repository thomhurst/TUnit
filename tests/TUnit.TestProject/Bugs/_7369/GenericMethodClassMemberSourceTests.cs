using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7369;

public static class ClassRows
{
    public static IEnumerable<Func<int>> Rows() => [() => 1];
}

// A typed class-level [MethodDataSource] closes the class for a generic test method too: TClass is int, and each
// method instantiation runs on it, in both modes.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(typeof(ClassRows), nameof(ClassRows.Rows))]
public class GenericMethodOnClassClosedByMemberSource<TClass>(TClass value)
{
    [Test]
    [GenerateGenericTest(typeof(string))]
    public async Task Run<TMethod>()
    {
        await Assert.That(typeof(TClass)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(1);
        await Assert.That(typeof(TMethod)).IsEqualTo(typeof(string));
    }
}

// The issue's repro. MixedArity<string> passes, and the [GenerateGenericTest] without type arguments fails with the
// arity message, in both modes. Not marked [EngineTest]: the failure is intentional.
[MethodDataSource(typeof(ClassRows), nameof(ClassRows.Rows))]
public class ClassMethodDataSourceGenerateGenericTestArityTests<TClass>(TClass value)
{
    public TClass Value => value;

    [Test]
    [GenerateGenericTest(typeof(string))]
    [GenerateGenericTest]
    public void MixedArity<TMethod>() { }
}
