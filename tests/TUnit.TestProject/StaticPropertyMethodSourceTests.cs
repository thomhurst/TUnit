using TUnit.TestProject.Attributes;

namespace TUnit.TestProject;

/// <summary>
/// Trimming must keep a source method that only a static property of a helper class uses.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class StaticPropertyMethodSourceTests
{
    [Test]
    public async Task Own_Method() => await Assert.That(StaticMethodSourceHelper.FromOwnMethod).IsEqualTo("own");

    [Test]
    public async Task Method_Of_Another_Type() => await Assert.That(StaticMethodSourceHelper.FromOtherType).IsEqualTo("other");
}

public class StaticMethodSourceHelper
{
    [MethodDataSource(nameof(OwnSource))]
    public static string? FromOwnMethod { get; set; }

    [MethodDataSource(typeof(StaticMethodSourceProvider), nameof(StaticMethodSourceProvider.Create))]
    public static string? FromOtherType { get; set; }

    public static string OwnSource() => "own";
}

internal class StaticMethodSourceProvider
{
    public static string Create() => "other";
}
