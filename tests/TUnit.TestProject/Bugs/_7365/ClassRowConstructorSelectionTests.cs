using TUnit.TestProject.Attributes;

// These classes deliberately have several constructors without [TestConstructor] (TUnit0052) and array rows (TUnit0046).
#pragma warning disable TUnit0052, TUnit0046

namespace TUnit.TestProject.Bugs._7365;

// Both modes pick a class row's constructor by one rule: [TestConstructor], else the first public constructor the
// row's values fit. The same constructor infers the class type arguments and builds the instance.

// [Arguments(new[] { 1 })] fits C(T value) first, so it runs on C<int[]>. The member row ([2], 3) has two values, which
// only C(T[] values, int id) takes, so it runs on C<int> through that constructor. Neither value is dropped.
[EngineTest(ExpectedResult.Pass)]
[Arguments(new[] { 1 })]
[MethodDataSource(nameof(Rows))]
public class RowsChooseTheirOwnConstructor<T>
{
    private readonly string _built;

    public RowsChooseTheirOwnConstructor(T value) => _built = $"value:{Describe(value)}";

    public RowsChooseTheirOwnConstructor(T[] values, int id) => _built = $"values:{string.Join(",", values)}:{id}";

    public static IEnumerable<(int[], int)> Rows() => [([2], 3)];

    private static string Describe(object? value) => value is int[] array ? string.Join(",", array) : value?.ToString() ?? "null";

    [Test]
    public async Task Run()
    {
        if (typeof(T) == typeof(int[]))
        {
            await Assert.That(_built).IsEqualTo("value:1");
        }
        else
        {
            await Assert.That(typeof(T)).IsEqualTo(typeof(int));
            await Assert.That(_built).IsEqualTo("values:2:3");
        }
    }
}

// [Arguments(42)] fits C(int number), declared first, so the row is type-free and the method row infers C<int>. On
// C<int> both constructors take an int; the first declared one builds the instance.
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class FirstFittingConstructorWins<T>
{
    private readonly string _built;

    public FirstFittingConstructorWins(int number) => _built = $"number:{number}";

    public FirstFittingConstructorWins(T value) => _built = $"value:{value}";

    [Test]
    [Arguments(1)]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo("number:42");
    }
}

// A [TestConstructor] wins even when an earlier constructor fits better: the row builds C(long number), never C(int).
[EngineTest(ExpectedResult.Pass)]
[Arguments(42)]
public class TestConstructorWinsOverNumericOverload<T>
{
    private readonly string _built;

    public TestConstructorWinsOverNumericOverload(int number) => _built = $"int:{number}";

    [TestConstructor]
    public TestConstructorWinsOverNumericOverload(long number) => _built = $"long:{number}";

    [Test]
    [Arguments("s")]
    public async Task Run(T value)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(string));
        await Assert.That(_built).IsEqualTo("long:42");
    }
}

// A null value fits both one-parameter constructors of C<string[]>; the [TestConstructor] builds the instance.
[EngineTest(ExpectedResult.Pass)]
[Arguments<string[]>(null!)]
public class NullRowUsesTestConstructor<T>
{
    private readonly string _built;

    public NullRowUsesTestConstructor(T[] values) => _built = "values";

    [TestConstructor]
    public NullRowUsesTestConstructor(T value) => _built = "value";

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(string[]));
        await Assert.That(_built).IsEqualTo("value");
    }
}

// A primary constructor is a public constructor like any other.
[EngineTest(ExpectedResult.Pass)]
[Arguments("primary")]
public class PrimaryConstructorRow<T>(T value)
{
    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(string));
        await Assert.That((object?)value).IsEqualTo("primary");
    }
}
