using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7883;

// Fourth round of review findings on #7883.
#pragma warning disable TUnit0052, TUnit0046

// Two rows infer the same C<int> through different constructors, and each row keeps its own: (1, "2", "3") cannot
// bind (T, T, int) because T would be both int and string, so it builds (T, string, int); (4, 5, 6) builds (T, T, int).
[EngineTest(ExpectedResult.Pass)]
[Arguments(1, "2", "3")]
[Arguments(4, 5, 6)]
public class RowsInferringOneClassKeepTheirConstructors<T>
{
    private readonly string _built;
    private readonly object? _first;

    public RowsInferringOneClassKeepTheirConstructors(T a, T b, int c) => (_built, _first) = ("same", a);

    public RowsInferringOneClassKeepTheirConstructors(T a, string b, int c) => (_built, _first) = ($"string:{b}", a);

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo(Equals(_first, 1) ? "string:2" : "same");
    }
}

// A declared interface column leaves the constructor to the run-time value: (1, "text") builds C(T, string).
[EngineTest(ExpectedResult.Pass)]
#pragma warning disable TUnit0001
[MethodDataSource(nameof(Rows))]
#pragma warning restore TUnit0001
public class InterfaceDeclaredColumnKeepsRuntimeChoice<T>
{
    private readonly string _built;

    public InterfaceDeclaredColumnKeepsRuntimeChoice(T id, int value) => _built = "int";

    public InterfaceDeclaredColumnKeepsRuntimeChoice(T id, string value) => _built = $"string:{value}";

    public static IEnumerable<(int, IComparable)> Rows() => [(1, "text")];

    [Test]
    public async Task Run()
    {
        await Assert.That(typeof(T)).IsEqualTo(typeof(int));
        await Assert.That(_built).IsEqualTo("string:text");
    }
}
