using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using TUnit.Core.SourceGenerator.CodeGenerators;

namespace TUnit.SourceGenerator.IncrementalTests;

public class InfrastructureGeneratorIncrementalTests
{
    private const string DefaultSource =
        """
        using TUnit.Core;

        public class Tests
        {
            [Test]
            public void Test1()
            {
            }
        }
        """;

    [Test]
    public async Task EditSource_ShouldNotRegenerate()
    {
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        var driver1 = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation1);
        await AssertRunReason(driver1, IncrementalStepRunReason.New);

        // Syntax-only edits rerun the cheap Select, whose model is unchanged, so the generated source
        // stays cached. Memo_SyntaxOnlyEdits_ReuseModel checks that the reference walk is skipped.
        var compilation2 = compilation1.AddSyntaxTrees(CSharpSyntaxTree.ParseText("struct MyValue {}"));
        var driver2 = driver1.RunGenerators(compilation2);
        await AssertRunReason(driver2, IncrementalStepRunReason.Unchanged);
        await TestHelper.AssertSourceOutputsCached(driver2.GetRunResult().Results[0]);

        var compilation3 = TestHelper.ReplaceMethodDeclaration(compilation1, "Test1",
            """
            [Test]
            public void Test1()
            {
                var x = 1;
            }
            """);
        var driver3 = driver2.RunGenerators(compilation3);
        await AssertRunReason(driver3, IncrementalStepRunReason.Unchanged);
        await TestHelper.AssertSourceOutputsCached(driver3.GetRunResult().Results[0]);
    }

    [Test]
    public async Task EditSource_DoesNotRetainPreviousCompilation()
    {
        var (driver, firstCompilation, latestCompilation) = RunSourceEdits(10);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        // A comparer that reports the new compilation as equal makes the input node keep the old
        // one, pinning its syntax trees and bound state for as long as the driver lives.
        await Assert.That(firstCompilation.IsAlive).IsFalse().Because("The generator driver kept the first compilation alive after syntax-only edits.");
        GC.KeepAlive(driver);
        GC.KeepAlive(latestCompilation);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (GeneratorDriver Driver, WeakReference FirstCompilation, Compilation LatestCompilation) RunSourceEdits(int edits)
    {
        Compilation compilation = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var firstCompilation = new WeakReference(compilation);

        var driver = CSharpGeneratorDriver
            .Create([new InfrastructureGenerator().AsSourceGenerator()])
            .RunGenerators(compilation);

        for (var i = 0; i < edits; i++)
        {
            compilation = compilation.ReplaceSyntaxTree(
                compilation.SyntaxTrees.First(),
                CSharpSyntaxTree.ParseText(DefaultSource + $"\npublic class Edit{i} {{ }}", CSharpParseOptions.Default));
            driver = driver.RunGenerators(compilation);
        }

        return (driver, firstCompilation, compilation);
    }

    private static object? GetExtractedModel(GeneratorDriver driver) =>
        driver.GetRunResult().Results[0].TrackedSteps[InfrastructureGenerator.ExtractAssemblyInfoStep][0].Outputs[0].Value;

    [Test]
    public async Task AddReference_ShouldRegenerate()
    {
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        var driver1 = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation1);
        await AssertRunReason(driver1, IncrementalStepRunReason.New);

        // A library that references TUnit.Core must be pre-loaded by TUnitInfrastructure.g.cs.
        var library = CSharpCompilation.Create(
            "OtherTestLibrary",
            [CSharpSyntaxTree.ParseText("namespace OtherTestLibrary { public class SharedHooks { [TUnit.Core.Before(TUnit.Core.HookType.Assembly)] public static void Setup() { } } }")],
            compilation1.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilation2 = compilation1.AddReferences(library.ToMetadataReference());
        var driver2 = driver1.RunGenerators(compilation2);
        await AssertRunReason(driver2, IncrementalStepRunReason.Modified);

        var generated = driver2.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("TUnitInfrastructure.g.cs"));
        await Assert.That(generated.ToString()).Contains("global::OtherTestLibrary.SharedHooks");
    }

    [Test]
    public async Task InternalOnlyHookLibrary_IsInitializedByAssemblyName()
    {
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        // A library whose only types are internal (the #7968 shape: a class library declaring
        // global hooks) has no type the consumer's typeof() can anchor on.
        var library = CSharpCompilation.Create(
            "InternalHookLibrary",
            [CSharpSyntaxTree.ParseText("namespace InternalHookLibrary { internal static class LibrarySessionHooks { [TUnit.Core.Before(TUnit.Core.HookType.TestSession)] public static void Setup() { } } }")],
            compilation1.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilation2 = compilation1.AddReferences(library.ToMetadataReference());
        var driver2 = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation2);

        // The library must still be loaded by name and its module initializer run, so its hook is
        // registered before the engine collects the session hooks. A bare by-name load keeps nothing
        // under trimming, so the hook member is declared to the trimmer with [DynamicDependency] on
        // the loader the module initializer calls, which roots the library without an accessible
        // symbol in the consumer.
        var generated = GenerateInfrastructure(driver2);
        await Assert.That(generated).Contains("LoadAndInitialize(\"InternalHookLibrary\")");
        await Assert.That(generated).Contains("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Setup()\", \"InternalHookLibrary.LibrarySessionHooks\", \"InternalHookLibrary\")]");
        await Assert.That(generated).DoesNotContain("DynamicallyAccessedMembers");
        await Assert.That(generated).Contains("global::System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor");

        // The by-name emission has no TUnit.TestProject snapshot coverage (that project's
        // references all have anchorable types), so compile the generated initializer against the
        // same references here to keep it from regressing into invalid syntax.
        var generatedTree = driver2.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("TUnitInfrastructure.g.cs"));
        var compiled = CSharpCompilation.Create(
            "GeneratedInitializerCheck",
            [generatedTree],
            compilation2.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compiled.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        await Assert.That(errors).IsEmpty().Because(string.Join(Environment.NewLine, errors.Select(d => d.ToString())));
    }

    [Test]
    public async Task InternalOnlyHookLibrary_IsInitialized_WhenReferencedThroughReferenceAssembly()
    {
        var consumer = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        // An SDK ProjectReference compiles against the library's reference assembly. It drops internal
        // members when there is no InternalsVisibleTo, but keeps internal types and their public methods.
        // Hook methods must be public, so their attributes and the TUnit.Core reference survive.
        var library = CSharpCompilation.Create(
            "InternalHookLibrary",
            [CSharpSyntaxTree.ParseText("namespace InternalHookLibrary { internal static class LibrarySessionHooks { [TUnit.Core.Before(TUnit.Core.HookType.TestSession)] public static void Setup() { } internal static void Stripped() { } } }")],
            consumer.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var referenceAssembly = new MemoryStream();
        var emitResult = library.Emit(referenceAssembly, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false));
        await Assert.That(emitResult.Success).IsTrue();

        var reference = MetadataReference.CreateFromImage(referenceAssembly.ToArray());
        var compilation = consumer.AddReferences(reference);

        // Proves this really is a stripped reference assembly. Internal members are not imported by default.
        var inspection = CSharpCompilation.Create("Inspection", references: [reference],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
        var hooksType = inspection.GetTypeByMetadataName("InternalHookLibrary.LibrarySessionHooks")!;
        await Assert.That(hooksType.GetMembers("Setup").Length).IsEqualTo(1);
        await Assert.That(hooksType.GetMembers("Stripped").Length).IsEqualTo(0);

        var generated = GenerateInfrastructure(TestHelper.GenerateTracked<InfrastructureGenerator>(compilation));
        await Assert.That(generated).Contains("LoadAndInitialize(\"InternalHookLibrary\")");
        await Assert.That(generated).Contains("DynamicDependency(\"Setup()\", \"InternalHookLibrary.LibrarySessionHooks\", \"InternalHookLibrary\")");
    }

    [Test]
    public async Task GenericAndNestedHookContainers_UseDocumentationCommentIdNames()
    {
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        // DynamicDependencyAttribute resolves typeName as a documentation-comment ID: generic
        // containers need backtick arity ("Ns.Hooks`1", not "Ns.Hooks<T>") and nested containers
        // are reachable too ("Ns.Outer.Inner"), so both shapes must root instead of falling back
        // to the unpreserved by-name load.
        var library = CSharpCompilation.Create(
            "InternalHookLibrary",
            [CSharpSyntaxTree.ParseText(
                """
                namespace InternalHookLibrary
                {
                    internal static class LibrarySessionHooks<T>
                    {
                        [TUnit.Core.Before(TUnit.Core.HookType.TestSession)] public static void Setup() { }
                    }

                    internal static class Outer
                    {
                        internal static class Inner
                        {
                            [TUnit.Core.Before(TUnit.Core.HookType.TestSession)] public static void Setup() { }
                        }
                    }
                }
                """)],
            compilation1.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilation2 = compilation1.AddReferences(library.ToMetadataReference());
        var driver2 = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation2);

        var generated = GenerateInfrastructure(driver2);
        await Assert.That(generated).Contains("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Setup()\", \"InternalHookLibrary.LibrarySessionHooks`1\", \"InternalHookLibrary\")]");
        await Assert.That(generated).Contains("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Setup()\", \"InternalHookLibrary.Outer.Inner\", \"InternalHookLibrary\")]");

        var generatedTree = driver2.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("TUnitInfrastructure.g.cs"));
        var compiled = CSharpCompilation.Create(
            "GeneratedInitializerCheck",
            [generatedTree],
            compilation2.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compiled.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        await Assert.That(errors).IsEmpty().Because(string.Join(Environment.NewLine, errors.Select(d => d.ToString())));
    }

    [Test]
    public async Task LibraryWithPublicHookType_KeepsTypeofAnchor()
    {
        var consumer = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var compilation = consumer.AddReferences(CreateHookLibrary(consumer, "SharedHooks").ToMetadataReference());
        var driver = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation);

        // An anchorable type still loads its assembly through typeof(); the by-name path stays
        // reserved for assemblies without one.
        var generated = GenerateInfrastructure(driver);
        await Assert.That(generated).Contains("typeof(global::OtherTestLibrary.SharedHooks)");
        await Assert.That(generated).DoesNotContain("Assembly.Load(\"OtherTestLibrary\")");
    }

    [Test]
    public async Task PlaywrightAndAspNetFrameworkLibraries_AreChainLoaded()
    {
        var consumer = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        // TUnit.Playwright and TUnit.AspNetCore are framework shaped but carry user hooks, so
        // their assemblies must be pre-loaded like any other TUnit-referencing library (#7968).
        var playwright = CSharpCompilation.Create(
            "TUnit.Playwright",
            [CSharpSyntaxTree.ParseText("namespace TUnit.Playwright { public class PlaywrightTest { } }")],
            consumer.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var aspNetCore = CSharpCompilation.Create(
            "TUnit.AspNetCore",
            [CSharpSyntaxTree.ParseText("namespace TUnit.AspNetCore { public class AspNetTest { } }")],
            consumer.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilation = consumer.AddReferences(playwright.ToMetadataReference(), aspNetCore.ToMetadataReference());
        var driver = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation);

        var generated = GenerateInfrastructure(driver);
        await Assert.That(generated).Contains("typeof(global::TUnit.Playwright.PlaywrightTest)");
        await Assert.That(generated).Contains("typeof(global::TUnit.AspNetCore.AspNetTest)");
    }

    [Test]
    public async Task UserLibraryWithFrameworkNamePrefix_IsChainLoaded()
    {
        var consumer = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        // Only Microsoft's public key tokens mark a framework assembly, not the name. Reflection mode
        // (ReflectionHookDiscoveryService.IsFrameworkAssembly) must agree.
        var library = CSharpCompilation.Create(
            "Microsoft.Hooks",
            [CSharpSyntaxTree.ParseText("namespace Microsoft.Hooks { public static class SessionHooks { [TUnit.Core.Before(TUnit.Core.HookType.TestSession)] public static void Setup() { } } }")],
            consumer.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = TestHelper.GenerateTracked<InfrastructureGenerator>(consumer.AddReferences(library.ToMetadataReference()));

        await Assert.That(GenerateInfrastructure(driver)).Contains("typeof(global::Microsoft.Hooks.SessionHooks)");
    }

    [Test]
    public async Task EditProjectReference_ShouldRegenerate()
    {
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        var library1 = CreateHookLibrary(compilation1, "SharedHooks");
        compilation1 = compilation1.AddReferences(library1.ToMetadataReference());

        var driver1 = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation1);
        await AssertRunReason(driver1, IncrementalStepRunReason.New);

        // In the IDE, editing a referenced project replaces its CompilationReference while the
        // assembly name stays the same. Renaming the only public type must reach the output,
        // otherwise TUnitInfrastructure.g.cs keeps a typeof() to a type that no longer exists.
        var library2 = CreateHookLibrary(compilation1, "RenamedHooks");
        var compilation2 = compilation1.ReplaceReference(compilation1.References.Last(), library2.ToMetadataReference());
        var driver2 = driver1.RunGenerators(compilation2);
        await AssertRunReason(driver2, IncrementalStepRunReason.Modified);

        var generated = driver2.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("TUnitInfrastructure.g.cs")).ToString();
        await Assert.That(generated).Contains("global::OtherTestLibrary.RenamedHooks");
        await Assert.That(generated).DoesNotContain("global::OtherTestLibrary.SharedHooks");

        // An edit that does not change the extracted model reruns extraction but keeps the output cached.
        var library3 = CreateHookLibrary(compilation1, "RenamedHooks");
        var compilation3 = compilation2.ReplaceReference(compilation2.References.Last(), library3.ToMetadataReference());
        var driver3 = driver2.RunGenerators(compilation3);
        await AssertRunReason(driver3, IncrementalStepRunReason.Unchanged);
    }

    private const string ShadowingSource = "namespace OtherTestLibrary { public class FirstHooks { } }";

    [Test]
    public async Task FreshDriver_SameReferences_DoesNotShareMemo()
    {
        var compilation = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));

        // The memo belongs to one driver, so an unrelated driver over the same reference list
        // extracts fresh instead of reusing another driver's result.
        var first = GetExtractedModel(TestHelper.GenerateTracked<InfrastructureGenerator>(compilation));
        var second = GetExtractedModel(TestHelper.GenerateTracked<InfrastructureGenerator>(compilation));
        await Assert.That(second).IsNotSameReferenceAs(first);
        await Assert.That(second).IsEqualTo(first);
    }

    [Test]
    public async Task EditSource_SourceSensitiveSelectionIsNotReused()
    {
        var baseCompilation = CreateWithTwoTypeLibrary();
        var shadowedCompilation = baseCompilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(ShadowingSource));

        // The shadowed run must not memoize its (source-dependent) choice for later compilations.
        var driver1 = TestHelper.GenerateTracked<InfrastructureGenerator>(shadowedCompilation);
        await Assert.That(GenerateInfrastructure(driver1)).Contains("typeof(global::OtherTestLibrary.SecondHooks)");

        var driver2 = driver1.RunGenerators(baseCompilation);
        await AssertRunReason(driver2, IncrementalStepRunReason.Modified);
        await Assert.That(GenerateInfrastructure(driver2)).Contains("typeof(global::OtherTestLibrary.FirstHooks)");
    }

    [Test]
    public async Task EditSource_ShadowingSelectedType_ShouldRegenerate()
    {
        var compilation1 = CreateWithTwoTypeLibrary();
        var driver1 = TestHelper.GenerateTracked<InfrastructureGenerator>(compilation1);
        await Assert.That(GenerateInfrastructure(driver1)).Contains("typeof(global::OtherTestLibrary.FirstHooks)");

        var compilation2 = compilation1.AddSyntaxTrees(CSharpSyntaxTree.ParseText(ShadowingSource));
        var driver2 = driver1.RunGenerators(compilation2);
        await AssertRunReason(driver2, IncrementalStepRunReason.Modified);
        await Assert.That(GenerateInfrastructure(driver2)).Contains("typeof(global::OtherTestLibrary.SecondHooks)");

        var driver3 = driver2.RunGenerators(compilation1);
        await AssertRunReason(driver3, IncrementalStepRunReason.Modified);
        await Assert.That(GenerateInfrastructure(driver3)).Contains("typeof(global::OtherTestLibrary.FirstHooks)");
    }

    // The driver keeps the previous output instance whenever a rerun produces an equal model, so
    // whether the walk was skipped is only observable on the memo itself: it returns the same
    // instance on a hit and a new one after re-extracting.

    [Test]
    public async Task Memo_SyntaxOnlyEdits_ReuseModel()
    {
        var memo = new InfrastructureGenerator.AssemblyInfoMemo();
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var model1 = memo.GetAssemblyInfo(compilation1);

        var compilation2 = compilation1.AddSyntaxTrees(CSharpSyntaxTree.ParseText("struct MyValue {}"));
        await Assert.That(memo.GetAssemblyInfo(compilation2)).IsSameReferenceAs(model1);

        var compilation3 = TestHelper.ReplaceMethodDeclaration(compilation1, "Test1",
            """
            [Test]
            public void Test1()
            {
                var x = 1;
            }
            """);
        await Assert.That(memo.GetAssemblyInfo(compilation3)).IsSameReferenceAs(model1);
    }

    [Test]
    public async Task Memo_ReferenceChange_ReExtracts()
    {
        var memo = new InfrastructureGenerator.AssemblyInfoMemo();
        var compilation1 = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var model1 = memo.GetAssemblyInfo(compilation1);

        var compilation2 = compilation1.AddReferences(CreateHookLibrary(compilation1, "SharedHooks").ToMetadataReference());
        var model2 = memo.GetAssemblyInfo(compilation2);
        await Assert.That(model2).IsNotSameReferenceAs(model1);
        await Assert.That(model2).IsNotEqualTo(model1);
    }

    [Test]
    public async Task Memo_OptionsOrAssemblyNameChange_ReExtracts()
    {
        var memo = new InfrastructureGenerator.AssemblyInfoMemo();
        var baseCompilation = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var baseModel = memo.GetAssemblyInfo(baseCompilation);

        // Same reference list, but options can change how references bind to assembly symbols,
        // so a new options instance must not reuse the model extracted under the old one.
        var withComparer = baseCompilation.WithOptions(
            baseCompilation.Options.WithAssemblyIdentityComparer(DesktopAssemblyIdentityComparer.Default));
        await Assert.That(baseCompilation.ExternalReferences == withComparer.ExternalReferences).IsTrue();
        var comparerModel = memo.GetAssemblyInfo(withComparer);
        await Assert.That(comparerModel).IsNotSameReferenceAs(baseModel);
        await Assert.That(comparerModel).IsEqualTo(baseModel);

        var withImportOptions = baseCompilation.WithOptions(
            baseCompilation.Options.WithMetadataImportOptions(MetadataImportOptions.All));
        var importModel = memo.GetAssemblyInfo(withImportOptions);
        await Assert.That(importModel).IsNotSameReferenceAs(comparerModel);

        // Syntax-only edits under the new options reuse the memo again.
        await Assert.That(memo.GetAssemblyInfo(
            withImportOptions.AddSyntaxTrees(CSharpSyntaxTree.ParseText("struct MyValue {}")))).IsSameReferenceAs(importModel);

        var renamed = withImportOptions.WithAssemblyName("Renamed");
        await Assert.That(withImportOptions.ExternalReferences == renamed.ExternalReferences).IsTrue();
        var renamedModel = memo.GetAssemblyInfo(renamed);
        await Assert.That(renamedModel).IsNotSameReferenceAs(importModel);
        await Assert.That(renamedModel.AssemblyName).IsEqualTo("Renamed");
    }

    [Test]
    public async Task Memo_ScriptCompilation_IsNeverMemoized()
    {
        var memo = new InfrastructureGenerator.AssemblyInfoMemo();
        var baseCompilation = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var baseModel = memo.GetAssemblyInfo(baseCompilation);

        // Script submissions read inputs outside the memo key (#r directives, the previous
        // submission and the internal ReferencesSupersedeLowerVersions option), so they always
        // extract fresh.
        var script = CSharpCompilation.CreateScriptCompilation(
            baseCompilation.AssemblyName!,
            CSharpSyntaxTree.ParseText("var x = 1;", CSharpParseOptions.Default.WithKind(SourceCodeKind.Script)),
            baseCompilation.ExternalReferences);
        await Assert.That(baseCompilation.ExternalReferences == script.ExternalReferences).IsTrue();

        var first = memo.GetAssemblyInfo(script);
        var second = memo.GetAssemblyInfo(script.ReplaceSyntaxTree(
            script.SyntaxTrees.Single(),
            CSharpSyntaxTree.ParseText("var y = 2;", CSharpParseOptions.Default.WithKind(SourceCodeKind.Script))));
        await Assert.That(first).IsNotSameReferenceAs(baseModel);
        await Assert.That(second).IsNotSameReferenceAs(first);
    }

    private static CSharpCompilation CreateWithTwoTypeLibrary()
    {
        var consumer = Fixture.CreateLibrary(CSharpSyntaxTree.ParseText(DefaultSource, CSharpParseOptions.Default));
        var library = CSharpCompilation.Create(
            "OtherTestLibrary",
            [CSharpSyntaxTree.ParseText("namespace OtherTestLibrary { public class FirstHooks { [TUnit.Core.Before(TUnit.Core.HookType.Assembly)] public static void Setup() { } } public class SecondHooks { } }")],
            consumer.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return consumer.AddReferences(library.ToMetadataReference());
    }

    private static string GenerateInfrastructure(GeneratorDriver driver) =>
        driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("TUnitInfrastructure.g.cs")).ToString();

    private static CSharpCompilation CreateHookLibrary(Compilation consumer, string typeName) =>
        CSharpCompilation.Create(
            "OtherTestLibrary",
            [CSharpSyntaxTree.ParseText($"namespace OtherTestLibrary {{ public class {typeName} {{ [TUnit.Core.Before(TUnit.Core.HookType.Assembly)] public static void Setup() {{ }} }} }}")],
            consumer.References.Where(r => r is not CompilationReference),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static async Task AssertRunReason(GeneratorDriver driver, IncrementalStepRunReason reason)
    {
        var runResult = driver.GetRunResult().Results[0];

        await TestHelper.AssertRunReason(runResult, InfrastructureGenerator.ExtractAssemblyInfoStep, reason, 0);
    }
}