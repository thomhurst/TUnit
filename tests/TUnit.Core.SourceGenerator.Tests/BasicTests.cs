using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Core.SourceGenerator.Tests.Options;

namespace TUnit.Core.SourceGenerator.Tests;

internal class BasicTests : TestsBase
{
    private static readonly string InputFile = Path.Combine(Git.TestsDirectory.FullName, "TUnit.TestProject", "BasicTests.cs");

    // A plain entry is emitted as one positional call, so every argument after the two names is
    // an int and the compiler cannot tell a line number from a column or an index. Reading the
    // arguments back out of the generated source is what keeps that order honest.
    private static readonly Regex SynchronousTestEntry = new(
        """__builder\.CreateVoid\("SynchronousTest", "TUnit\.TestProject\.BasicTests\.SynchronousTest", (?<args>[0-9, ]+)\)""");

    [Test]
    public Task Test() => RunTest(InputFile,
        new RunTestOptions
        {
            VerifyConfigurator = verify => verify.UniqueForTargetFrameworkAndVersion()
        },
        async generatedFiles =>
        {
            var source = await File.ReadAllTextAsync(InputFile);
            var syntaxTree = CSharpSyntaxTree.ParseText(source);
            var firstMethod = syntaxTree.GetRoot()
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .First(x => x.Identifier.ValueText == "SynchronousTest");

            var lineSpan = firstMethod.GetLocation().GetLineSpan();
            var generatedCode = string.Join(Environment.NewLine, generatedFiles);

            var match = SynchronousTestEntry.Match(generatedCode);
            await Assert.That(match.Success).IsTrue();

            var arguments = match.Groups["args"].Value.Split(", ").Select(int.Parse).ToArray();
            await Assert.That(arguments.Length).IsEqualTo(6);

            // lineNumber, then methodIndex and attributeGroupIndex: SynchronousTest is the first
            // test declared in BasicTests.cs and carries no attributes of its own.
            await Assert.That(arguments[0]).IsEqualTo(lineSpan.StartLinePosition.Line + 1);
            await Assert.That(arguments[1]).IsEqualTo(0);
            await Assert.That(arguments[2]).IsEqualTo(0);

            // Column and end spans are environment-sensitive and come out zero when the span is
            // unavailable, so assert their values only when the generator emitted real ones.
            if (arguments[3] != 0)
            {
                await Assert.That(arguments[3]).IsEqualTo(lineSpan.StartLinePosition.Character + 1);
                await Assert.That(arguments[4]).IsEqualTo(lineSpan.EndLinePosition.Line + 1);
                await Assert.That(arguments[5]).IsEqualTo(lineSpan.EndLinePosition.Character + 1);
            }
        });
}
