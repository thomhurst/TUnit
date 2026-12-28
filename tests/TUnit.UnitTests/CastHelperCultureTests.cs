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
    public async Task Comma_In_Numeric_String_Is_A_Group_Separator_In_Every_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => CastHelper.Cast(typeof(double), "1,5"));

        await Assert.That(result).IsEqualTo(15d);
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
        var culture = DecimalCommaCulture();
        var fraction = WithCulture(culture, () => CastHelper.Cast(typeof(decimal), "1.5"));
        var exponent = WithCulture(culture, () => CastHelper.Cast(typeof(decimal), "1e2"));
        var nullableExponent = WithCulture(culture, () => CastHelper.Cast(typeof(decimal?), "1e2"));

        await Assert.That(fraction).IsEqualTo(1.5m);
        await Assert.That(exponent).IsEqualTo(100m);
        await Assert.That(nullableExponent).IsEqualTo(100m);
    }

    [Test]
    public async Task DecimalParsingHelper_Ignores_Decimal_Comma_Culture()
    {
        var culture = DecimalCommaCulture();
        var fraction = WithCulture(culture, () => DecimalParsingHelper.ParseDecimalWithCultureFallback("1.5"));
        var exponent = WithCulture(culture, () => DecimalParsingHelper.ParseDecimalWithCultureFallback("1e2"));

        await Assert.That(fraction).IsEqualTo(1.5m);
        await Assert.That(exponent).IsEqualTo(100m);
    }

    [Test]
    public async Task String_Array_To_Double_Array_Ignores_Decimal_Comma_Culture()
    {
        var result = WithCulture(DecimalCommaCulture(), () => (double[]?)CastHelper.Cast(typeof(double[]), new[] { "1.5", "2.25" }));

        await Assert.That(result).IsEquivalentTo(new[] { 1.5d, 2.25d });
    }

    [Test]
    public async Task String_Array_To_Decimal_Array_Ignores_Decimal_Comma_Culture()
    {
        var culture = DecimalCommaCulture();
        var reflected = WithCulture(culture, () => (decimal[]?)CastHelper.Cast(typeof(decimal[]), new[] { "1.5", "1e2" }));
        var generated = WithCulture(culture, () => CastHelper.ToTrailingArray<decimal>(new[] { "1.5", "1e2" }));
        var single = WithCulture(culture, () => (decimal[]?)CastHelper.Cast(typeof(decimal[]), "1e2"));

        await Assert.That(reflected).IsEquivalentTo(new[] { 1.5m, 100m });
        await Assert.That(generated).IsEquivalentTo(new[] { 1.5m, 100m });
        await Assert.That(single).IsEquivalentTo(new[] { 100m });
    }

    [Test]
    public async Task Generic_Class_Row_Partition_Matches_Decimal_Strings_With_Invariant_Culture()
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(decimal))
            {
                Name = "value",
                TypeInfo = new ConcreteType(typeof(decimal)),
                CachedIsOptional = false,
                CachedIsParams = false
            }
        ];

        var culture = DecimalCommaCulture();
        var matchesFraction = WithCulture(culture, () => GenericClassRowPartition.MatchesConstructorRow(["1.5"], parameters, []));
        var matchesExponent = WithCulture(culture, () => GenericClassRowPartition.MatchesConstructorRow(["1e2"], parameters, []));
        var matchesInvalid = WithCulture(culture, () => GenericClassRowPartition.MatchesConstructorRow(["not-a-decimal"], parameters, []));

        await Assert.That(matchesFraction).IsTrue();
        await Assert.That(matchesExponent).IsTrue();
        await Assert.That(matchesInvalid).IsFalse();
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
