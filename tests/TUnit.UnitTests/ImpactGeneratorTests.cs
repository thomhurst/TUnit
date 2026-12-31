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

    // Adds a field to Catalog only while a class named Item exists.
    private sealed class WhileItem : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var items = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Item" },
                (_, _) => true).Collect();
            context.RegisterSourceOutput(items, (output, found) =>
            {
                if (found.Length > 0)
                {
                    output.AddSource("Catalog.g.cs", "public partial class Catalog { public int ItemCount; }");
                }
            });
        }
    }

    // Writes Config, which has a base only while no class named Plain exists.
    private sealed class WithBase : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var plain = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Plain" },
                (_, _) => true).Collect();
            var item = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Item" },
                (_, _) => true).Collect();
            context.RegisterSourceOutput(plain.Combine(item), (output, found) =>
            {
                if (found.Right.Length > 0)
                {
                    output.AddSource("Config.g.cs", "public partial class Config" + (found.Left.Length > 0 ? "" : " : System.Attribute") + " { }");
                }
            });
        }
    }

    // Writes a file with an alias for each class whose name ends in Host. A class named Switched makes the alias stand for another type.
    private sealed class WithAlias : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var names = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
                (syntax, _) => ((Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax)syntax.Node).Identifier.ValueText).Collect();
            context.RegisterSourceOutput(names, (output, found) =>
            {
                var alias = "using Parent = System." + (found.Contains("Switched") ? "Exception" : "Attribute") + "; ";
                foreach (var name in found.Where(name => name.EndsWith("Host", StringComparison.Ordinal)))
                {
                    output.AddSource(name + ".g.cs", name switch
                    {
                        "GlobalHost" => "global " + alias,
                        "BaseHost" => alias + "public partial class BaseHost : Parent { }",
                        _ => alias + "public partial class " + name + " { }"
                    });
                }
            });
        }
    }

    // Writes the version of the assembly, which a class named Released raises.
    private sealed class Versioned : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var released = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Released" },
                (_, _) => true).Collect();
            context.RegisterSourceOutput(released, (output, found) => output.AddSource("Version.g.cs",
                $"[assembly: System.Reflection.AssemblyVersion(\"{(found.Length > 0 ? "2.0.0" : "1.0.0")}\")] public static class Anchor {{ }}"));
        }
    }

    // Writes top-level statements whose value depends on whether the class named Released declares members.
    private sealed class ModeEntry : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var released = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Released" },
                (syntax, _) => ((Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax)syntax.Node).Members.Count > 0).Collect();
            context.RegisterSourceOutput(released, (output, found) => output.AddSource("Entry.g.cs",
                $"System.Environment.SetEnvironmentVariable(\"MODE\", \"{(found.Any(members => members) ? "new" : "old")}\");"));
        }
    }

    // Passes its line to CallerLineNumber, which a class named Shifted moves down.
    private sealed class Lines : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var shifted = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Shifted" },
                (_, _) => true).Collect();
            var spaced = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Spaced" },
                (_, _) => true).Collect();
            context.RegisterSourceOutput(shifted.Combine(spaced), (output, found) => output.AddSource("Lines.g.cs", (found.Left.Length > 0 ? "\n" : "") +
                "public static class Lines { public static int Line([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line; public static int Here() => Line(); " +
                "public static string Echo(int value, [System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")] string text = \"\") => text; " +
                "public static string Sum() => Echo(" + (found.Right.Length > 0 ? "1 + 2" : "1+2") + "); }"));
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

    private static async Task<string[]> Changed(string before, string after) => (await Compare(before, after)).Changed;

    /// <param name="candidates">Whether to ask about the current output, or only look for output that the merge base alone has.</param>
    /// <param name="importsFirst">Whether to resolve the changed imports before the output or after it, or null to leave them out.</param>
    /// <param name="mergeBase">Whether there is a merge base to compare with.</param>
    private static async Task<(string[] Changed, SourceImpact Source)> Compare(string before, string after, bool candidates = true, bool? importsFirst = null,
        bool mergeBase = true)
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.GetFullPath("Generated/Code.cs");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: ImpactReachabilityTests.References, analyzerReferences: [new Generators(new Constant(), new PerClass(), new WhileItem(), new WithBase(), new WithAlias(), new Versioned(), new Lines())]));
        var document = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Code.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(after), VersionStamp.Default)), filePath: path));
        var current = document.Project;
        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in await current.GetSourceGeneratedDocumentsAsync())
        {
            generated.Add((await file.GetSyntaxTreeAsync())!.FilePath);
        }

        var old = mergeBase ? WorkspaceAnalysis.Before(current.Solution, new Dictionary<string, string?> { ["Generated/Code.cs"] = before }, []) : null;
        var source = new SourceImpact();
        if (importsFirst != null)
        {
            source.Read("Generated/Code.cs", before, after, true);
        }

        if (importsFirst == true)
        {
            await ResolveImports();
        }

        var changed = await WorkspaceAnalysis.ChangedGeneratedAsync(source, current, old, candidates ? generated : new HashSet<string>(), default);
        if (importsFirst == false)
        {
            await ResolveImports();
        }

        return (changed.Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray(), source);

        async Task ResolveImports() => source.ResolveImports("Generated/Code.cs", (await current.GetDocument(document.Id)!.GetSemanticModelAsync())!);
    }

    [Test]
    public async Task Only_Output_That_Differs_From_The_Merge_Base_Counts_As_Changed()
    {
        // The generators see the edit, but write the same files.
        await Assert.That(await Changed(Code, Code.Replace("= 1", "= 2"))).IsEmpty();
        await Assert.That(await Changed(Code, Code.Replace("\"a\"", "\"b\""))).IsEmpty();
        // A new class changes the output of one of them.
        await Assert.That(await Changed(Code, Code + " public class Added { }")).IsEquivalentTo(["Classes.g.cs"]);
        // A new version of the assembly is a change of the output too.
        await Assert.That(await Changed(Code, Code + " public class Released { }")).IsEquivalentTo(["Classes.g.cs", "Version.g.cs"]);
        // So is a call that moved to another line, whose CallerLineNumber changes, or text that only CallerArgumentExpression sees.
        await Assert.That(await Changed(Code, Code + " public class Shifted { }")).IsEquivalentTo(["Classes.g.cs", "Lines.g.cs"]);
        await Assert.That(await Changed(Code, Code + " public class Spaced { }")).IsEquivalentTo(["Classes.g.cs", "Lines.g.cs"]);
    }

    [Test]
    public async Task Output_That_Only_The_Merge_Base_Has_Marks_What_It_Declared()
    {
        var code = Code + " public partial class Catalog { }";
        // Removing Item leaves no current output to ask about, but the field that the generator wrote into Catalog is gone.
        var (changed, source) = await Compare(code, code.Replace("public class Item { public int A = 1; } ", ""), candidates: false);
        await Assert.That(changed).IsEmpty();
        await Assert.That(source.Touched.Types).Contains("Catalog");
        await Assert.That(source.Touched.Members.Any(member => member.Contains("ItemCount", StringComparison.Ordinal))).IsTrue();
        // A removed generated file without [ModuleInitializer] does not mark MayHaveDropped (#8190),
        // while still marking Initialized for the partial type it declared a field in.
        await Assert.That(source.Touched.MayHaveDropped).IsFalse();
        await Assert.That(source.Touched.Initialized).Contains("Catalog");
        // The output differs from the merge base, so selection works at the level of types, not of the members that changed.
        await Assert.That(source.Precise).IsFalse();
        await Assert.That(source.CanNarrow).IsTrue();
    }

    [Test]
    [Arguments("the output keeps its bases", Code, 0)]
    [Arguments("a generated type loses its base", Code + " public class Plain { }", 1)]
    [Arguments("a generated type with a base is gone", "public class Report { public string Title() => \"a\"; }", 1)]
    public async Task Generated_Output_That_Loses_A_Base_Keeps_The_Unknown_Base_Of_A_New_Type(string scenario, string after, int expected)
    {
        // The output of another project can come after the imports of the file.
        foreach (var importsFirst in new[] { false, true })
        {
            var (_, source) = await Compare(Code, "using System; public abstract class New : ICloneable { public abstract object Clone(); } " + after, importsFirst: importsFirst);
            await Assert.That(source.RemovedBases.Count()).IsEqualTo(expected).Because($"{scenario}, imports first: {importsFirst}");
        }
    }

    [Test]
    [Arguments("the alias of a base", "public partial class BaseHost { }", "public class Switched { }", 1)]
    [Arguments("a global alias", "public class GlobalHost { }", "public class Switched { }", 1)]
    [Arguments("the alias of a file without bases", "public partial class PlainHost { }", "public class Switched { }", 0)]
    [Arguments("a new file with an alias", "", "public partial class PlainHost { }", 0)]
    [Arguments("the same aliases", "public partial class BaseHost { } public class GlobalHost { }", "", 0)]
    public async Task A_Changed_Alias_In_Generated_Output_Can_Change_A_Base(string scenario, string before, string added, int expected)
    {
        foreach (var importsFirst in new[] { false, true })
        {
            var (_, source) = await Compare(before, "using System; public abstract class New : ICloneable { public abstract object Clone(); } " + before + " " + added,
                importsFirst: importsFirst);
            await Assert.That(source.RemovedBases.Count()).IsEqualTo(expected).Because($"{scenario}, imports first: {importsFirst}");
        }
    }

    [Test]
    [Arguments(true, 0)]
    [Arguments(false, 1)]
    public async Task Without_Current_Output_Only_A_Merge_Base_Shows_That_No_Base_Is_Gone(bool mergeBase, int expected)
    {
        foreach (var importsFirst in new[] { false, true })
        {
            var (_, source) = await Compare(Code, "using System; public abstract class New : ICloneable { public abstract object Clone(); } " + Code,
                candidates: false, importsFirst: importsFirst, mergeBase: mergeBase);
            await Assert.That(source.RemovedBases.Count()).IsEqualTo(expected).Because($"imports first: {importsFirst}");
        }
    }

    private sealed class WhileInitializer : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var items = context.SyntaxProvider.CreateSyntaxProvider((node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "Item" },
                (_, _) => true).Collect();
            context.RegisterSourceOutput(items, (output, found) =>
            {
                if (found.Length > 0)
                {
                    output.AddSource("Init.g.cs", "public static class GeneratedInit { [System.Runtime.CompilerServices.ModuleInitializer] public static void Run() { } }");
                }
            });
        }
    }

    [Test]
    public async Task Removed_Generated_ModuleInitializer_Marks_MayHaveDropped()
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.GetFullPath("Generated/Code.cs");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: ImpactReachabilityTests.References, analyzerReferences: [new Generators(new WhileInitializer())]));
        var document = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Code.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class Other { }"), VersionStamp.Default)), filePath: path));
        var current = document.Project;
        var old = WorkspaceAnalysis.Before(current.Solution, new Dictionary<string, string?> { ["Generated/Code.cs"] = Code }, []);
        var source = new SourceImpact();
        await WorkspaceAnalysis.ChangedGeneratedAsync(source, current, old, new HashSet<string>(), default);
        await Assert.That(source.Touched.MayHaveDropped).IsTrue();
    }

    [Test]
    public async Task Output_That_Only_The_Current_Version_Has_Records_What_It_Initializes()
    {
        // Adding Item makes a generator write a field with an initializer into Catalog, which existed already.
        var code = Code + " public partial class Catalog { }";
        var (changed, source) = await Compare(code.Replace("public class Item { public int A = 1; } ", ""), code);
        await Assert.That(changed).IsNotEmpty();
        await Assert.That(source.Touched.Initialized).Contains("Catalog");
    }

    [Test]
    public async Task Without_A_Merge_Base_Every_Generated_File_Counts_As_Changed()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Fixture", LanguageNames.CSharp);
        var candidates = new HashSet<string> { "obj/Generator/Registry.g.cs" };
        var source = new SourceImpact();
        await Assert.That(await WorkspaceAnalysis.ChangedGeneratedAsync(source, project, null, candidates, default)).IsEquivalentTo(candidates);
        // Nothing tells which registrations the output dropped.
        await Assert.That(source.Touched.MayHaveDropped).IsTrue();
    }

    [Test]
    public async Task A_Deleted_File_Without_A_Project_Leaves_No_Merge_Base()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Fixture", LanguageNames.CSharp);
        var added = Path.GetFullPath("Added.cs");
        workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Added.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("class Added { }"), VersionStamp.Default)), filePath: added));
        await Assert.That(WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?> { ["Gone.cs"] = "class Gone { }" }, [])).IsNull();
        // An added file only leaves the merge base.
        var before = WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?> { ["Added.cs"] = null }, []);
        await Assert.That(before).IsNotNull();
        await Assert.That(before!.GetDocumentIdsWithFilePath(added)).IsEmpty();
        await Assert.That(workspace.CurrentSolution.GetDocumentIdsWithFilePath(added)).IsNotEmpty();
    }

    [Test]
    public async Task A_Deleted_CSharp_File_Is_Restored_In_The_Role_Its_Project_Gave_It()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            filePath: Path.GetFullPath("Fixture/Fixture.csproj")));
        var info = new ImpactProject(Path.GetFullPath("Fixture/Fixture.csproj"))
        {
            Inputs = { "Fixture/Rules.cs", "Fixture/Code.cs", "Fixture/Both.cs" },
            AnalyzerInputs = { "Fixture/Rules.cs", "Fixture/Both.cs" },
            Sources = { "Fixture/Code.cs", "Fixture/Both.cs" }
        };
        var before = WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?>
        {
            ["Fixture/Rules.cs"] = "rule",
            ["Fixture/Code.cs"] = "class Code { }",
            ["Fixture/Both.cs"] = "class Both { }"
        }, [info]);
        await Assert.That(before).IsNotNull();
        var restored = before!.GetProject(project.Id)!;

        // A C# file that is only an AdditionalFiles input is restored for generators to read, not compiled.
        await Assert.That(restored.AdditionalDocuments.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Rules.cs", "Both.cs" });
        await Assert.That(restored.Documents.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Code.cs", "Both.cs" });
    }

    [Test]
    public async Task A_Deleted_CSharp_Named_Global_Config_Is_Restored_As_An_Analyzer_Config()
    {
        // A project can list a file under any name in GlobalAnalyzerConfigFiles; its options reach generators only as a config.
        using var workspace = new AdhocWorkspace();
        var projectPath = Path.GetFullPath("Fixture/Fixture.csproj");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            filePath: projectPath));
        var info = new ImpactProject(projectPath)
        {
            Inputs = { "Fixture/Rules.cs", "Fixture/Text.cs" },
            AnalyzerInputs = { "Fixture/Rules.cs", "Fixture/Text.cs" }
        };
        var before = WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?>
        {
            ["Fixture/Rules.cs"] = "is_global = true\nbuild_property.EmitRegistry = true",
            ["Fixture/Text.cs"] = "class Template { }"
        }, [info]);
        await Assert.That(before).IsNotNull();
        var restored = before!.GetProject(project.Id)!;
        await Assert.That(restored.AnalyzerConfigDocuments.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Rules.cs" });
        await Assert.That(restored.AdditionalDocuments.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Text.cs" });
        await Assert.That(restored.Documents).IsEmpty();
    }

    [Test]
    public async Task A_Deleted_Analyzer_Input_Is_Restored_In_The_Item_Roles_The_Evaluation_Recorded()
    {
        // An AdditionalFiles entry can hold config text; a generator reads it through AdditionalTextsProvider, so its contents
        // do not decide its role. A file listed both as AdditionalFiles and as a global config is restored as both.
        using var workspace = new AdhocWorkspace();
        var projectPath = Path.GetFullPath("Fixture/Fixture.csproj");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            filePath: projectPath));
        var current = new ImpactProject(projectPath);
        var previous = new ImpactProject(projectPath)
        {
            Inputs = { "Fixture/Text.cs", "Fixture/Options.txt", "Fixture/Both.cs", "Fixture/Plain.ini" },
            AnalyzerInputs = { "Fixture/Text.cs", "Fixture/Options.txt", "Fixture/Both.cs", "Fixture/Plain.ini" },
            AdditionalFiles = { "Fixture/Text.cs", "Fixture/Options.txt", "Fixture/Both.cs" },
            AnalyzerConfigs = { "Fixture/Both.cs", "Fixture/Plain.ini" }
        };
        GraphStore.MergeBaseline([current], [previous]);

        const string config = "is_global = true\nbuild_property.EmitRegistry = true";
        var before = WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?>
        {
            ["Fixture/Text.cs"] = config,
            ["Fixture/Options.txt"] = config,
            ["Fixture/Both.cs"] = config,
            // A global config listed under a name and with contents that do not say so.
            ["Fixture/Plain.ini"] = "build_property.EmitRegistry = true"
        }, [current]);
        await Assert.That(before).IsNotNull();
        var restored = before!.GetProject(project.Id)!;
        await Assert.That(restored.AdditionalDocuments.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Text.cs", "Options.txt", "Both.cs" });
        await Assert.That(restored.AnalyzerConfigDocuments.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Both.cs", "Plain.ini" });
        await Assert.That(restored.Documents).IsEmpty();
    }

    [Test]
    public async Task A_Deleted_File_That_Was_Compiled_And_An_Analyzer_Input_Is_Restored_In_Both_Roles()
    {
        // After the deletion the current evaluation no longer lists the wildcard file at all; the merge base says it was compiled
        // and read by generators.
        using var workspace = new AdhocWorkspace();
        var projectPath = Path.GetFullPath("Fixture/Fixture.csproj");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            filePath: projectPath));
        var current = new ImpactProject(projectPath);
        var previous = new ImpactProject(projectPath)
        {
            Inputs = { "Fixture/Both.cs", "Fixture/Rules.cs" },
            AnalyzerInputs = { "Fixture/Both.cs", "Fixture/Rules.cs" },
            Sources = { "Fixture/Both.cs" }
        };
        GraphStore.MergeBaseline([current], [previous]);

        var before = WorkspaceAnalysis.Before(workspace.CurrentSolution, new Dictionary<string, string?>
        {
            ["Fixture/Both.cs"] = "class Both { }",
            ["Fixture/Rules.cs"] = "rule"
        }, [current]);
        await Assert.That(before).IsNotNull();
        var restored = before!.GetProject(project.Id)!;
        await Assert.That(restored.Documents.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Both.cs" });
        await Assert.That(restored.AdditionalDocuments.Select(d => Path.GetFileName(d.FilePath) ?? "")).IsEquivalentTo(new[] { "Both.cs", "Rules.cs" });
    }

    [Test]
    public async Task A_File_Of_A_Project_Outside_The_Solution_Keeps_The_Merge_Base()
    {
        // Another test project that the analysed one does not load: its file cannot change what the loaded projects generate.
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Fixture", LanguageNames.CSharp);
        var code = Path.GetFullPath("Code.cs");
        workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Code.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("class Code { int Value => 2; }"), VersionStamp.Default)), filePath: code));
        var other = new ImpactProject(Path.GetFullPath("Other/Other.csproj"));
        other.Inputs.Add("Other/Other.cs");
        var before = WorkspaceAnalysis.Before(workspace.CurrentSolution,
            new Dictionary<string, string?> { ["Code.cs"] = "class Code { int Value => 1; }", ["Other/Other.cs"] = "class Other { }" }, [other]);
        await Assert.That(before).IsNotNull();
        await Assert.That((await before!.GetDocument(before.GetDocumentIdsWithFilePath(code)[0])!.GetTextAsync()).ToString()).IsEqualTo("class Code { int Value => 1; }");
        await Assert.That(before.GetDocumentIdsWithFilePath(Path.GetFullPath("Other/Other.cs"))).IsEmpty();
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
            Directory.CreateDirectory(Path.Combine(root, "lib"));
            await File.WriteAllTextAsync(Path.Combine(root, "lib/Vendor.dll"), "vendor 1");
            const string Assets = """{ "project": { "version": "1.0.0" }, "libraries": { "Floating/1.0.0": { "type": "package" }, "Shared/1.0.0": { "type": "project" } } }""";
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/obj/project.assets.json"), Assets);
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/Rules.csproj"), "<Project />");
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/Rule.cs"), "class Rule { }");
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Shared/Shared.cs"), "class Shared { }");
            var output = Path.Combine(root, "tools/Rules/bin/Rules.dll");
            var shared = new ImpactProject("tools/Shared/Shared.csproj") { Inputs = { "tools/Shared/Shared.cs" } };
            var rules = new ImpactProject("tools/Rules/Rules.csproj")
            {
                Inputs = { "tools/Rules/Rules.csproj", "tools/Rules/Rule.cs", "../sdk/Sdk.props" },
                References = { "tools/Shared/Shared.csproj" },
                BinaryReferences = { "lib/Vendor.dll" },
                RestoreAssets = { "tools/Rules/obj/project.assets.json" },
                Outputs = { output }
            };
            var projects = new[] { rules, shared }.ToDictionary(p => p.Path);

            await Assert.That(WorkspaceAnalysis.Builder(output, projects.Values, root)).IsSameReferenceAs(rules);
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "tools/Rules/obj/Rules.dll"), projects.Values, root)).IsSameReferenceAs(rules);
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "packages/Rules.dll"), projects.Values, root)).IsNull();
            // A project inside the directory of another, with an output of the same name, builds its own.
            var nested = new ImpactProject("tools/Rules/Nested/Rules.csproj") { Outputs = { Path.Combine(root, "tools/Rules/Nested/bin/Rules.dll") } };
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "tools/Rules/Nested/bin/Rules.dll"), [rules, nested], root)).IsSameReferenceAs(nested);
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "tools/Rules/Nested/obj/Rules.dll"), [rules, nested], root)).IsSameReferenceAs(nested);
            // A copy of that name elsewhere in the directory of the project is not known to come from its build.
            await Assert.That(WorkspaceAnalysis.Builder(Path.Combine(root, "tools/Rules/vendor/Rules.dll"), [rules, nested], root)).IsNull();

            var stamp = WorkspaceAnalysis.SourceStamp(rules, projects, root);
            // A build that only writes a new version into the analyzer, or touches a file, changes nothing.
            await File.WriteAllTextAsync(output, "built");
            File.SetLastWriteTimeUtc(Path.Combine(root, "tools/Rules/Rule.cs"), DateTime.UtcNow.AddMinutes(1));
            await Assert.That(WorkspaceAnalysis.SourceStamp(rules, projects, root)).IsEqualTo(stamp);
            // The sources of the analyzer and of the projects it references do.
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Shared/Shared.cs"), "class Shared { int a; }");
            var changed = WorkspaceAnalysis.SourceStamp(rules, projects, root);
            await Assert.That(changed).IsNotEqualTo(stamp);
            // So does an assembly that it references by path, such as one that a constant of the analyzer comes from.
            await File.WriteAllTextAsync(Path.Combine(root, "lib/Vendor.dll"), "vendor 2");
            var rebuilt = WorkspaceAnalysis.SourceStamp(rules, projects, root);
            await Assert.That(rebuilt).IsNotEqualTo(changed);
            // A new version of the project, or of a project it references, leaves the packages it restored as they were.
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/obj/project.assets.json"), Assets.Replace("\"1.0.0\" }", "\"2.0.0\" }").Replace("Shared/1.0.0", "Shared/2.0.0"));
            await Assert.That(WorkspaceAnalysis.SourceStamp(rules, projects, root)).IsEqualTo(rebuilt);
            // A floating version that restore resolves anew changes the stamp.
            await File.WriteAllTextAsync(Path.Combine(root, "tools/Rules/obj/project.assets.json"), Assets.Replace("Floating/1.0.0", "Floating/1.1.0"));
            await Assert.That(WorkspaceAnalysis.SourceStamp(rules, projects, root)).IsNotEqualTo(rebuilt);
            // A project outside the repository, whose inputs are not known, leaves the analyzer to be keyed by its file.
            rules.References.Add("../External/External.csproj");
            await Assert.That(WorkspaceAnalysis.SourceStamp(rules, projects, root)).IsNull();
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // Mimics MessagePack 4's source generator: emits one formatter per class (with a [MethodImpl]-attributed
    // non-nullable validation helper only when the class has a string property) plus a registration initializer
    // and factory dispatching on every class (#8206).
    private sealed class MessagePackLike : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var types = context.SyntaxProvider.CreateSyntaxProvider(
                (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax decl &&
                    decl.Modifiers.Any(m => m.ValueText == "sealed"),
                (syntax, _) =>
                {
                    var decl = (Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax)syntax.Node;
                    var hasString = decl.Members.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>()
                        .Any(p => p.Type.ToString() == "string");
                    return (Name: decl.Identifier.ValueText, HasString: hasString);
                }).Collect();

            context.RegisterSourceOutput(types, (output, items) =>
            {
                var ordered = items.OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
                foreach (var (name, hasString) in ordered)
                {
                    var helper = hasString
                        ? "\n    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]\n    static void ThrowNull(string member) => throw new System.Exception(member);"
                        : "";
                    output.AddSource($"{name}Formatter.g.cs",
                        $"public sealed class {name}Formatter {{ public void Write({name} value) {{ }}{helper}\n}}");
                }

                var branches = string.Concat(ordered.Select(i => $"        if (type == typeof({i.Name})) return new {i.Name}Formatter();\n"));
                var regs = string.Concat(ordered.Select(i => $"        MessagePack.SourceGeneratedFormatterFactory.Instance.Register<{i.Name}>(GeneratedFactory.Instance);\n"));
                output.AddSource("GeneratedFactory.g.cs",
                    $$"""
                    public sealed class GeneratedFactory : MessagePack.MessagePackFormatterFactory
                    {
                        public static readonly GeneratedFactory Instance = new();
                        GeneratedFactory() { }
                        public override object? CreateFormatter(System.Type type)
                        {
                    {{branches}}        return null;
                        }
                    }
                    public static class GeneratedRegistration
                    {
                        [System.Runtime.CompilerServices.ModuleInitializer]
                        internal static void Register()
                        {
                    {{regs}}    }
                    }
                    """);
            });
        }
    }

    // Emits a [ModuleInitializer] method via a global alias when a class named OldInit exists, and renames it otherwise.
    private sealed class AliasedInitializer : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var hasOld = context.SyntaxProvider.CreateSyntaxProvider(
                (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax { Identifier.ValueText: "OldInit" },
                (_, _) => true).Collect();
            context.RegisterSourceOutput(hasOld, (output, found) =>
            {
                var method = found.Length > 0 ? "OldRegister" : "NewRegister";
                output.AddSource("Init.g.cs", $"public static class AliasedStartup {{ [Init] internal static void {method}() {{ }} }}");
            });
        }
    }

    [Test]
    public async Task Removing_A_Helper_Method_From_A_Generated_Formatter_During_Rename_And_Reuse_Keeps_Only_Affected_Users()
    {
        const string beforeMessages = """
            public sealed class Summary { public int Total { get; set; } }
            public sealed class Updated { public int Id { get; set; } public string Title { get; set; } = ""; }
            """;
        const string afterMessages = """
            public sealed class Summary { public int Total { get; set; } }
            public sealed class Changed { public int Id { get; set; } public string Title { get; set; } = ""; }
            public sealed class Updated { public int Id { get; set; } }
            """;
        const string testsCode = """
            using TUnit.Core;
            using MessagePack;
            public static class Adder { public static int Add(int a, int b) => a + b; }
            public class AdderTests { [Test] public void Adds() => Adder.Add(1, 2); }
            public class SummaryTests { [Test] public void WritesSummary() => MessagePackSerializer.Serialize(new Summary()); }
            public class UpdatedTests { [Test] public void WritesUpdated() => MessagePackSerializer.Serialize(new Updated()); }
            """;

        using var workspace = new AdhocWorkspace();
        var messagesPath = Path.GetFullPath("Messages.cs");
        var testsPath = Path.GetFullPath("Tests.cs");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: ImpactReachabilityTests.References, analyzerReferences: [new Generators(new MessagePackLike())]));
        project = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Messages.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(afterMessages), VersionStamp.Default)), filePath: messagesPath)).Project;
        project = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Tests.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(testsCode), VersionStamp.Default)), filePath: testsPath)).Project;

        var compilation = (await project.GetCompilationAsync())!;
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in await project.GetSourceGeneratedDocumentsAsync())
        {
            generated.Add((await file.GetSyntaxTreeAsync())!.FilePath);
        }

        var source = new SourceImpact();
        source.Read("Messages.cs", beforeMessages, afterMessages, types: true);
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true, generated: generated);
        foreach (var (path, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], generated: generated.Contains(path) ? path : null, compilation: compilation);
        }

        var old = WorkspaceAnalysis.Before(project.Solution, new Dictionary<string, string?> { ["Messages.cs"] = beforeMessages }, []);
        source.ResolveRebinds(await WorkspaceAnalysis.GeneratedReferencesAsync(project, old, source.PendingRebinds, default));
        var changedGenerated = await WorkspaceAnalysis.ChangedGeneratedAsync(source, project, old, generated, default);
        WorkspaceAnalysis.ResolveChanges(source, compilation, changedGenerated, default);

        await Assert.That(source.Touched.MayHaveDropped).IsFalse();
        await Assert.That(source.CanFollowTests).IsTrue();
        await Assert.That(source.Reach!.Follow("AdderTests", "Adds", ["Fixture"], source.Changed, source.Touched)).IsEqualTo((null, null));
        await Assert.That(source.Reach!.Follow("SummaryTests", "WritesSummary", ["Fixture"], source.Changed, source.Touched)).IsEqualTo((null, null));
        await Assert.That(source.Reach!.Follow("UpdatedTests", "WritesUpdated", ["Fixture"], source.Changed, source.Touched).Hit).IsEqualTo("Updated");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Generated_Top_Level_Statements_Of_A_Test_Host_Run_Before_Every_Test(bool testHost)
    {
        const string before = "public class Released { }";
        const string after = "public class Released { public int Version => 2; }";
        const string testsCode = """
            using TUnit.Core;
            public class ModeTests { [Test] public void ReadsMode() => _ = System.Environment.GetEnvironmentVariable("MODE"); }
            """;
        var platform = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Microsoft.Testing.Platform",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("namespace Microsoft.Testing.Platform { public class Host { } }")],
            ImpactReachabilityTests.References, new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).ToMetadataReference();

        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.ConsoleApplication),
            metadataReferences: testHost ? [.. ImpactReachabilityTests.References, platform] : ImpactReachabilityTests.References,
            analyzerReferences: [new Generators(new ModeEntry())]));
        project = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Code.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(after), VersionStamp.Default)), filePath: Path.GetFullPath("Code.cs"))).Project;
        project = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Tests.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(testsCode), VersionStamp.Default)), filePath: Path.GetFullPath("Tests.cs"))).Project;

        var compilation = (await project.GetCompilationAsync())!;
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in await project.GetSourceGeneratedDocumentsAsync())
        {
            generated.Add((await file.GetSyntaxTreeAsync())!.FilePath);
        }

        var source = new SourceImpact();
        source.Read("Code.cs", before, after, types: true);
        var (index, _) = WorkspaceAnalysis.Refresh(compilation, null, WorkspaceAnalysis.HashFiles(compilation, default), default, reachable: true, generated: generated);
        foreach (var (path, part) in index.Files)
        {
            source.MergeFile("Fixture", part.Index, part.Reach ?? [], generated: generated.Contains(path) ? path : null, compilation: compilation);
        }

        var old = WorkspaceAnalysis.Before(project.Solution, new Dictionary<string, string?> { ["Code.cs"] = before }, []);
        source.ResolveRebinds(await WorkspaceAnalysis.GeneratedReferencesAsync(project, old, source.PendingRebinds, default));
        var changedGenerated = await WorkspaceAnalysis.ChangedGeneratedAsync(source, project, old, generated, default);
        WorkspaceAnalysis.ResolveChanges(source, compilation, changedGenerated, default);

        // The test never calls Program.<Main>$, but a test host runs it before the test.
        await Assert.That(source.Reach!.Follow("ModeTests", "ReadsMode", ["Fixture"], source.Changed, source.Touched, hosts: ["Fixture"]).Hit)
            .IsEqualTo(testHost ? Reachability.EntryPointKey("Fixture") : null);
    }

    [Test]
    public async Task Removing_A_Globally_Aliased_Generated_ModuleInitializer_Still_Marks_MayHaveDropped()
    {
        using var workspace = new AdhocWorkspace();
        var aliasPath = Path.GetFullPath("Aliases.cs");
        var codePath = Path.GetFullPath("Code.cs");
        var project = workspace.AddProject(RoslynProject.Create(ProjectId.CreateNewId(), VersionStamp.Default, "Fixture", "Fixture", LanguageNames.CSharp,
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: ImpactReachabilityTests.References, analyzerReferences: [new Generators(new AliasedInitializer())]));
        project = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Aliases.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("global using Init = System.Runtime.CompilerServices.ModuleInitializerAttribute;"), VersionStamp.Default)), filePath: aliasPath)).Project;
        project = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Code.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class NewInit { }"), VersionStamp.Default)), filePath: codePath)).Project;

        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in await project.GetSourceGeneratedDocumentsAsync())
        {
            generated.Add((await file.GetSyntaxTreeAsync())!.FilePath);
        }

        var old = WorkspaceAnalysis.Before(project.Solution, new Dictionary<string, string?> { ["Code.cs"] = "public class OldInit { }" }, []);
        var source = new SourceImpact();
        await WorkspaceAnalysis.ChangedGeneratedAsync(source, project, old, generated, default);
        await Assert.That(source.Touched.MayHaveDropped).IsTrue();
    }
}
