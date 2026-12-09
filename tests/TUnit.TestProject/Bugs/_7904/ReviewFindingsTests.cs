using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7904;

// Review findings on PR #7904. Each class runs the same tests in both modes; TUnit.Engine.Tests pins the counts.

// Overloads: Run(T) infers C<int>, the Run(T, string) overload's object[] rows infer nothing, so that overload still fails
// in both modes rather than being hidden by its sibling's test. Expected failure, so no [EngineTest].
public class OverloadedUninferredRows<T>
{
    public static IEnumerable<int> Ints() => [1];
    public static IEnumerable<object[]> Objects() => [[1, "a"]];

    [Test, MethodDataSource(nameof(Ints))]
    public void Run(T value) { }

    [Test, MethodDataSource(nameof(Objects))]
    public void Run(T value, string label) { }
}

// A bare singleton tuple holding a TestDataRow of a factory: the reader invokes the factory, so T is int.
[EngineTest(ExpectedResult.Pass)]
public class SingletonTupleWrappedFactory<T>
{
    public static IEnumerable<ValueTuple<TestDataRow<Func<int>>>> Rows() => [new(new(() => 7))];

    [Test, MethodDataSource(nameof(Rows))]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)value).IsEqualTo(7);
    }
}

public static class ExternalStrings
{
    public static IEnumerable<string> Rows() => ["seed"];
}

[MethodDataSource(typeof(ExternalStrings), nameof(ExternalStrings.Rows))]
public abstract class InheritedExternalProviderBase;

// An inherited typeof(Provider) class source is read by its values, so the method source still closes C<string>.
[EngineTest(ExpectedResult.Pass)]
public class InheritedExternalProviderWithMethodSource<T>(T seed) : InheritedExternalProviderBase
{
    public static IEnumerable<string> Values() => ["value"];

    [Test, MethodDataSource(nameof(Values))]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(string));
        await Assert.That((object?)seed).IsEqualTo("seed");
        await Assert.That((object?)value).IsEqualTo("value");
    }
}

public static class ExternalNumbers
{
    public static IEnumerable<int> Rows() => [42];
}

// A type-free external class source: [Arguments(1)] closes C<int>, and the object-declared method source joins it.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(typeof(ExternalNumbers), nameof(ExternalNumbers.Rows))]
public class TypeFreeExternalSourceWithUninferredRows<T>(int number)
{
    public static IEnumerable<object> Objects() => [2];

    [Test, Arguments(1), MethodDataSource(nameof(Objects))]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(number).IsEqualTo(42);
        await Assert.That((object?)value is 1 or 2).IsTrue();
    }
}

// Loose params values are lower bounds in either order, and a null among them needs a type that holds it. This is the
// reflection run-time resolver: source-generated mode cannot infer a generic method from object[] rows at all and fails
// each test by design (#7355), so no [EngineTest]; TUnit.Engine.Tests pins each mode.
public class LooseParamsValues
{
    public static IEnumerable<object[]> Widening() => [[1, 2147483648L], [2147483648L, 1]];
    public static IEnumerable<object?[]> WithNull() => [[1, null]];

    [Test, MethodDataSource(nameof(Widening))]
    public async Task Widens<T>(params T[] values) => await Assert.That(typeof(T)).IsEqualTo(typeof(long));

    [Test, MethodDataSource(nameof(WithNull))]
    public async Task HoldsNull<T>(params T[] values)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(object));
        await Assert.That(values[1]).IsNull();
    }
}

public class IntSourceAttribute : DataSourceGeneratorAttribute<int>
{
    protected override IEnumerable<Func<int>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
    {
        yield return () => 5;
    }
}

// A typed source whose type breaks the class constraint is reported in both modes. Expected failure, so no [EngineTest].
public class TypedSourceConstraintViolation<T> where T : class
{
    [Test, IntSource]
    public void Run(T value) { }
}

// A typed source closes the class even when no parameter uses T: C<int>.Run(5) in both modes.
[EngineTest(ExpectedResult.Pass)]
public class TypedSourceWithoutGenericParameter<T>
{
    [Test, IntSource]
    public async Task Run(int value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(value).IsEqualTo(5);
    }
}

// Loose params values with no common type ([1, "x"]) infer nothing: reflection fails to resolve T instead of choosing
// object, and source-generated mode cannot infer from object[] rows at all (#7355). Expected failure in both modes, so no
// [EngineTest].
public class LooseParamsWithoutCommonType
{
    public static IEnumerable<object[]> Rows() => [[1, "x"]];

    [Test, MethodDataSource(nameof(Rows))]
    public void Run<T>(params T[] values) { }
}
