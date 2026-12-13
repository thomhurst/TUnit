namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7366 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7366",
        "RepeatedTypeParameterTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            // A repeated bare T takes the type the other values convert to, whatever their order (#7366)
            await Assert.That(generated).Contains("RepeatedBareTypeParameter<long>");
            await Assert.That(generated).DoesNotContain("RepeatedBareTypeParameter<int>");
            await Assert.That(generated).Contains("ArrayFixesRepeatedTypeParameter<int>");
        });
}
