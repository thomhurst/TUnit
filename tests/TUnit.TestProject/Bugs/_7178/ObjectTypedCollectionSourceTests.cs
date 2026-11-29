using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7178;

// An accessible [MethodDataSource] member whose declared type does not fix the row shape is split by
// its runtime value in both modes: a collection gives one row per element, anything else one row.

public class RowValue
{
    public required int Value { get; init; }
}

[EngineTest(ExpectedResult.Pass)]
public class ObjectTypedCollectionSourceTests
{
    public static object PropertyRows => new[] { 53, 54 };

    public static object MethodRows() => new[] { 55, 56 };

    public object InstanceMethodRows() => new List<int> { 57, 58 };

    public static IEnumerable<int> InterfaceRows => new[] { 59, 60 };

    public static IComparable InterfaceSingleRow => 61;

    public static object StringRow => "whole";

    public static RowValue ClassSingleRow => new() { Value = 62 };

    [Test]
    [MethodDataSource(nameof(PropertyRows))]
    public async Task Property(int value)
    {
        await Assert.That(value).IsBetween(53, 54);
    }

    // TUnit0001 cannot check an object-typed method's rows at compile time; they bind at run time.
#pragma warning disable TUnit0001
    [Test]
    [MethodDataSource(nameof(MethodRows))]
    public async Task Method(int value)
    {
        await Assert.That(value).IsBetween(55, 56);
    }

    [Test]
    [MethodDataSource(nameof(InstanceMethodRows))]
    public async Task InstanceMethod(int value)
    {
        await Assert.That(value).IsBetween(57, 58);
    }
#pragma warning restore TUnit0001

    [Test]
    [MethodDataSource(nameof(InterfaceRows))]
    public async Task Interface(int value)
    {
        await Assert.That(value).IsBetween(59, 60);
    }

    [Test]
    [MethodDataSource(nameof(InterfaceSingleRow))]
    public async Task InterfaceSingle(IComparable value)
    {
        await Assert.That(value).IsEqualTo(61);
    }

    [Test]
    [MethodDataSource(nameof(StringRow))]
    public async Task String(string value)
    {
        await Assert.That(value).IsEqualTo("whole");
    }

    [Test]
    [MethodDataSource(nameof(ClassSingleRow))]
    public async Task ClassSingle(RowValue value)
    {
        await Assert.That(value.Value).IsEqualTo(62);
    }
}
