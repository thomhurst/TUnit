using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7358;

public static class Sources
{
    public static IEnumerable<object> FortyThree() => [43];

    public static IEnumerable<int> TypedFortyThree() => [43];
}

// Issue example: no constructor parameter uses T, so neither class source supplies T. The null method row
// infers object: C<object> runs twice, number = 42 and 43.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
#pragma warning disable TUnit0001 // Analyzer rejects the object-typed class source (triage finding).
[MethodDataSource(typeof(Sources), nameof(Sources.FortyThree))]
#pragma warning restore TUnit0001
public class C<T>(int number)
{
    [Test]
    [Arguments(null)]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(object));
        await Assert.That(value).IsNull();
        await Assert.That(number is 42 or 43).IsTrue();
    }
}

// Untyped class source alone: C<object> runs once with number = 43.
[EngineTest(ExpectedResult.Pass)]
#pragma warning disable TUnit0001 // Analyzer rejects the object-typed class source (triage finding).
[MethodDataSource(typeof(Sources), nameof(Sources.FortyThree))]
#pragma warning restore TUnit0001
public class UntypedSourceOnly<T>(int number)
{
    [Test]
    [Arguments(null)]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(object));
        await Assert.That(value).IsNull();
        await Assert.That(number).IsEqualTo(43);
    }
}

// Typed class source whose int goes to a non-T parameter: still supplies no T. C<object> runs once, number = 43.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(typeof(Sources), nameof(Sources.TypedFortyThree))]
public class TypedSourceOnly<T>(int number)
{
    [Test]
    [Arguments(null)]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(object));
        await Assert.That(value).IsNull();
        await Assert.That(number).IsEqualTo(43);
    }
}
