using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7883;

// Review findings on #7883. A class with several public constructors and no [TestConstructor] builds each row with the
// first constructor whose parameters suit the row's value count, in both modes; the values' types never change the
// choice, so constructors of the same arity resolve to the first declared.
#pragma warning disable TUnit0052, TUnit0046

public sealed class Plain;

// The binder converts arrays element by element, so string[] still reaches C(int[]).
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class ElementWiseArrayConversion
{
    private readonly string _built;

    public ElementWiseArrayConversion(int[] values) => _built = $"ints:{string.Join(",", values)}";

    public ElementWiseArrayConversion(bool value) => _built = "bool";

    public static IEnumerable<object[]> Rows() => [[new[] { "1", "2" }]];

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("ints:1,2");
}

// Loose values fill a params collection, and several array values fill a params array of arrays.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, 2)]
public class ParamsCollectionTail
{
    private readonly string _built;

    public ParamsCollectionTail(params IEnumerable<int> values) => _built = $"values:{string.Join(",", values)}";

    public ParamsCollectionTail(bool value) => _built = "bool";

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("values:1,2");
}

[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class ParamsArrayOfArrays
{
    private readonly string _built;

    public ParamsArrayOfArrays(params int[][] values) => _built = $"arrays:{values.Length}";

    public ParamsArrayOfArrays(bool value) => _built = "bool";

    public static IEnumerable<object[]> Rows() => [[new[] { 1 }, new[] { 2 }]];

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("arrays:2");
}

// An `in` parameter binds a value of its element type in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1)]
public class InParameterConstructor
{
    private readonly string _built;

    public InParameterConstructor(in int value) => _built = $"int:{value}";

    public InParameterConstructor(Guid value) => _built = "guid";

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("int:1");
}

// Every dispatched constructor keeps the values required members are initialized with.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, 2)]
public class RequiredMembersOnDispatchedConstructor<T>
{
    public required int Number { get; init; } = 3;

    public int Second { get; }

    public RequiredMembersOnDispatchedConstructor(int value) => Second = -1;

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public RequiredMembersOnDispatchedConstructor(T value, int second)
    {
        Number = 3;
        Second = second;
    }

    [Test]
    public async Task Run()
    {
        await Assert.That(Number).IsEqualTo(3);
        await Assert.That(Second).IsEqualTo(2);
    }
}

// Two constructors whose parameter lists become identical when T is int still compile and bind the first.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, 2)]
public class IdenticalClosedSignatures<T>
{
    private readonly string _built;

    public IdenticalClosedSignatures(T a, int b) => _built = "first";

    public IdenticalClosedSignatures(int a, T b) => _built = "second";

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo("first");
    }
}

// An omitted optional constructor parameter keeps its declared default in both modes.
[EngineTest(ExpectedResult.Pass)]
[Arguments(1)]
public class OmittedOptionalConstructorParameter<T>(T value, int count = 7)
{
    [Test]
    public async Task Run()
    {
        await Assert.That((object?)value).IsEqualTo(1);
        await Assert.That(count).IsEqualTo(7);
    }
}

// A List<T> argument fixes T exactly; a bare long beside it does not widen T, so the row keeps running on int.
[EngineTest(ExpectedResult.Pass)]
public class ExactBindingIsNotWidened
{
    public static (long, List<int>) TupleRow() => (1L, [2]);

    [Test, MethodDataSource(nameof(TupleRow))]
    public async Task Tuple<T>((T First, List<T> Values) row)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(row.Values.Count).IsEqualTo(1);
    }
}

// The same rule for a spread row in source-generated mode (T is int). Not marked [EngineTest]: reflection mode rejects
// this row at run time, as it does on main (its declared-row inference gives up and value inference finds no common
// type for long beside an exact List<int>); that difference is tracked with the method-source parity work in #7597.
public class ExactBindingIsNotWidenedSpread
{
    public static IEnumerable<(long, List<int>)> Rows() => [(1L, [2])];

    [Test, MethodDataSource(nameof(Rows))]
    public async Task Spread<T>(T scalar, List<T> values)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(values.Count).IsEqualTo(1);
    }
}

// Same-count constructors resolve to the first declared, whatever the values' types; different counts still choose per
// row: (1, 2) builds C(T a, T b), and the three-value row builds C(T a, T b, int c).
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, 2)]
[Arguments(3, 4, 5)]
public class SameCountUsesFirstDeclaredConstructor<T>
{
    private readonly string _built;

    public SameCountUsesFirstDeclaredConstructor(T a, T b) => _built = "pair";

    public SameCountUsesFirstDeclaredConstructor(T a, string b) => _built = "string";

    public SameCountUsesFirstDeclaredConstructor(T a, T b, int c) => _built = "triple";

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built is "pair" or "triple").IsTrue();
    }
}

// A plain trailing array may be omitted: (1) builds C(T value, int[] rest) with an empty array, before C(T value).
[EngineTest(ExpectedResult.Pass)]
[Arguments(1)]
public class OmittedTrailingArraySelectsFirstConstructor<T>
{
    private readonly string _built;

    public OmittedTrailingArraySelectsFirstConstructor(T value, int[] rest) => _built = $"array:{rest.Length}";

    public OmittedTrailingArraySelectsFirstConstructor(T value) => _built = "scalar";

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("array:0");
}

[EngineTest(ExpectedResult.Pass)]
[Arguments(1)]
public class OmittedTrailingArrayBesideParameterless
{
    private readonly string _built;

    public OmittedTrailingArrayBesideParameterless(int id, int[] values) => _built = $"array:{id}:{values.Length}";

    public OmittedTrailingArrayBesideParameterless() => _built = "none";

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("array:1:0");
}

// Closing T over an array does not make C(T value) collect values: the two-value row infers T = int[] through
// C(T[] values, int id) and is built with it.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class ArrayTypeArgumentKeepsDeclaredShape<T>
{
    private readonly string _built;

    public ArrayTypeArgumentKeepsDeclaredShape(T value) => _built = "scalar";

    public ArrayTypeArgumentKeepsDeclaredShape(T[] values, int id) => _built = $"array:{values.Length}:{id}";

    public static IEnumerable<(int[][], int)> Rows() => [([[1], [2]], 3)];

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int[]));
        await Assert.That(_built).IsEqualTo("array:2:3");
    }
}
