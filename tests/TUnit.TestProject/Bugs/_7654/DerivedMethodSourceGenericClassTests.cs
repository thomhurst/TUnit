using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7654;

// A custom attribute derived from MethodDataSourceAttribute on a generic test class reads its rows
// from the closed class each instantiation infers, in both modes.

public sealed class RowsAttribute(string name) : MethodDataSourceAttribute(name);

[EngineTest(ExpectedResult.Pass)]
public class DerivedMethodSourceGenericClassTests<T>
{
    public static IEnumerable<int> IntValues() => [42];

    public static IEnumerable<string> StringValues() => ["row"];

    [Test]
    [Rows(nameof(IntValues))]
    [Rows(nameof(StringValues))]
    public async Task Test(T value)
    {
        await Assert.That(TestContext.Current!.Metadata.TestDetails.GetAllAttributes().OfType<RowsAttribute>()).IsNotEmpty();

        if (typeof(T) == typeof(int))
        {
            await Assert.That(value).IsEqualTo((T)(object)42);
        }
        else
        {
            await Assert.That(typeof(T)).IsEqualTo(typeof(string));
            await Assert.That(value).IsEqualTo((T)(object)"row");
        }
    }
}
