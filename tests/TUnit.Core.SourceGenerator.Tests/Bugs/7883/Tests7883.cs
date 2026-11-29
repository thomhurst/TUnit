namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7883 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7883",
        "ConstructorSelectionReviewRound4Tests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            // Rows that select different constructors keep run-time dispatch, with the inferred-parameter mask
            await Assert.That(generated).Contains("new bool[] { true, true, false }");
        });
}
