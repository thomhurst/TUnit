using TUnit.TestProject.Attributes;
using TUnit.Core.Interfaces;

namespace TUnit.TestProject.Bugs._7212;

/// <summary>
/// A row whose single value is a tuple of the first data parameter's type binds to that parameter
/// whole, and the remaining optional or params parameters take their defaults, in both
/// source-generated and reflection mode, for object[] and typed sources (#7212, #7340).
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class TupleParameterWithOptionalParameterTests
{
    public static IEnumerable<object[]> TupleRows()
    {
        yield return [(25, 26)];
    }

    public static IEnumerable<(int, int)> TypedTupleRows()
    {
        yield return (25, 26);
    }

    public static IEnumerable<TestDataRow<(int, int)>> WrappedTupleRows()
    {
        yield return new TestDataRow<(int, int)>((25, 26));
    }

    public static Task<IEnumerable<(int, int)>> TaskTupleRows() => Task.FromResult(TypedTupleRows());

    public static ValueTask<IEnumerable<(int, int)>> ValueTaskTupleRows() => new(TypedTupleRows());

    public static async IAsyncEnumerable<(int, int)> AsyncTupleRows()
    {
        await Task.Yield();
        yield return (25, 26);
    }

    public IEnumerable<(int, int)> InstanceTupleRows() => TypedTupleRows();

    public static IEnumerable<object[]> TupleAndValueRows()
    {
        yield return [(25, 26), 7];
    }

    public static IEnumerable<((int, int), int)> NestedTupleRows()
    {
        yield return ((25, 26), 7);
    }

    public static IEnumerable<Tuple<int, string>> ReferenceRows() => [Tuple.Create(25, "tuple")];

    [Test, MethodDataSource(nameof(ReferenceRows))]
    public async Task Reference_Tuple_And_Array(Tuple<int, string> pair, int[] rest)
    {
        await Assert.That(pair.Item1).IsEqualTo(25);
        await Assert.That(pair.Item2).IsEqualTo("tuple");
        await Assert.That(rest).IsEmpty();
    }

    public static IEnumerable<TestDataRow<Tuple<int, string>>> WrappedReferenceRows() =>
        [new(Tuple.Create(25, "tuple"))];

    [Test, MethodDataSource(nameof(WrappedReferenceRows))]
    public async Task Wrapped_Reference_Tuple_And_Array(Tuple<int, string> pair, int[] rest)
    {
        await Assert.That(pair.Item1).IsEqualTo(25);
        await Assert.That(pair.Item2).IsEqualTo("tuple");
        await Assert.That(rest).IsEmpty();
    }

    // Generic whole-row analyzer matching is tracked by #7622.
#pragma warning disable TUnit0001
    [Test, GenerateGenericTest(typeof(int)), MethodDataSource(nameof(ReferenceRows))]
    public async Task Generic_Reference_Tuple_And_Array<T>(Tuple<T, string> pair, int[] rest)
    {
        await Assert.That(pair.Item1).IsEqualTo((T)(object)25);
        await Assert.That(pair.Item2).IsEqualTo("tuple");
        await Assert.That(rest).IsEmpty();
    }

#pragma warning restore TUnit0001

    [Test, MethodDataSource(nameof(TypedTupleRows)), MethodDataSource(nameof(WrappedTupleRows))]
    public async Task Tuple_And_Array((int, int) pair, int[] rest, CancellationToken token)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(rest).IsEmpty();
        await Assert.That(token.CanBeCanceled).IsTrue();
    }

    [Test]
    [MethodDataSource(nameof(TupleRows))]
    [MethodDataSource(nameof(TypedTupleRows))]
    [MethodDataSource(nameof(WrappedTupleRows))]
    [MethodDataSource(nameof(TaskTupleRows))]
    [MethodDataSource(nameof(ValueTaskTupleRows))]
    [MethodDataSource(nameof(AsyncTupleRows))]
    [MethodDataSource(nameof(InstanceTupleRows))]
    public async Task Tuple_And_Optional((int, int) pair, int extra = 5)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(5);
    }

    [Test]
    [MethodDataSource(nameof(TupleRows))]
    [MethodDataSource(nameof(TypedTupleRows))]
    [MethodDataSource(nameof(WrappedTupleRows))]
    public async Task Tuple_And_Two_Optionals((int, int) pair, int extra = 5, string name = "default")
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(5);
        await Assert.That(name).IsEqualTo("default");
    }

    [Test]
    [MethodDataSource(nameof(TupleRows))]
    [MethodDataSource(nameof(TypedTupleRows))]
    [MethodDataSource(nameof(WrappedTupleRows))]
    public async Task Tuple_Optional_And_Token((int, int) pair, int extra = 5, CancellationToken token = default)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(5);
        await Assert.That(token.CanBeCanceled).IsTrue();
    }

    [Test]
    [MethodDataSource(nameof(TupleRows))]
    [MethodDataSource(nameof(TypedTupleRows))]
    [MethodDataSource(nameof(WrappedTupleRows))]
    public async Task Token_Tuple_And_Optional(CancellationToken token, (int, int) pair, int extra = 5)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(5);
        await Assert.That(token.CanBeCanceled).IsTrue();
    }

    [Test]
    [MethodDataSource(nameof(TupleRows))]
    [MethodDataSource(nameof(TypedTupleRows))]
    [MethodDataSource(nameof(WrappedTupleRows))]
    public async Task Tuple_And_Params((int, int) pair, params int[] rest)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(rest).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(TupleRows))]
    [MethodDataSource(nameof(TypedTupleRows))]
    [MethodDataSource(nameof(WrappedTupleRows))]
    public async Task Tuple_And_Params_Collection((int, int) pair, params IEnumerable<int> rest)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(rest).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(TupleAndValueRows))]
    public async Task Tuple_And_Supplied_Optional((int, int) pair, int extra = 5)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(7);
    }

    [Test]
    [MethodDataSource(nameof(NestedTupleRows))]
    public async Task Nested_Tuple_Row_Is_Spread((int, int) pair, int extra = 5)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(7);
    }
}


