namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7445 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7445",
        "NullCollectionTests.cs"),
        async generatedFiles =>
        {
            // An [Arguments] row and an own-class member inferring the same class types share one instantiation
            var generated = string.Join("\n", generatedFiles);
            await Assert.That(generated.Split("fullyQualifiedName: \"TUnit.TestProject.Bugs._7445.SyncNullCollection<string>.Seed_Is_The_Only_Row\"").Length - 1).IsEqualTo(1);
        });
}
