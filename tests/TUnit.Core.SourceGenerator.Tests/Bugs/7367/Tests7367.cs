namespace TUnit.Core.SourceGenerator.Tests;

internal class Tests7367 : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(
        Git.TestsDirectory.FullName,
        "TUnit.TestProject",
        "Bugs",
        "_7367",
        "TupleConstructorRowTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join("\n", generatedFiles);
            // The tuple row infers the class from the sole tuple constructor parameter (#7367)
            await Assert.That(generated).Contains("GenericSingleTuple<int>");
        });
}