[EngineTest(ExpectedResult.Pass)]
public class MutableTupleWithOptionalParameterTests
{
    public static Func<(Fixture, int)> ValueRow() => () => (CreateFixture(), 26);
    private static Fixture CreateFixture()
    {
        // #7609 tracks generated struct setters copying the box. Exercise the reflection
        // property setter here, as MutableTuplePropertyInjectionTests does.
        PropertySourceRegistry.Register(typeof(Fixture), new MissingPropertySource());
        return new Fixture();
    }
    public static IEnumerable<TestDataRow<Func<(Fixture, int)>>> WrappedRows()
    {
        yield return new TestDataRow<Func<(Fixture, int)>>(ValueRow());
    }
    public static IEnumerable<object[]> ArrayRows()
    {
        yield return [(CreateFixture(), 26)];
    }
    public static Tuple<Fixture, int> ReferenceRow() => Tuple.Create(CreateFixture(), 26);

    [Test, MethodDataSource(nameof(ValueRow)), MethodDataSource(nameof(WrappedRows)), MethodDataSource(nameof(ArrayRows))]
    public async Task Mutable_Tuple_And_Optional((Fixture, int) pair, int extra = 5)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(extra).IsEqualTo(5);
    }

    [Test, MethodDataSource(nameof(ValueRow)), MethodDataSource(nameof(WrappedRows))]
    public async Task Mutable_Tuple_And_Params((Fixture, int) pair, params int[] rest)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(rest).IsEmpty();
    }

    [Test, MethodDataSource(nameof(ValueRow))]
    public async Task Token_Mutable_Tuple_And_Optional(CancellationToken token, (Fixture, int) pair, int extra = 5)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(extra).IsEqualTo(5);
        await Assert.That(token.CanBeCanceled).IsTrue();
    }

    [Test, MethodDataSource(nameof(ValueRow))]
    public async Task Mutable_Tuple_Optional_And_Token((Fixture, int) pair, int extra = 5, CancellationToken token = default)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(extra).IsEqualTo(5);
        await Assert.That(token.CanBeCanceled).IsTrue();
    }

    [Test, MethodDataSource(nameof(ReferenceRow))]
    public async Task Mutable_Reference_Tuple_And_Optional(Tuple<Fixture, int> pair, int extra = 5)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(extra).IsEqualTo(5);
    }

    [Test, MethodDataSource(nameof(ReferenceRow))]
    public async Task Mutable_Reference_Tuple_And_Params(Tuple<Fixture, int> pair, params int[] rest)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(rest).IsEmpty();
    }

    [Test, MethodDataSource(nameof(ReferenceRow))]
    public async Task Mutable_Reference_Tuple_And_Array(Tuple<Fixture, int> pair, int[] rest)
    {
        await Check(pair.Item1, pair.Item2);
        await Assert.That(rest).IsEmpty();
    }

    public static Func<((Fixture, int), int)> NestedValueRow() => () => ((CreateFixture(), 26), 27);
    public static Func<Tuple<(Fixture, int), int>> NestedReferenceRow() => () => Tuple.Create((CreateFixture(), 26), 27);

    [Test, MethodDataSource(nameof(NestedValueRow))]
    public async Task Nested_Mutable_Tuple_And_Optional(((Fixture, int), int) pair, int extra = 5)
    {
        await Check(pair.Item1.Item1, pair.Item1.Item2);
        await Assert.That(pair.Item2).IsEqualTo(27);
        await Assert.That(extra).IsEqualTo(5);
    }

    [Test, MethodDataSource(nameof(NestedReferenceRow))]
    public async Task Nested_Mutable_Reference_Tuple_And_Optional(Tuple<(Fixture, int), int> pair, int extra = 5)
    {
        await Check(pair.Item1.Item1, pair.Item1.Item2);
        await Assert.That(pair.Item2).IsEqualTo(27);
        await Assert.That(extra).IsEqualTo(5);
    }

    public static Func<(Tuple<Fixture, int>, int)> NestedInnerReferenceRow() => () => (Tuple.Create(CreateFixture(), 26), 27);

    [Test, MethodDataSource(nameof(NestedInnerReferenceRow))]
    public async Task Nested_Inner_Reference_Tuple_And_Optional((Tuple<Fixture, int>, int) pair, int extra = 5)
    {
        await Check(pair.Item1.Item1, pair.Item1.Item2);
        await Assert.That(pair.Item2).IsEqualTo(27);
        await Assert.That(extra).IsEqualTo(5);
    }

    public static IEnumerable<object[]> ErasedNestedRows()
    {
        yield return [((CreateFixture(), 26), 27)];
    }

    [Test, MethodDataSource(nameof(ErasedNestedRows))]
    public async Task Nested_Mutable_Tuple_Object_Target((object, int) pair)
    {
        var inner = ((Fixture, int))pair.Item1;
        await Check(inner.Item1, inner.Item2);
        await Assert.That(pair.Item2).IsEqualTo(27);
    }

    [Test, MethodDataSource(nameof(ErasedNestedRows))]
    public async Task Spread_Mutable_Tuple_Object_Target(object nested, int value)
    {
        var inner = ((Fixture, int))nested;
        await Check(inner.Item1, inner.Item2);
        await Assert.That(value).IsEqualTo(27);
    }

    [Test, MethodDataSource(nameof(ErasedNestedRows))]
    public async Task Spread_Mutable_Tuple_Object_Before_Params(object nested, params int[] values)
    {
        var inner = ((Fixture, int))nested;
        await Check(inner.Item1, inner.Item2);
        await Assert.That(values.Length).IsEqualTo(1);
        await Assert.That(values[0]).IsEqualTo(27);
    }

    public static IEnumerable<object[]> ErasedParamsRows()
    {
        yield return [(0, ((CreateFixture(), 26), 27))];
        yield return [(0, ((CreateFixture(), 26), 27), ((CreateFixture(), 26), 27))];
    }

    [Test, MethodDataSource(nameof(ErasedParamsRows))]
    public async Task Spread_Mutable_Tuple_Params_Elements(int first, params object[] values)
    {
        await Assert.That(first).IsEqualTo(0);
        foreach (var value in values)
        {
            var outer = (((Fixture, int), int))value;
            await Check(outer.Item1.Item1, outer.Item1.Item2);
            await Assert.That(outer.Item2).IsEqualTo(27);
        }
    }

    public static Func<ValueTuple<ValueTuple<Fixture>>> NestedSingletonRow()
        => () => new(new ValueTuple<Fixture>(CreateFixture()));

    [Test, MethodDataSource(nameof(NestedSingletonRow))]
    public async Task Nested_Mutable_Singleton_Tuple(ValueTuple<ValueTuple<Fixture>> pair)
    {
        await Check(pair.Item1.Item1, 26);
    }

    public static IEnumerable<object[]> ErasedReferenceRows()
    {
        yield return [(Tuple.Create(CreateFixture(), 26), 27)];
    }

    [Test, MethodDataSource(nameof(ErasedReferenceRows))]
    public async Task Nested_Mutable_Reference_Object_Target((object, int) pair)
    {
        var inner = (Tuple<Fixture, int>)pair.Item1;
        await Check(inner.Item1, inner.Item2);
        await Assert.That(pair.Item2).IsEqualTo(27);
    }

    [Test, MethodDataSource(nameof(ErasedNestedRows))]
    public async Task Nested_Mutable_Tuple_Interface_Target((System.Runtime.CompilerServices.ITuple, int) pair)
    {
        await Check((Fixture)pair.Item1[0]!, (int)pair.Item1[1]!);
        await Assert.That(pair.Item1.GetType()).IsEqualTo(typeof((Fixture, int)));
    }

    public static IEnumerable<object[]> HiddenRows()
    {
        yield return [((new HiddenFixture(), 26), 27)];
        yield return [(Tuple.Create(new HiddenFixture(), 26), 27)];
    }

    [Test, MethodDataSource(nameof(HiddenRows))]
    public async Task Private_Mutable_Tuple_Object_Target((object, int) pair)
    {
        var inner = (System.Runtime.CompilerServices.ITuple)pair.Item1;
        var fixture = (HiddenFixture)inner[0]!;
        await Assert.That(fixture.Initialized).IsTrue();
        await Assert.That(fixture.Started).IsTrue();
        await Assert.That((int)inner[1]!).IsEqualTo(26);
        await Assert.That(pair.Item2).IsEqualTo(27);
    }

    public static IEnumerable<object[]> LongErasedRows()
    {
        yield return [((CreateFixture(), 2, 3, 4, 5, 6, 7, 8, 9), 27)];
    }

    [Test, MethodDataSource(nameof(LongErasedRows))]
    public async Task Long_Mutable_Tuple_Object_Target((object, int) pair)
    {
        var inner = ((Fixture, int, int, int, int, int, int, int, int))pair.Item1;
        await Check(inner.Item1, 26);
        await Assert.That(inner.Item9).IsEqualTo(9);
        await Assert.That(pair.Item2).IsEqualTo(27);
    }

    private struct HiddenFixture : IAsyncInitializer, ITestStartEventReceiver
    {
        public bool Initialized;
        public bool Started;
        public int Order => 0;
        public ValueTask InitializeAsync(CancellationToken cancellationToken) { Initialized = true; return ValueTask.CompletedTask; }
        public ValueTask OnTestStart(TestContext context, CancellationToken cancellationToken) { Started = true; return default; }
    }

    private static async Task Check(Fixture fixture, int number)
    {
        await Assert.That(fixture.Initialized).IsTrue();
        await Assert.That(fixture.Started).IsTrue();
        await Assert.That(fixture.Dependency).IsNotNull();
        await Assert.That(number).IsEqualTo(26);
    }

    public struct Fixture : IAsyncInitializer, ITestStartEventReceiver
    {
        public bool Initialized;
        public bool Started;
        public int Order => 0;
        [ClassDataSource<Dependency>]
        public Dependency? Dependency { get; set; }
        public ValueTask InitializeAsync(CancellationToken cancellationToken)
        {
            Initialized = true;
            return ValueTask.CompletedTask;
        }
        public ValueTask OnTestStart(TestContext context, CancellationToken cancellationToken)
        {
            Started = true;
            return default;
        }
    }
    public sealed class Dependency;
    private sealed class MissingPropertySource : TUnit.Core.Interfaces.SourceGenerator.IPropertySource
    {
        public Type Type => typeof(Fixture);
        public bool ShouldInitialize => false;
        public IEnumerable<TUnit.Core.Interfaces.SourceGenerator.PropertyInjectionMetadata> GetPropertyMetadata() => [];
    }
}

