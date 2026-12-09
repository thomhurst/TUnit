using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7334;

public static class Sources
{
    public static IEnumerable<Func<(int, string)>> Rows() => [() => (1, "one")];
}

// A tuple row from a class-level [MethodDataSource] spreads across the constructor and instantiates a class with
// several type parameters, in both modes: ExternalTuple<int, string> runs once with both values.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(typeof(Sources), nameof(Sources.Rows))]
public class ExternalTuple<T1, T2>(T1 a, T2 b)
{
    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T1)).IsEqualTo(typeof(int));
        await Assert.That(typeof(T2)).IsEqualTo(typeof(string));
        await Assert.That((object?)a).IsEqualTo(1);
        await Assert.That((object?)b).IsEqualTo("one");
    }
}

[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class OwnTuple<T1, T2>(T1 a, T2 b)
{
    public static IEnumerable<Func<(int, string)>> Rows() => [() => (2, "two")];

    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T1)).IsEqualTo(typeof(int));
        await Assert.That(typeof(T2)).IsEqualTo(typeof(string));
        await Assert.That((object?)a).IsEqualTo(2);
        await Assert.That((object?)b).IsEqualTo("two");
    }
}

// A row that cannot infer every class type parameter, such as IEnumerable<Func<int>> for C<T1, T2>(T1 a, T2 b), is
// rejected at compile time by TUnit0001, so it never silently disappears.
