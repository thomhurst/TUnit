using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.CodeGenerators;

namespace TUnit.Core.SourceGenerator.Tests;

internal class StaticPropertyFallbackTests
{
    [Test]
    public async Task Direct_Data_Source_Does_Not_Register_An_Empty_Initializer()
    {
        const string source = """
            public class Fixture
            {
                [DirectSource]
                public static string Shared { get; set; }
            }

            public class DirectSourceAttribute : System.Attribute, TUnit.Core.IDataSourceAttribute
            {
                public bool SkipIfEmpty { get; set; }
                public bool DeferEnumeration { get; set; }
                public System.Collections.Generic.IAsyncEnumerable<System.Func<System.Threading.Tasks.Task<object[]>>>
                    GetDataRowsAsync(TUnit.Core.DataGeneratorMetadata metadata) => throw new System.NotImplementedException();
            }
            """;
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create("StaticPropertyFallback",
            [CSharpSyntaxTree.ParseText(source, parseOptions)], ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new StaticPropertyInitializationGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray()).IsEmpty();
        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(driver.GetRunResult().Results[0].Exception).IsNull();
        await Assert.That(driver.GetRunResult().Results[0].GeneratedSources).IsEmpty();
    }
}
