using System.Globalization;
using TUnit.Core.Helpers;

namespace TUnit.UnitTests;

/// <summary>
/// String arguments are converted with the invariant culture, like the source generator's
/// compile-time parsing, so a row binds to the same value on every machine.
/// </summary>
public class CastHelperCultureTests
{
    [Test]
    public async Task String_To_Double_Ignores_Decimal_Comma_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => CastHelper.Cast(typeof(double), "1.5"));

        await Assert.That(result).IsEqualTo(1.5d);
    }

    [Test]
    public async Task String_To_Single_Ignores_Decimal_Comma_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => CastHelper.Cast(typeof(float), "1.5"));

        await Assert.That(result).IsEqualTo(1.5f);
    }

    [Test]
    public async Task String_To_Decimal_Ignores_Decimal_Comma_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => CastHelper.Cast(typeof(decimal), "1.5"));

        await Assert.That(result).IsEqualTo(1.5m);
    }

    [Test]
    public async Task DecimalParsingHelper_Ignores_Decimal_Comma_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => DecimalParsingHelper.ParseDecimalWithCultureFallback("1.5"));

        await Assert.That(result).IsEqualTo(1.5m);
    }

    [Test]
    public async Task String_Array_To_Double_Array_Ignores_Decimal_Comma_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => (double[]?)CastHelper.Cast(typeof(double[]), new[] { "1.5", "2.25" }));

        await Assert.That(result).IsEquivalentTo(new[] { 1.5d, 2.25d });
    }

    [Test]
    public async Task String_Array_To_DateTime_Array_Ignores_Day_First_Culture()
    {
        // Reflection mode binds a non-trailing array parameter through Cast; generated code goes
        // through ToTrailingArray. Both read month first, as the invariant culture does.
        var culture = DayFirstCulture();
        var reflected = WithCulture(culture, () => (DateTime[]?)CastHelper.Cast(typeof(DateTime[]), new[] { "01/02/2026" }));
        var generated = WithCulture(culture, () => CastHelper.ToTrailingArray<DateTime>(new[] { "01/02/2026" }));

        await Assert.That(reflected).IsEquivalentTo(new[] { new DateTime(2026, 1, 2) });
        await Assert.That(generated).IsEquivalentTo(new[] { new DateTime(2026, 1, 2) });
    }

    // Built from the invariant culture so the test also runs with invariant globalization.
    private static CultureInfo DecimalCommaCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = ".";
        // NumberStyles.Any also accepts currency separators when parsing decimal arguments.
        culture.NumberFormat.CurrencyDecimalSeparator = ",";
        culture.NumberFormat.CurrencyGroupSeparator = ".";
        return culture;
    }

    private static CultureInfo DayFirstCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        return culture;
    }

    private static T WithCulture<T>(CultureInfo culture, Func<T> action)
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
