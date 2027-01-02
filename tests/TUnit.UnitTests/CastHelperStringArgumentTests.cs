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

#if NET
    [Test]
    public async Task Inherited_Parse_Is_Used()
    {
        await Assert.That(CastHelper.Cast<Self>("42")!.Text).IsEqualTo("42");
    }

    [Test]
    public async Task Inherited_Parse_Returning_The_Base_Type_Is_Used_When_The_Value_Fits()
    {
        await Assert.That(CastHelper.Cast<BaseTyped>("42")!.Text).IsEqualTo("42");
        await Assert.That(() => CastHelper.Cast<BaseTyped>("other")).Throws<InvalidCastException>();
        await Assert.That(CastHelper.CastIfNeeded(typeof(BaseTyped), "other")).IsEqualTo("other");
    }

    [Test]
    public async Task Most_Derived_Public_Parse_Wins()
    {
        await Assert.That(CastHelper.Cast<Hiding>("42")!.Text).IsEqualTo("hiding 42");
        await Assert.That(CastHelper.Cast<NotHiding>("42")!.Text).IsEqualTo("42");
    }

    [Test]
    public async Task Failing_Inherited_Parse_Is_Rejected()
    {
        await Assert.That(() => CastHelper.Cast<Self>("bad")).Throws<InvalidCastException>();
    }

    private abstract class SelfBase<TSelf> : IParsable<TSelf> where TSelf : SelfBase<TSelf>, new()
    {
        public string? Text { get; private init; }

        public static TSelf Parse(string s, IFormatProvider? provider) => s == "bad" ? throw new FormatException() : new TSelf { Text = s };

        static bool IParsable<TSelf>.TryParse(string? s, IFormatProvider? provider, out TSelf result) => throw new NotSupportedException();
    }

    private sealed class Self : SelfBase<Self>;

    private class PlainBase
    {
        public string? Text { get; protected init; }

        public static PlainBase Parse(string s, IFormatProvider? provider) => s == "other" ? new PlainBase() : new BaseTyped { Text = s };
    }

    private sealed class BaseTyped : PlainBase, IParsable<BaseTyped>
    {
        public new string? Text { get => base.Text; init => base.Text = value; }

        static BaseTyped IParsable<BaseTyped>.Parse(string s, IFormatProvider? provider) => throw new NotSupportedException();

        static bool IParsable<BaseTyped>.TryParse(string? s, IFormatProvider? provider, out BaseTyped result) => throw new NotSupportedException();
    }

    private sealed class Hiding : SelfBase<Hiding>, IParsable<Hiding>
    {
        public new string? Text { get; private init; }

        public static new Hiding Parse(string s, IFormatProvider? provider) => new() { Text = "hiding " + s };
    }

    private sealed class NotHiding : SelfBase<NotHiding>
    {
        // Neither an inaccessible nor a generic Parse hides the inherited one.
        internal static new NotHiding Parse(string s, IFormatProvider? provider) => throw new NotSupportedException();

        public static NotHiding Parse<T>(string s, IFormatProvider? provider) => throw new NotSupportedException();
    }
#endif
}
