namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7481 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7481",
        "RepeatedTupleTypeParameterTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            // Both tuple rows infer long for the repeated T, whatever their element order (#7481)
            await Assert.That(generated).Contains("Test<long>");
            await Assert.That(generated).DoesNotContain("Test<int>");
        });
}
