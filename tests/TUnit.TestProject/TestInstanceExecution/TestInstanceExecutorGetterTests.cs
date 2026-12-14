using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.TestInstanceExecution;

[EngineTest(ExpectedResult.Pass)]
public class TestInstanceExecutorLeafTests
{
    private string? _caption;
    private int _number;

    [MethodDataSource(nameof(CaptionValue))]
    public required string Caption
    {
        get => throw new InvalidOperationException("Dependency discovery read an injected string.");
        set => _caption = value;
    }

    [MethodDataSource(nameof(NumberValue))]
    public required int Number
    {
        get => throw new InvalidOperationException("Dependency discovery read an injected integer.");
        set => _number = value;
    }

    public static string CaptionValue() => "injected";
    public static int NumberValue() => 23;

    [Test]
    public async Task InertValuesAreAssignedWithoutReadingThemBack()
    {
        await Assert.That(_caption).IsEqualTo("injected");
        await Assert.That(_number).IsEqualTo(23);
    }
}
