using TUnit.Core.Helpers;

namespace TUnit.UnitTests;

/// <summary>
/// Inherited string rows stay strings in generated code, so these conversions happen at runtime.
/// </summary>
public class CastHelperStringArgumentTests
{
    [Test]
    [Arguments("Friday")]
    [Arguments("5")]
    public async Task String_To_Enum(string value)
    {
        await Assert.That(CastHelper.Cast<DayOfWeek>(value)).IsEqualTo(DayOfWeek.Friday);
        await Assert.That(CastHelper.Cast<DayOfWeek?>(value)).IsEqualTo(DayOfWeek.Friday);
    }

    [Test]
    public async Task Unknown_Enum_Name_Is_Rejected()
    {
        await Assert.That(() => CastHelper.Cast<DayOfWeek>("Someday")).Throws<InvalidCastException>();
    }

    [Test]
    public async Task Jagged_String_Array_To_Nullable_Int_Array()
    {
        var result = CastHelper.ToTrailingArray<int?[]>(new object[] { null!, new string[] { "42" } });

        await Assert.That(result.Length).IsEqualTo(2);
        await Assert.That(result[0]).IsNull();
        await Assert.That(result[1]).IsEquivalentTo(new int?[] { 42 });
    }
}
