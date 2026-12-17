extern alias analysis;

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using analysis::TUnit.ImpactAnalysis;
using ImpactProject = analysis::TUnit.ImpactAnalysis.ProjectInfo;
using RoslynProject = Microsoft.CodeAnalysis.ProjectInfo;

namespace TUnit.UnitTests;

/// <summary>How the analysis judges what a source generator of a project produced, and what an analyzer of the repository is.</summary>
public class ImpactGeneratorTests
{
    // Writes the same file whatever the sources are.
    private sealed class Constant : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) => context.RegisterPostInitializationOutput(output =>
            output.AddSource("Registration.g.cs", "public static class Registration { public static void All() { } }"));
    }

    // Writes one member for each class in the sources.
    private sealed class PerClass : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var names = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
                (syntax, _) => ((Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax)syntax.Node).Identifier.ValueText).Collect();
            context.RegisterSourceOutput(names, (output, classes) => output.AddSource("Classes.g.cs",
                "public static class Classes { " + string.Concat(classes.Order(StringComparer.Ordinal).Select(name => $"public const string {name}Name = \"{name}\"; ")) + "}"));
        }
    }

    // Roslyn keeps the state of a generator by its instance, so hand out the same ones each time.
    private sealed class Generators(params IIncrementalGenerator[] generators) : AnalyzerReference
    {
        private readonly ImmutableArray<ISourceGenerator> _generators = [.. generators.Select(GeneratorExtensions.AsSourceGenerator)];

        public override string? FullPath => null;
        public override object Id => this;
        public override string Display => nameof(Generators);
        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzersForAllLanguages() => [];
        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzers(string language) => [];
        public override ImmutableArray<ISourceGenerator> GetGeneratorsForAllLanguages() => _generators;
        public override ImmutableArray<ISourceGenerator> GetGenerators(string language) => GetGeneratorsForAllLanguages();
    }

    private const string Code = "public class Item { public int A = 1; } public class Report { public string Title() => \"a\"; }";

    private static async Task<string[]> Changed(string before, string after)
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.GetFullPath("Generated/Code.cs");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: ImpactReachabilityTests.References, analyzerReferences: [new Generators(new Constant(), new PerClass())]));
        var document = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Code.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(after), VersionStamp.Default)), filePath: path));
        var current = document.Project;
        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in await current.GetSourceGeneratedDocumentsAsync())
        {
            generated.Add((await file.GetSyntaxTreeAsync())!.FilePath);
        }

        var old = WorkspaceAnalysis.Before(current.Solution, new Dictionary<string, string?> { ["Generated/Code.cs"] = before }, []);
        var changed = await WorkspaceAnalysis.ChangedGeneratedAsync(new SourceImpact(), current, old, generated, default);
        return changed.Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray();
    }

    [Test]
    public async Task Only_Output_That_Differs_From_The_Merge_Base_Counts_As_Changed()
    {
        // The generators see the edit, but write the same files.
        await Assert.That(await Changed(Code, Code.Replace("= 1", "= 2"))).IsEmpty();
        await Assert.That(await Changed(Code, Code.Replace("\"a\"", "\"b\""))).IsEmpty();
        // A new class changes the output of one of them.
        await Assert.That(await Changed(Code, Code + " public class Added { }")).IsEquivalentTo(["Classes.g.cs"]);
    }

    [Test]
    public async Task Without_A_Merge_Base_Every_Generated_File_Counts_As_Changed()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Fixture", LanguageNames.CSharp);
        var candidates = new HashSet<string> { "obj/Generator/Registry.g.cs" };
        await Assert.That(await WorkspaceAnalysis.ChangedGeneratedAsync(new SourceImpact(), project, null, candidates, default)).IsEquivalentTo(candidates);
    }

    [Test]
    public async Task A_Deleted_File_Without_A_Project_Leaves_No_Merge_Base()
    {
        using var workspace = new AdhocWorkspace();
        workspace.AddProject("Fixture", LanguageNames.CSharp);
        await Assert.That(WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?> { ["Gone.cs"] = "class Gone { }" }, [])).IsNull();
        // An added file only leaves the merge base.
        await Assert.That(WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?> { ["Added.cs"] = null }, [])).IsNotNull();
    }

    [Test]
    public async Task An_Analyzer_Of_The_Repository_Is_Keyed_By_What_It_Is_Built_From()
    {
        var root = Directory.CreateTempSubdirectory("impact-analyzer-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tools/Rules/bin"));
            Directory.CreateDirectory(Path.Combine(root, "tools/Rules/obj"));
            Directory.CreateDirectory(Path.Combine(root, "tools/Shared"));
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/Rules.csproj"), "<Project />");
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/Rule.cs"), "class Rule { }");
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Shared/Shared.cs"), "class Shared { }");
            var output = Path.Combine(root, "tools/Rules/bin/Rules.dll");
            var shared = new ImpactProject("tools/Shared/Shared.csproj") { Inputs = { "tools/Shared/Shared.cs" } };
            var rules = new ImpactProject("tools/Rules/Rules.csproj")
            {
                Inputs = { "tools/Rules/Rules.csproj", "tools/Rules/Rule.cs", "../sdk/Sdk.props" },
                References = { "tools/Shared/Shared.csproj" },
                Outputs = { output }
            };
            var projects = new[] { rules, shared }.ToDictionary(p => p.Path);

            await Assert.That(WorkspaceAnalysis.Builder(output, projects.Values, root)).IsSameReferenceAs(rules);
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "tools/Rules/obj/Rules.dll"), projects.Values, root)).IsSameReferenceAs(rules);
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "packages/Rules.dll"), projects.Values, root)).IsNull();

            var stamp = WorkspaceAnalysis.SourceStamp(rules, projects, root);
            // A build that only writes a new version into the analyzer, or touches a file, changes nothing.
            await File.WriteAllTextAsync(output, "built");
            File.SetLastWriteTimeUtc(Path.Combine(root, "tools/Rules/Rule.cs"), DateTime.UtcNow.AddMinutes(1));
            await Assert.That(WorkspaceAnalysis.SourceStamp(rules, projects, root)).IsEqualTo(stamp);
            // The sources of the analyzer and of the projects it references do.
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Shared/Shared.cs"), "class Shared { int a; }");
            await Assert.That(WorkspaceAnalysis.SourceStamp(rules, projects, root)).IsNotEqualTo(stamp);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
