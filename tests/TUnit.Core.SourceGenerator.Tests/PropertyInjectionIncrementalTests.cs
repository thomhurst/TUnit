using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

public class PropertyInjectionIncrementalTests
{
    private const string Source = """
        using TUnit.Core;
        public class Fixture { }
        public class Tests
        {
            [ClassDataSource<Fixture>]
            public Fixture Value { get; set; }
        }
        """;

    [Test]
    public async Task ClosedGenericWithPublicForwardersCompilesWhenOnlyTheAttributeClosesTheType()
    {
        const string source = """
            using TUnit.Core;
            public class Dependency { }
            public class Base<T>
            {
                [ClassDataSource<Dependency>] public Dependency Child { get; protected set; }
                [ClassDataSource<Dependency>] public Dependency Other { protected get; set; }
            }
            public class Derived<T> : Base<T>
            {
                public new Dependency Child { [System.Obsolete("Read the annotated getter", true)] get => base.Child ?? new Dependency(); set => base.Child = value; }
                public new Dependency Other { [System.Obsolete("Read the protected getter", true)] get => base.Other ?? new Dependency(); set => base.Other = value; }
            }
            public class Fixture
            {
                [ClassDataSource<Derived<int>>] public Derived<int> Value { get; set; }
            }
            """;
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(driver.GetRunResult().GeneratedTrees.Any(tree => tree.FilePath.EndsWith("Derived_int__Generic_PropertyInjection.g.cs", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AddingAndRemovingReferenceRefreshesCompilationTypes()
    {
        var withoutCore = ReferencesHelper.References
            .Where(reference => !string.Equals(Path.GetFileName(reference.FilePath), "TUnit.Core.dll", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var compilation = CreateCompilation().WithReferences(withoutCore);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());

        driver = driver.RunGenerators(compilation);
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();

        compilation = compilation.WithReferences(ReferencesHelper.References);
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        driver = driver.RunGenerators(compilation);
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Value\"");

        driver = driver.RunGenerators(compilation.WithReferences(withoutCore));
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();
        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    [Test]
    public async Task PropertyEditUpdatesReusedDriver()
    {
        var compilation = CreateCompilation();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGenerators(compilation);
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Value\"");

        var originalTree = compilation.SyntaxTrees.Single();
        compilation = compilation.ReplaceSyntaxTree(originalTree,
            CSharpSyntaxTree.ParseText(Source.Replace("Value", "Renamed")));
        driver = driver.RunGenerators(compilation);

        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Renamed\"");
        await Assert.That(GetSource(driver)).DoesNotContain("PropertyName = \"Value\"");
        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    private static string GetSource(GeneratorDriver driver) =>
        string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));

    [Test]
    public async Task AddingAndRemovingAttributeUpdatesReusedDriver()
    {
        var plainSource = Source.Replace("[ClassDataSource<Fixture>]", "");
        var compilation = CreateCompilation().RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(plainSource));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PropertyInjectionSourceGenerator());
        driver = driver.RunGenerators(compilation);
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();

        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(Source));
        driver = driver.RunGenerators(compilation);
        await Assert.That(GetSource(driver)).Contains("PropertyName = \"Value\"");

        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), CSharpSyntaxTree.ParseText(plainSource));
        driver = driver.RunGenerators(compilation);
        await Assert.That(driver.GetRunResult().GeneratedTrees).IsEmpty();
        await Assert.That(driver.GetRunResult().Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    private static CSharpCompilation CreateCompilation() => CSharpCompilation.Create(
        "PropertyInjectionEdits",
        [CSharpSyntaxTree.ParseText(Source)],
        ReferencesHelper.References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
}

