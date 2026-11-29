namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7365 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7365",
        "ClassRowConstructorSelectionTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            // Each row infers its class through the constructor it fits (#7365)
            await Assert.That(generated).Contains("RowsChooseTheirOwnConstructor<int[]>");
            await Assert.That(generated).Contains("RowsChooseTheirOwnConstructor<int>");
            // With several public constructors and no [TestConstructor], the factory picks one per row
            await Assert.That(generated).Contains("global::TUnit.Core.Helpers.ConstructorSelector.Fits(args");
        });
}
