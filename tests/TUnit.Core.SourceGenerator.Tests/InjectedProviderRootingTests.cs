using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

public class InjectedProviderRootingTests
{
    [Test]
    public async Task NonTestFixturesKeepInheritedProvidersAcrossClassMethodAndCustomSources()
    {
        const string source = """
            using TUnit.Core;
            public class Base
            {
                [MethodDataSource(nameof(Rows))] public int Value { get; set; }
                public static int Rows => 1;
            }
            public class StaticFixture : Base { private new static int Rows() => 2; }
            public class Explicit : Base { private new static int Rows() => 3; }
            public class Inferred : Base { private new static int Rows() => 4; }
            public class FromMethod : Base { private new static int Rows() => 5; }
            public class FromExternal : Base { private new static int Rows() => 6; }
            public class FromInstance : Base { private new static int Rows() => 7; }
            public class FromContainer : Base { private new static int Rows() => 8; }
            public class ResolveAttribute : DependencyInjectionDataSourceAttribute<object>
            {
                public override object CreateScope(DataGeneratorMetadata metadata) => new();
                public override object Create(object scope, System.Type type) => new FromContainer();
            }
            public class Sources
            {
                public static FromExternal GetExternal() => new();
            }
            public class Container
            {
                [ClassDataSource<StaticFixture>] public static StaticFixture First { get; set; }
                [ClassDataSource(typeof(Explicit))] public Base Second { get; set; }
                [ClassDataSource] public Inferred Third { get; set; }
                [Resolve] public FromContainer Injected { get; set; }
                public static FromMethod GetFixture() => new();
                public FromInstance GetInstance() => new();
                [Test, MethodDataSource(nameof(GetFixture))] public void TestMethod(FromMethod value) { }
                [Test, MethodDataSource<Sources>(nameof(Sources.GetExternal))] public void TestExternal(FromExternal value) { }
                [Test, InstanceMethodDataSource(nameof(GetInstance))] public void TestInstance(FromInstance value) { }
            }
            """;
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TestMetadataGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(tree => tree.ToString()));
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"StaticFixture\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Explicit\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"Inferred\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromMethod\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromExternal\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromInstance\", \"Consumer\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Rows\", \"FromContainer\", \"Consumer\")");
        await Assert.That(generated).Contains("static TUnit_PropertyRegistration()");
    }
}
