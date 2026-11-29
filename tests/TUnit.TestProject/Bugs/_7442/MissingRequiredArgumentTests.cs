using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7442;

// An empty data source still produces its fallback test, which then has no value for a required parameter. Both modes
// must report that as a failure, instead of an array-index error (source-generated) or a silent null (reflection).
#pragma warning disable TUnit0046

[EngineTest(ExpectedResult.Failure)]
[MethodDataSource(nameof(Rows))]
public class EmptyClassSourceRequiredArgument(string value)
{
    public static IEnumerable<string> Rows() => [];

    [Test]
    public void Empty() => _ = value;
}

// A missing optional constructor argument keeps its declared default.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class EmptyClassSourceOptionalArgument(string value = "default")
{
    public static IEnumerable<string> Rows() => [];

    [Test]
    public async Task Empty() => await Assert.That(value).IsEqualTo("default");
}

// An explicit null constructor value is supplied, not missing.
[EngineTest(ExpectedResult.Pass)]
[MethodDataSource(nameof(Rows))]
public class ExplicitNullClassArgument(string? value)
{
    public static IEnumerable<string?> Rows() => [null];

    [Test]
    public async Task Null() => await Assert.That(value).IsNull();
}

// The generic class is closed from method data; its empty class source leaves the constructor value missing.
[EngineTest(ExpectedResult.Failure)]
[MethodDataSource(nameof(Rows))]
public class EmptyClassSourceMethodInferredGeneric<T>(T value)
{
    public static IEnumerable<int> Rows() => [];

    [Test]
    [Arguments(1)]
    public void Empty(T arg) => _ = value;
}

// T closed over an array does not make the declared (T value) parameter collect loose values: the row still leaves
// its required value missing, as reflection's row shapes and the generated row dispatch read the declared parameters.
[EngineTest(ExpectedResult.Failure)]
[MethodDataSource(nameof(Rows))]
public class EmptyClassSourceGenericClosedOverArray<T>(T value)
{
    public static IEnumerable<string[]> Rows() => [];

    [Test]
    [Arguments(new object[] { new[] { "a" } })]
    public void Empty(T arg) => _ = value;
}

public class EmptyMethodSourceRequiredArgument
{
    public static IEnumerable<int> Rows() => [];

    public static IEnumerable<object?[]> UntypedRows() => [];

    [EngineTest(ExpectedResult.Failure)]
    [Test]
    [MethodDataSource(nameof(Rows))]
    public void Empty(int value) => _ = value;

    [EngineTest(ExpectedResult.Failure)]
    [Test]
    [MethodDataSource(nameof(Rows), DeferEnumeration = true)]
    public void Deferred(int value) => _ = value;

    [EngineTest(ExpectedResult.Failure)]
    [Test]
    [MethodDataSource(nameof(Rows))]
    public void EmptyWithToken(int value, CancellationToken cancellationToken) => _ = value;

    // The engine supplies a CancellationToken, so a row with no values still fills the only parameter.
    [EngineTest(ExpectedResult.Pass)]
    [Test]
    [MethodDataSource(nameof(UntypedRows))]
    public async Task OnlyToken(CancellationToken cancellationToken) => await Assert.That(cancellationToken.CanBeCanceled).IsTrue();

    [EngineTest(ExpectedResult.Pass)]
    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task Optional(int value = 5) => await Assert.That(value).IsEqualTo(5);

    [EngineTest(ExpectedResult.Pass)]
    [Test]
    [MethodDataSource(nameof(Rows), DeferEnumeration = true)]
    public async Task DeferredOptional(int value = 5) => await Assert.That(value).IsEqualTo(5);
}
