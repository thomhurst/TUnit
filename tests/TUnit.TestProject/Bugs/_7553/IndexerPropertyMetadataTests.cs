using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7553;

[EngineTest(ExpectedResult.Pass)]
public class IndexerPropertyMetadataTests
{
    public string Value => "value";
    public static int StaticValue => 42;
    public string this[int index] => index.ToString();

    [Test]
    public async Task IndexersAreExcludedFromPropertyMetadata()
    {
        var metadata = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Class;
        await Assert.That(metadata.Properties.Select(p => p.Name)).IsEquivalentTo([nameof(Value), nameof(StaticValue)]);
        await Assert.That(metadata.Properties.Single(p => p.Name == nameof(Value)).Getter(this)).IsEqualTo("value");
        await Assert.That(metadata.Properties.Single(p => p.Name == nameof(StaticValue)).Getter(null)).IsEqualTo(42);
    }
}

[EngineTest(ExpectedResult.Pass)]
[Arguments("generic")]
public class GenericIndexerPropertyMetadataTests<T>(T value)
{
    public T Value => value;
    public T this[string key] => value;

    [Test]
    public async Task IndexersAreExcludedFromGenericPropertyMetadata()
    {
        var metadata = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Class;
        await Assert.That(metadata.Properties.Select(p => p.Name)).IsEquivalentTo([nameof(Value)]);
        await Assert.That(metadata.Properties.Single().Getter(this)).IsEqualTo(value);
    }
}
