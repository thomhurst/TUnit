using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.CodeGenerators;

namespace TUnit.Core.SourceGenerator.Tests;

internal class StaticPropertyMethodDataSourceTests
{
    [Test]
    [Arguments("[TUnit.Core.MethodDataSource(nameof(Source))]", "global::Tests.Source")]
    [Arguments("[TUnit.Core.MethodDataSource(typeof(Other), nameof(Other.Source))]", "global::Other.Source")]
    [Arguments("[TUnit.Core.MethodDataSource<Other>(nameof(Other.Source))]", "global::Other.Source")]
    [Arguments("[TUnit.Core.MethodDataSource(nameof(Method))]", "global::Tests.Method()")]
    public async Task Source_is_invoked_only_when_it_is_a_method(string attribute, string expected)
    {
        var source = $$"""
            public class Tests
            {
                {{attribute}}
                public static string? Value { get; set; }

                public static string Source => "property";

                public static string Method() => "method";
            }

            public class Other
            {
                public static string Source => "other";
            }
            """;
        var generated = await GenerateSource(source);
        await Assert.That(generated).Contains($"var data = {expected};");
    }

    [Test]
    public async Task Method_hidden_by_a_derived_property_is_called_through_its_declaring_type()
    {
        var source = """
            public class Base
            {
                public static string Source() => "base method";
            }

            public class Tests : Base
            {
                [TUnit.Core.MethodDataSource(nameof(Source))]
                public static string? Value { get; set; }

                public new static string Source => "derived property";
            }
            """;
        var generated = await GenerateSource(source);
        await Assert.That(generated).Contains("var data = global::Base.Source();");
    }

    private static async Task<string> GenerateSource(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create("StaticPropertyMethodDataSource",
            [CSharpSyntaxTree.ParseText(source, parseOptions)], ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new StaticPropertyInitializationGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(driver.GetRunResult().Results[0].Exception).IsNull();

        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty()
            .Because(string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

        return driver.GetRunResult().Results[0].GeneratedSources.Single().SourceText.ToString();
    }
}
