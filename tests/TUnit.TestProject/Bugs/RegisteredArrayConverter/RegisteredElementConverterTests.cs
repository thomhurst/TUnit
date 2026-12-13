using TUnit.Core.Converters;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs.RegisteredArrayConverter;

/// <summary>
/// A converter registered for the element type (string to HexWord) must be used for each element of a
/// non-trailing array parameter in both source-generated and reflection modes.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class RegisteredElementConverterTests
{
    [Before(TestDiscovery)]
    public static void RegisterConverter()
        => AotConverterRegistry.Register<string, HexWord>(value => new HexWord(Convert.ToInt32(value, 16)));

    public static IEnumerable<object[]> Rows()
    {
        yield return [new[] { "ff", "10" }, 2];
    }

    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task Registered_Element_Converter_Is_Used(HexWord[] values, int count)
    {
        await Assert.That(values.Length).IsEqualTo(count);
        await Assert.That(values[0].Value).IsEqualTo(0xff);
        await Assert.That(values[1].Value).IsEqualTo(0x10);
    }

    public readonly record struct HexWord(int Value);
}