[EngineTest(ExpectedResult.Pass)]
public class ConvertedAndGenericTupleOptionalTests
{
    public static IEnumerable<object[]> ConvertedRows()
    {
        // Erased sources cannot expose conversion operators to the AOT generator.
        TUnit.Core.Converters.AotConverterRegistry.Register<ConvertibleList, (int, int)>(value => value);
        yield return [new ConvertibleList()];
    }
    public static IEnumerable<object[]> GenericRows() => [[(25, 26)]];

    [Test, MethodDataSource(nameof(ConvertedRows))]
    public async Task Convertible_List_And_Optional((int, int) pair, int extra = 5)
    {
        await Assert.That(pair).IsEqualTo((25, 26));
        await Assert.That(extra).IsEqualTo(5);
    }

    [Test, GenerateGenericTest(typeof(int)), MethodDataSource(nameof(GenericRows))]
    public async Task Generic_Tuple_And_Optional<T>((T, int) pair, int extra = 5)
    {
        await Assert.That(pair.Item1).IsEqualTo((T)(object)25);
        await Assert.That(pair.Item2).IsEqualTo(26);
        await Assert.That(extra).IsEqualTo(5);
    }

    public sealed class ConvertibleList : List<object>
    {
        public static implicit operator (int, int)(ConvertibleList value) => (25, 26);
    }
}
