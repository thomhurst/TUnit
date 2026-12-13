using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7543;

public class StringIntSource : DataSourceGeneratorAttribute<string, int>
{
    protected override IEnumerable<Func<(string, int)>> GenerateDataSources(DataGeneratorMetadata metadata)
    {
        yield return () => ("source", 42);
    }
}

// Typed row ("source", 42) on C<T>(object first, T second): T binds to the second parameter, so T = int,
// first = "source", second = 42. 1 test, same in both modes.
[EngineTest(ExpectedResult.Pass)]
[StringIntSource]
public class DeclaredTypedSourceThroughConstructor<T>(object first, T second)
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(first).IsEqualTo("source");
        await Assert.That((object?)second).IsEqualTo(42);
    }
}

[StringIntSource]
public abstract class TypedSourceBase;

// Same row inherited from a base class: T = int, 1 test.
[EngineTest(ExpectedResult.Pass)]
public class InheritedTypedSourceThroughConstructor<T>(object first, T second) : TypedSourceBase
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(first).IsEqualTo("source");
        await Assert.That((object?)second).IsEqualTo(42);
    }
}

// Competing constructors: the [TestConstructor] (T value, object other) binds "source" to T, so T = string,
// value = "source", other = 42. 1 test.
[EngineTest(ExpectedResult.Pass)]
[StringIntSource]
public class DeclaredTypedSourceMarkedConstructor<T>
{
    private readonly T _value;
    private readonly object _other;

    public DeclaredTypedSourceMarkedConstructor(object other, T value)
    {
        throw new InvalidOperationException("The unmarked constructor must not be selected.");
    }

    [TestConstructor]
    public DeclaredTypedSourceMarkedConstructor(T value, object other)
    {
        _value = value;
        _other = other;
    }

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(string));
        await Assert.That((object?)_value).IsEqualTo("source");
        await Assert.That(_other).IsEqualTo(42);
    }
}

// The same competing constructors with the source inherited: T = string, 1 test.
[EngineTest(ExpectedResult.Pass)]
public class InheritedTypedSourceMarkedConstructor<T> : TypedSourceBase
{
    private readonly T _value;
    private readonly object _other;

    public InheritedTypedSourceMarkedConstructor(T other, object value)
    {
        throw new InvalidOperationException("The unmarked constructor must not be selected.");
    }

    [TestConstructor]
    public InheritedTypedSourceMarkedConstructor(object value, T other)
    {
        _value = other;
        _other = value;
    }

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That((object?)_value).IsEqualTo(42);
        await Assert.That(_other).IsEqualTo("source");
    }
}
