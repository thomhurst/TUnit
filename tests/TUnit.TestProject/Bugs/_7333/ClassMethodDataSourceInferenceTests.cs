using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7333;

public static class Sources
{
    public static IEnumerable<int> Ints() => [3];
}

// The class-level member's declared rows infer C<int>; 1 test in both modes.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(typeof(Sources), nameof(Sources.Ints))]
public class ExternalNoMethodRows<T>(T a)
{
    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)a).IsEqualTo(3);
    }
}

// The same with a member of the class itself; 1 test in both modes.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Ints))]
public class OwnNoMethodRows<T>(T a)
{
    public static IEnumerable<int> Ints() => [3];

    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)a).IsEqualTo(3);
    }
}

// A class [Arguments] row and a member inferring the same types both run on C<int>; 2 tests in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1)]
[MethodDataSource(nameof(Rows))]
public class ArgumentsBesideMemberRows<T>(T value)
{
    public static IEnumerable<int> Rows() => [5];

    [Test]
    public async Task Test()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value is 1 or 5).IsTrue();
    }
}

// Rows declared with the class's own type parameter say nothing about T: both modes report a failed test instead of
// emitting nothing. Expected failure, so no [EngineTest].
[MethodDataSource(nameof(Values))]
public class OwnTypeParameterRows<T>(T value)
{
    public static IEnumerable<T> Values() => [];

    [Test]
    public void Test() => _ = value;
}
