namespace TUnit.UnitTests;

public class StaticPropertyConversionTests
{
    [Arguments("arguments")]
    public static Value? FromArguments { get; set; }

    [StringSource]
    public static Value? FromGenerator { get; set; }

    [DirectValueSource("direct")]
    public static Value? FromRuntimeSource { get; set; }

    [Arguments(42)]
    public static long Widened { get; set; }

    [Arguments(42)]
    public static long? NullableWidened { get; set; }

    [Test]
    public async Task Static_Values_Use_Implicit_Conversions()
    {
        await Assert.That(FromArguments!.Text).IsEqualTo("arguments");
        await Assert.That(FromGenerator!.Text).IsEqualTo("generator");
        await Assert.That(FromRuntimeSource!.Text).IsEqualTo("direct");
        await Assert.That(Widened).IsEqualTo(42L);
        await Assert.That(NullableWidened).IsEqualTo(42L);
    }

    public sealed class Value(string text)
    {
        public string Text { get; } = text;
        public static implicit operator Value(string text) => new(text);
    }

    public sealed class StringSourceAttribute : UntypedDataSourceGeneratorAttribute
    {
        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => ["generator"];
        }
    }
}
