using TUnit.Core.Converters;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs.RegisteredArrayConverter;

/// <summary>
/// A converter registered for a whole array (string[] to HexByte[]) must be used for a non-trailing
/// array parameter, before element-by-element conversion. No string-to-HexByte converter exists,
/// so element-wise conversion of the row's string[] would fail.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class RegisteredArrayConverterTests
{
    [Before(TestDiscovery)]
    public static void RegisterConverter()
        => AotConverterRegistry.Register<string[], HexByte[]>(
            values => values.Select(value => new HexByte(Convert.ToByte(value, 16))).ToArray());

    public static IEnumerable<object[]> Rows()
    {
        yield return [new[] { "ff", "10" }, 2];
    }

    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task Registered_Whole_Array_Converter_Is_Used(HexByte[] values, int count)
    {
        await Assert.That(values.Length).IsEqualTo(count);
        await Assert.That(values[0].Value).IsEqualTo((byte)0xff);
        await Assert.That(values[1].Value).IsEqualTo((byte)0x10);
    }

    public readonly record struct HexByte(byte Value);
}
