namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7785 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7785",
        "OverriddenMethodAttributeTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            await Assert.That(generated).Contains("new global::TUnit.Core.CategoryAttribute(\"FromBase\")");
            await Assert.That(generated).Contains("new global::TUnit.Core.CategoryAttribute(\"FromGrandBase\")");
            await Assert.That(generated).DoesNotContain("new global::TUnit.TestProject.Bugs._7785.NotInheritedMarkerAttribute()");
            await Assert.That(generated).Contains("new global::TUnit.TestProject.Bugs._7785.DerivedNotInheritedMarkerAttribute()");
        });
}
