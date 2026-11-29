using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7883;

// Third round of review findings on #7883.
#pragma warning disable TUnit0052, TUnit0046

// A generic params collection takes a whole compatible collection: IEnumerable<int> rows infer T = int.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class GenericParamsCollectionTakesWholeRow<T>(params IEnumerable<T> values)
{
    public static IEnumerable<IEnumerable<int>> Rows() => [new List<int> { 1, 2 }];

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(values.Count()).IsEqualTo(2);
    }
}

// On an explicit C<int>, a "text" row builds C(string), not C(T): the open choice would close the class as C<string>.
[EngineTest(ExpectedResult.Pass)]
[GenerateGenericTest(typeof(int))]
[MethodDataSource(nameof(Rows))]
public class ExplicitInstantiationKeepsItsConstructorChoice<T>
{
    private readonly string _built;

    public ExplicitInstantiationKeepsItsConstructorChoice(T value) => _built = "value";

    public ExplicitInstantiationKeepsItsConstructorChoice(string text) => _built = $"text:{text}";

    public static IEnumerable<object> Rows() => ["text"];

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo("text:text");
    }
}

// A declared object column leaves the constructor to the run-time value: (1, "x") builds C(T, string).
// TUnit0001 checks a declared object column against each constructor's fixed type, so it is suppressed here.
[EngineTest(ExpectedResult.Pass)]
#pragma warning disable TUnit0001
[MethodDataSource(nameof(Rows))]
#pragma warning restore TUnit0001
public class UnknownDeclaredColumnKeepsRuntimeChoice<T>
{
    private readonly string _built;

    public UnknownDeclaredColumnKeepsRuntimeChoice(T id, int value) => _built = "int";

    public UnknownDeclaredColumnKeepsRuntimeChoice(T id, string value) => _built = $"string:{value}";

    public static IEnumerable<(int, object)> Rows() => [(1, "x")];

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo("string:x");
    }
}

// A closed tuple element takes the binder's conversions: "7" reaches the int element in source-generated mode. Not
// marked [EngineTest]: reflection's constructor factory does not rebuild a tuple parameter from a differently typed
// tuple (its method invokers do), as on main; that belongs with the class-row follow-ups (#7597).
[MethodDataSource(nameof(Rows))]
public class TupleElementConversion<T>((T Value, int Count) row)
{
    public static IEnumerable<(int, string)> Rows() => [(42, "7")];

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(row.Count).IsEqualTo(7);
    }
}

// A binding an interface candidate confirms stays exact: IList<int> keeps T = int beside a later long.
[EngineTest(ExpectedResult.Pass)]
public class ConfirmedCandidateBindingStaysExact
{
    public static (int, List<int>, long) Row() => (1, [], 2L);

    [Test, MethodDataSource(nameof(Row))]
    public async Task Run<T>((T First, IList<T> Values, T Last) row)
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(row.Values.Count).IsEqualTo(0);
    }
}

// A row with more values than any constructor takes fails instead of dropping values. Not marked [EngineTest]: the
// failure is intentional.
#pragma warning disable TUnit0001
[MethodDataSource(nameof(Rows))]
#pragma warning restore TUnit0001
public class ExtraValuesFailInsteadOfDisappearing
{
    private readonly string _built;

    public ExtraValuesFailInsteadOfDisappearing(int value) => _built = "int";

    public ExtraValuesFailInsteadOfDisappearing(string value) => _built = "string";

    public static IEnumerable<object[]> Rows() => [[1, 2]];

    [Test]
    public void Run() => _ = _built;
}
