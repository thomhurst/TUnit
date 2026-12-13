namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7430 : TestsBase
{
    [Test]
    public Task Test() => HooksGenerator.RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7430",
        "OpenGenericInstanceHookTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            await Assert.That(generated).DoesNotContain(".GetType().GetMethod(");
            await Assert.That(generated).DoesNotContain("instanceType.GetMethod(");
            await Assert.That(generated).Contains("typeof(global::TUnit.TestProject.Bugs._7430.GenericHookBase<>).GetMethod(\"Setup\"");
        });
}
