using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7883;

// Review findings on #7883. A class with several public constructors builds each row with the first constructor it
// fits exactly, else the first it fits through the argument binder's conversions, in both modes.
#pragma warning disable TUnit0052, TUnit0046

// The exact fit wins over an earlier constructor the row would only reach by parsing "2".
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, "2")]
public class ExactFitBeatsConvertibleFit<T>
{
    private readonly string _built;

    public ExactFitBeatsConvertibleFit(T a, T b) => _built = "same";

    public ExactFitBeatsConvertibleFit(T a, string b) => _built = $"string:{b}";

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo("string:2");
    }
}

public sealed class Plain;

// A string only fits a parameter the binder can parse it into, so "label" builds C(string), not C(Plain).
[EngineTest(ExpectedResult.Pass)]
[Arguments("label")]
public class StringSkipsUnparsableConstructor
{
    private readonly string _built;

    public StringSkipsUnparsableConstructor(Plain value) => _built = "plain";

    public StringSkipsUnparsableConstructor(string value) => _built = $"string:{value}";

    [Test]
    public async Task Run() => await Assert.That(_built).IsEqualTo("string:label");
}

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
