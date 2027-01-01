using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

/// <summary>
/// Which entries are written as a positional <c>CreateData</c> call and which keep the named
/// <c>Create</c> form. The generated code is compiled, which the snapshot harness does not do.
/// </summary>
internal class DataEntryTests
{
    private const string Source =
        """"
        using System.Threading.Tasks;
        using TUnit.Core;

        namespace MyTests;

        public class Tests
        {
            public static int Number() => 1;

            [Test, Arguments(1), Arguments(2)] public void Data_Arguments(int value) { }
            [Test, MethodDataSource(nameof(Number))] public Task Data_Method(int value) => Task.CompletedTask;
            [Test, Arguments(1)] public ValueTask Data_ValueTask(int value) => default;
            [Test] public Task<int> Data_ReturnTypeOnly() => Task.FromResult(1);
            [Test, Arguments("""
                first
                  second
                """)] public void Data_MultiLine(string value) { }

            [Test, Arguments(1), Category("A")] public void Named_Category(int value) { }
            [Test, Arguments(1), Property("A", "B")] public void Named_Property(int value) { }
            [Test, Arguments(1), Repeat(2)] public void Named_Repeat(int value) { }
            [Test, Arguments(1), DependsOn(nameof(Data_Method))] public void Named_DependsOn(int value) { }
            [Test, Arguments(1)] internal void Named_NonPublic(int value) { }
            [Test, MethodDataSource("")] public void Named_InvalidSource(int value) { }
            [Test, Arguments(1), MethodDataSource("")] public void Named_InvalidLastSource(int value) { }
        }
        """";

    [Test]
    public async Task Only_Entries_Without_Other_Ingredients_Use_CreateData()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "DataEntries",
            [CSharpSyntaxTree.ParseText(Source, parseOptions)],
            ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver
            .Create([new TestMetadataGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        await Assert.That(generatorDiagnostics).IsEmpty();
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty().Because(string.Join("\n", errors.Select(e => e.ToString())));

        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));

        await Assert.That(Count(generated, "__builder.CreateData(\"Data_")).IsEqualTo(5);
        await Assert.That(Count(generated, "__builder.CreateData(")).IsEqualTo(5);
        await Assert.That(Count(generated, "methodName: \"Named_")).IsEqualTo(7);
        await Assert.That(Count(generated, "__builder.Create(")).IsEqualTo(7);
        await Assert.That(Count(generated, "// CreateData takes, in order:")).IsEqualTo(1);

        // A raw string literal must keep its own indentation, or its value changes.
        await Assert.That(generated.Replace("\r\n", "\n")).Contains("\"\"\"\n        first\n          second\n        \"\"\"");
    }

    private static int Count(string text, string value) => text.Split([value], StringSplitOptions.None).Length - 1;
}
