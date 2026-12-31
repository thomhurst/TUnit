using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8285;

[EngineTest(ExpectedResult.Pass)]
public class StaticPropertyMethodDataSourceTests
{
    [MethodDataSource(nameof(Source))]
    public static string? Value { get; set; }

    [MethodDataSource<Other>(nameof(Other.Source))]
    public static string? OtherValue { get; set; }

    public static string Source => "property";

    [Test]
    public async Task Static_properties_are_injected_from_property_sources()
    {
        await Assert.That(Value).IsEqualTo("property");
        await Assert.That(OtherValue).IsEqualTo("other");
    }
}

public class Other
{
    public static string Source => "other";
}

public class HiddenSourceBase
{
    public static string Source() => "base method";
}

[EngineTest(ExpectedResult.Pass)]
public class HiddenStaticPropertyMethodDataSourceTests : HiddenSourceBase
{
    [MethodDataSource<HiddenStaticPropertyMethodDataSourceTests>(nameof(Source))]
    public static string? Value { get; set; }

    public new static string Source => "derived property";

    [Test]
    public async Task Hidden_base_method_is_called_through_its_declaring_type()
    {
        await Assert.That(Value).IsEqualTo("base method");
    }
}
