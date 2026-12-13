namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7178 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7178",
        "ObjectTypedCollectionSourceTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            await Assert.That(generated).Contains("DataSourceFactories.FromRuntimeValue(dataGeneratorMetadata, static () => global::TUnit.TestProject.Bugs._7178.ObjectTypedCollectionSourceTests.PropertyRows)");
            await Assert.That(generated).Contains("DataSourceFactories.FromRuntimeValue(dataGeneratorMetadata, static () => global::TUnit.TestProject.Bugs._7178.ObjectTypedCollectionSourceTests.MethodRows())");
            await Assert.That(generated).DoesNotContain("DataSourceFactories.FromValue(");
        });
}
