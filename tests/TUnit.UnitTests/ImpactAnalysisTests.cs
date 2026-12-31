extern alias analysis;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TUnit.Core.Enums;
using analysis::TUnit.ImpactAnalysis;
using ProjectInfo = analysis::TUnit.ImpactAnalysis.ProjectInfo;
using ImpactTest = analysis::TUnit.Engine.ImpactData.ImpactTest;
using ImpactOutcome = TUnit.Engine.ImpactData.ImpactOutcome;

namespace TUnit.UnitTests;

public class ImpactAnalysisTests
{
    [Test]
    [RunOn(OS.Windows)]
    [Arguments(@"D:\repo\Tests\Tests.csproj", false)]
    [Arguments(@"D:\other\Library.csproj", true)]
    [Arguments(@"C:\other\Library.csproj", true)]
    public async Task Semantic_Workspace_Recognizes_External_Projects_Across_Drives(string project, bool external)
    {
        await Assert.That(WorkspaceAnalysis.IsExternalProject(@"D:\repo", project)).IsEqualTo(external);
    }

    private static SyntaxTree SourceFile(string path, string code) =>
        CSharpSyntaxTree.ParseText(code, path: path, encoding: System.Text.Encoding.UTF8);

    private static string SurfaceKey(params SyntaxTree[] trees)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        WorkspaceAnalysis.AppendSurface(hash, trees, CancellationToken.None);
        return Convert.ToBase64String(hash.GetHashAndReset());
    }

    [Test]
    public async Task Semantic_Cache_Key_Ignores_Generated_Tree_Order_But_Not_Declarations()
    {
        var first = SourceFile("obj/A.g.cs", "class A { }");
        var second = SourceFile("obj/B.g.cs", "class B { }");
        await Assert.That(SurfaceKey(second, first)).IsEqualTo(SurfaceKey(first, second));
        await Assert.That(SurfaceKey(first, SourceFile("obj/B.g.cs", "class C { }"))).IsNotEqualTo(SurfaceKey(first, second));
    }

    [Test]
    [Arguments("return 1;", "return 2 + Count;", true)]
    [Arguments("Count = 1;", "Count = 2;", true)]
    [Arguments("int Read()", "long Read()", false)]
    [Arguments("= 5;", "= 6;", false)]
    [Arguments("get => 7;", "get => 8;", false)]
    [Arguments("[System.Obsolete]", "[System.Serializable]", false)]
    // The directive changes the nullability of every later declaration.
    [Arguments("return 1;", "return 1;\n#nullable disable\n", false)]
    public async Task Only_Body_Edits_Keep_The_Indexes_Of_Other_Files(string before, string after, bool kept)
    {
        const string code = """
            [System.Obsolete] class Price
            {
                const int Limit = 5;
                int Count;
                int Total { get => 7; }
                Price() { Count = 1; }
                int Read() { return 1; }
            }
            """;
        await Assert.That(code).Contains(before);
        await Assert.That(SurfaceKey(SourceFile("A.cs", code)) == SurfaceKey(SourceFile("A.cs", code.Replace(before, after)))).IsEqualTo(kept);
    }

    [Test]
    [Arguments("", true)]
    // Code after the directive has a different nullable context, so order matters.
    [Arguments("\n#nullable disable\n", false)]
    public async Task Semantic_Cache_Key_Ignores_The_Order_Of_Generated_Declarations(string between, bool same)
    {
        const string first = "namespace One { partial class A { void Log() { } } }";
        const string second = "namespace Two { partial class B { void Log() { } } }";
        const string header = "#nullable enable\n";
        await Assert.That(SurfaceKey(SourceFile("Log.g.cs", header + first + between + second)) ==
            SurfaceKey(SourceFile("Log.g.cs", header + second + between + first))).IsEqualTo(same);
    }

    [Test]
    [Arguments("System.Reflection.AssemblyInformationalVersionAttribute(\"1.0.0+abc\")", "System.Reflection.AssemblyInformationalVersionAttribute(\"1.0.0+def\")", true)]
    [Arguments("System.Reflection.AssemblyVersion(\"1.0.0.0\")", "System.Reflection.AssemblyVersion(\"2.0.0.0\")", true)]
    [Arguments("System.Reflection.AssemblyMetadata(\"a\", \"b\")", "System.Reflection.AssemblyMetadata(\"a\", \"c\")", false)]
    [Arguments("System.Reflection.AssemblyVersion(First.Value)", "System.Reflection.AssemblyVersion(Second.Value)", false)]
    public async Task Semantic_Cache_Survives_A_New_Generated_Version(string before, string after, bool same)
    {
        await Assert.That(Surface(before) == Surface(after)).IsEqualTo(same);
        await Assert.That(Hash(before) == Hash(after)).IsEqualTo(same);

        static CSharpCompilation Compile(string attribute) =>
            CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText($"[assembly: {attribute}]", path: "Fixture.AssemblyInfo.cs")]);
        static string Hash(string attribute) => WorkspaceAnalysis.HashFiles(Compile(attribute), default).Values.Single();
        static string Surface(string attribute)
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            WorkspaceAnalysis.AppendSurface(hash, Compile(attribute).SyntaxTrees, default);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
    }

    [Test]
    public async Task Index_Fingerprint_Ignores_What_Only_The_Merge_Base_Has()
    {
        static ProjectInfo[] Current() => [new("Lib.csproj") { Inputs = { "Lib.cs" } }, new("Tests.csproj") { Inputs = { "Tests.cs" } }];
        ProjectInfo[] previous = [new("Lib.csproj") { Inputs = { "Lib.cs", "Old.cs" } },
            new("Tests.csproj") { Inputs = { "Tests.cs", "OldTests.cs" }, References = { "Lib.csproj" } }];
        var merged = Current();
        GraphStore.MergeBaseline(merged, previous);
        await Assert.That(merged[1].Inputs).Contains("OldTests.cs");
        await Assert.That(merged[1].References).Contains("Lib.csproj");
        foreach (var i in new[] { 0, 1 })
        {
            await Assert.That(Fingerprint(merged, i)).IsEqualTo(Fingerprint(Current(), i));
        }

        static string Fingerprint(ProjectInfo[] projects, int index) => new TestIndex("", projects).ManifestFingerprint(projects[index]);
    }

    [Test]
    public async Task Semantic_Cache_Key_Sees_Text_That_The_Parser_Skipped()
    {
        await Assert.That(SurfaceKey(SourceFile("A.cs", "class A { } )")))
            .IsNotEqualTo(SurfaceKey(SourceFile("A.cs", "class A { }")));
    }

    [Test]
    public async Task Body_Edit_Binds_One_File_And_Matches_A_Full_Index()
    {
        const string price = "class Price { public static int Read() { return 1; } public static int Tax() => 2; }";
        var caller = SourceFile("Caller.cs", "class Caller { int Run() => Price.Read(); }");
        static Compilation Compile(params SyntaxTree[] trees) => CSharpCompilation.Create("App", trees,
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        static string[] Calls(WorkspaceAnalysis.ProjectIndex index)
        {
            var source = new SourceImpact();
            foreach (var file in index.Files.Values)
            {
                source.Merge(file.Index);
            }

            return source.Snapshot().Calls.SelectMany(call => call.Value.Select(target => call.Key + ">" + target)).Order(StringComparer.Ordinal).ToArray();
        }

        static (WorkspaceAnalysis.ProjectIndex Index, int Bound) Refresh(Compilation compilation, WorkspaceAnalysis.ProjectIndex? cached) =>
            WorkspaceAnalysis.Refresh(compilation, cached, WorkspaceAnalysis.HashFiles(compilation, CancellationToken.None), CancellationToken.None);

        var (cold, all) = Refresh(Compile(SourceFile("Price.cs", price), caller), null);
        await Assert.That(all).IsEqualTo(2);
        var edited = Compile(SourceFile("Price.cs", price.Replace("return 1;", "return Tax();")), caller);
        var (warm, bound) = Refresh(edited, cold);
        await Assert.That(bound).IsEqualTo(1);
        await Assert.That(Calls(warm)).Contains("Price::Read>Price::Tax").And.Contains("Caller::Run>Price::Read");
        await Assert.That(Calls(warm)).IsEquivalentTo(Calls(Refresh(edited, null).Index));
    }

    [Test]
    public async Task Unresolved_Project_Only_Keeps_Its_Dependents()
    {
        const string app = "class Price { public static int Get() => 1; }";
        var source = new SourceImpact();
        source.Compare(app, app.Replace("=> 1", "=> 2"));
        Index(source, TestStubs + app + Suite.Replace("void Other() { }", "void Other() { Helper(); }"));
        source.Unresolved.Add(Path.GetFullPath("Broken.csproj"));
        var dependent = new ProjectInfo("Dependent.csproj") { IsTest = true, Assemblies = { "Fixture" }, References = { "Library.csproj" } };
        ProjectInfo[] projects = [SuiteProject, dependent, new("Library.csproj") { References = { "Broken.csproj" } }, new("Broken.csproj")];
        var planner = new TestPlanner(projects, new(),
            [new Selection(SuiteProject.Path, true, "App.cs", []), new Selection(dependent.Path, true, "App.cs", [])], [],
            ["App.cs"], source, false, pruneSemantic: true);
        string? Reason(ProjectInfo project) => planner.Reason(project, SuiteTest("Other"), [], sharedSetup: planner.SetupMayReachChange(project, false));

        await Assert.That(Reason(SuiteProject)).IsNull();
        await Assert.That(Reason(dependent)).IsEqualTo("App.cs (the project or a dependency could not be analyzed)");
    }

    [Test]
    [Arguments("Warning", "/repo/App.csproj", "Will not be pruned.", true)]
    [Arguments("Error", "/repo/App.csproj", "Will not be pruned.", false)]
    [Arguments("Warning", "/repo/Other.csproj", "Will not be pruned.", false)]
    [Arguments("Warning", "/repo/App.csproj", "Something else.", false)]
    public async Task Semantic_Workspace_Only_Ignores_Failures_That_Restore_Recorded_As_Warnings(
        string level, string owner, string logged, bool ignored)
    {
        var assets = $$"""
            { "project": { "restore": { "projectPath": "{{owner}}" } },
              "logs": [{ "code": "NU1510", "level": "{{level}}", "message": "{{logged}}" }] }
            """;
        const string failure = "Msbuild failed when processing the file '/repo/App.csproj' with message: Will not be pruned.";
        await Assert.That(WorkspaceAnalysis.IsRestoreWarning(failure, "/repo/App.csproj", assets)).IsEqualTo(ignored);
    }

    private const string UnawaitedCall = "public class Caller { public System.Action Start() => () => Job.RunAsync(); }";

    // A build reports this call too. Impact still ignores it, because the call binds to the same method.
    private const string UnawaitedCallInAsyncMethod =
        "public class Caller { public async System.Threading.Tasks.Task Start() { Job.RunAsync(); await System.Threading.Tasks.Task.Yield(); } }";

    private static readonly MetadataReference JobSource = CreateJob().ToMetadataReference();

    private static CSharpCompilation CreateJob() => CSharpCompilation.Create("Jobs",
        [SourceFile("Job.cs", "public static class Job { public static async System.Threading.Tasks.Task RunAsync() => await System.Threading.Tasks.Task.Yield(); }")],
        ImpactReachabilityTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static async Task<string?> FirstError(string[] files, bool cached, params DiagnosticAnalyzer[] analyzers)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Tests", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                generalDiagnosticOption: ReportDiagnostic.Error, nullableContextOptions: NullableContextOptions.Enable))
            .WithMetadataReferences(ImpactReachabilityTests.References.Append(JobSource))
            .WithAnalyzerReferences([new AnalyzerImageReference([.. analyzers])]);
        for (var i = 0; i < files.Length; i++)
        {
            project = project.AddDocument($"File{i}.cs", files[i], filePath: $"File{i}.cs").Project;
        }

        var compilation = (await project.GetCompilationAsync())!;
        var error = cached
            ? await WorkspaceAnalysis.FirstErrorAsync(project, compilation, new WorkspaceAnalysis.ProjectIndex([]),
                WorkspaceAnalysis.HashFiles(compilation, default), default)
            : await WorkspaceAnalysis.FirstErrorAsync(project, compilation, default);
        return error?.Id;
    }

    [Test]
    public async Task An_Unawaited_Call_Is_Only_Reported_For_A_Source_Reference()
    {
        using var assembly = new MemoryStream();
        await Assert.That(CreateJob().Emit(assembly).Success).IsTrue();

        await Assert.That(Reported(MetadataReference.CreateFromImage(assembly.ToArray()))).IsEmpty();
        await Assert.That(Reported(JobSource)).IsEquivalentTo(["CS4014"]);

        static string[] Reported(MetadataReference job) => CSharpCompilation.Create("Tests", [SourceFile("Caller.cs", UnawaitedCall)],
                [.. ImpactReachabilityTests.References, job], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).Select(diagnostic => diagnostic.Id).ToArray();
    }

    [Test]
    [Arguments(UnawaitedCall, false)]
    [Arguments(UnawaitedCall, true)]
    [Arguments(UnawaitedCallInAsyncMethod, false)]
    [Arguments(UnawaitedCallInAsyncMethod, true)]
    public async Task Semantic_Workspace_Ignores_A_Promoted_Warning_For_An_Unawaited_Call(string code, bool cached)
    {
        await Assert.That(await FirstError([code], cached)).IsNull();
    }

    [Test]
    [Arguments("class Broken { int Value = \"text\"; public int Read() => Value; }", "CS0029", false)]
    [Arguments("class Broken { int Value = \"text\"; public int Read() => Value; }", "CS0029", true)]
    [Arguments("class Broken { public int Read() => ((string?)null).Length; }", "CS8602", false)]
    [Arguments("class Broken { public int Read() => ((string?)null).Length; }", "CS8602", true)]
    public async Task Semantic_Workspace_Keeps_Other_Errors_Beside_An_Unawaited_Call(string broken, string id, bool cached)
    {
        await Assert.That(await FirstError([UnawaitedCall + broken], cached)).IsEqualTo(id);
        await Assert.That(await FirstError([UnawaitedCall, broken], cached)).IsEqualTo(id);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Semantic_Workspace_Applies_Suppressors_Beside_An_Unawaited_Call(bool cached)
    {
        const string code = UnawaitedCall + "public class Context { public string Rows { get; set; } }";
        await Assert.That(await FirstError([code], cached)).IsEqualTo("CS8618");
        await Assert.That(await FirstError([code], cached, new UninitializedPropertySuppressor())).IsNull();
    }

    private sealed class UninitializedPropertySuppressor : DiagnosticSuppressor
    {
        private static readonly SuppressionDescriptor Descriptor = new("TEST0001", "CS8618", "The framework sets the property.");

        public override System.Collections.Immutable.ImmutableArray<SuppressionDescriptor> SupportedSuppressions => [Descriptor];

        public override void ReportSuppressions(SuppressionAnalysisContext context)
        {
            foreach (var diagnostic in context.ReportedDiagnostics)
            {
                context.ReportSuppression(Suppression.Create(Descriptor, diagnostic));
            }
        }
    }

    [Test]
    public async Task Restore_Warnings_Are_Read_From_The_Evaluated_Assets_File_Unless_It_Changed_During_The_Load()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "src", "App.csproj");
            // The restore directory is not a parent of the project or its intermediate output.
            var assets = Path.Combine(directory.CreateSubdirectory("restore").FullName, "project.assets.json");
            await File.WriteAllTextAsync(assets, System.Text.Json.JsonSerializer.Serialize(new
            {
                project = new { restore = new { projectPath = path } },
                logs = new[] { new { level = "Warning", message = "Will not be pruned." } }
            }));
            var written = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(assets, written);
            // Another project listed first must not hide the match.
            var unrelated = Path.Combine(directory.FullName, "unrelated.json");
            await File.WriteAllTextAsync(unrelated, "invalid");
            (string, IEnumerable<string>)[] projects = [(Path.Combine(directory.FullName, "Other.csproj"), [unrelated]), (path, [assets])];
            var failure = $"Msbuild failed when processing the file '{path}' with message: Will not be pruned.";
            await Assert.That(WorkspaceAnalysis.IsRestoreWarning(failure, projects, written.AddHours(1))).IsTrue();
            await Assert.That(WorkspaceAnalysis.IsRestoreWarning(failure, projects, written.AddHours(-1))).IsFalse();

            // A project outside the repository has no evaluated path, only its intermediate assembly.
            var assembly = Path.Combine(directory.FullName, "restore", "Debug", "net10.0", "App.dll");
            (string, IEnumerable<string>)[] external = [(path, WorkspaceAnalysis.Above(assembly))];
            await Assert.That(WorkspaceAnalysis.IsRestoreWarning(failure, external, written.AddHours(1))).IsTrue();
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Application_Edit_Explains_Which_Member_Kept_A_Test()
    {
        const string app = "class Price { public static int Get() => 1; }";
        var source = new SourceImpact();
        source.Compare(app, app.Replace("=> 1", "=> 2"));
        Index(source, TestStubs + app + Suite.Replace("void Other() { }", "void Other() { Helper(); }"));
        var planner = new TestPlanner([SuiteProject], new(), [new Selection(SuiteProject.Path, true, "App.cs", [])], [],
            ["App.cs"], source, false, pruneSemantic: true);
        await Assert.That(planner.Reason(SuiteProject, SuiteTest("Other"), [])).IsNull();
        await Assert.That(planner.Reason(SuiteProject, SuiteTest("Async"), []))
            .IsEqualTo("App.cs (cannot follow every call in Shop.OrderTests::Async)");
        await Assert.That(planner.Reason(SuiteProject, SuiteTest("Async"), [], sharedSetup: true))
            .Contains("a hook, constructor, data source or dispatched member");
    }

    [Test]
    public async Task Semantic_Test_Edit_Loads_Dependent_Suites_And_Their_Transitive_References()
    {
        var leaf = new ProjectInfo("Leaf.csproj") { IsTest = true, Inputs = { "Test.cs" }, References = { "Helper.csproj" } };
        var consumer = new ProjectInfo("Consumer.csproj") { IsTest = true, References = { leaf.Path } };
        var unrelated = new ProjectInfo("Other.csproj") { IsTest = true };
        ProjectInfo[] projects = [leaf, consumer, unrelated, new("Helper.csproj") { References = { "Lib.csproj" } }, new("Lib.csproj")];
        string[] changes = ["Test.cs"];
        var plan = Impact.Analyze(projects, new ImpactConfig(), changes);

        var all = WorkspaceAnalysis.ProjectsInScope(projects, projects, plan, changes);
        await Assert.That(all.Select(p => p.Path)).IsEquivalentTo([leaf.Path, consumer.Path, "Helper.csproj", "Lib.csproj"]);
        var host = WorkspaceAnalysis.ProjectsInScope(projects, [leaf], plan, changes);
        await Assert.That(host.Select(p => p.Path)).IsEquivalentTo([leaf.Path, "Helper.csproj", "Lib.csproj"]);
        await Assert.That(WorkspaceAnalysis.ProjectsInScope(projects, [unrelated], plan, changes)).IsEmpty();
    }

    [Test]
    public async Task Semantic_Shared_Application_Source_Keeps_Potential_Callers_Outside_The_Build_Plan()
    {
        ProjectInfo[] projects =
        [
            new("Tests.csproj") { IsTest = true, Inputs = { "Shared.cs" } },
            new("App.csproj") { Inputs = { "Shared.cs" } },
            new("Other.csproj") { IsTest = true }
        ];
        string[] changes = ["Shared.cs"];
        var plan = Impact.Analyze(projects, new ImpactConfig(), changes);
        var scope = WorkspaceAnalysis.ProjectsInScope(projects, projects, plan, changes);
        await Assert.That(scope.Select(p => p.Path)).IsEquivalentTo(["Tests.csproj", "Other.csproj"]);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Watch_Ignores_Cache_Publication_But_Refreshes_For_Repository_Inputs(bool absolute)
    {
        var root = Path.Combine(Path.GetTempPath(), "checkout");
        var location = Path.Combine("local", ".impact-cache");
        var refresh = Tooling.WatchFilter(root, absolute ? Path.Combine(root, location) : location);
        var cache = Path.Combine(location, CacheFile.Digest(root));
        var baseline = Path.Combine(cache, "v2", "variant", "baseline.bin");
        var temp = baseline + ".1234";
        var source = Path.Combine("src", "Shop.cs");

        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Created, root, location))).IsFalse();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Created, root, cache))).IsFalse();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Created, root, temp))).IsFalse();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Changed, root, temp))).IsFalse();
        await Assert.That(refresh(new RenamedEventArgs(WatcherChangeTypes.Renamed, root, baseline, temp))).IsFalse();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Deleted, root, temp))).IsFalse();

        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Changed, root, source))).IsTrue();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Changed, root,
            Path.Combine(location + "-src", "Shop.cs")))).IsTrue();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Changed, root,
            Path.Combine(cache + "-src", "Shop.cs")))).IsTrue();
        await Assert.That(refresh(new RenamedEventArgs(WatcherChangeTypes.Renamed, root, temp, source))).IsTrue();
        await Assert.That(refresh(new RenamedEventArgs(WatcherChangeTypes.Renamed, root, source, temp))).IsTrue();
    }

    [Test]
    public async Task Watch_With_Repository_As_Cache_Location_Still_Observes_Source_Edits()
    {
        var root = Path.Combine(Path.GetTempPath(), "checkout");
        var refresh = Tooling.WatchFilter(root, ".");
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Changed, root, "Shop.cs"))).IsTrue();
        await Assert.That(refresh(new FileSystemEventArgs(WatcherChangeTypes.Created, root,
            Path.Combine(CacheFile.Digest(root), "v2", "baseline.bin")))).IsFalse();
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    [Test]
    public async Task Overlapping_Shadow_Publications_Serialize_Timestamps_Until_The_Result_Is_Visible()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            directory.CreateSubdirectory("history");
            var clock = new FixedClock();
            var token = TestContext.Current!.CancellationToken;
            var successPath = Path.Combine(directory.FullName, "success");
            Task<HistoryPublication> pendingMiss;
            DateTimeOffset successTime;
            bool blocked;
            using (var success = await HistoryPublication.AcquireAsync(directory.FullName, clock, token))
            {
                // Pause after assigning the first timestamp, before publishing the result.
                successTime = success.Timestamp;
                pendingMiss = HistoryPublication.AcquireAsync(directory.FullName, clock, token);
                blocked = !pendingMiss.IsCompleted;
                await File.WriteAllTextAsync(successPath, "verified", token);
            }

            using var miss = await pendingMiss;
            await Assert.That(blocked).IsTrue();
            await Assert.That(miss.Timestamp).IsGreaterThan(successTime);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Deferred_Outcomes_Count_One_Selectable_Id_And_Keep_Child_Failure()
    {
        var results = Engine.Services.ImpactSession.Aggregate([
            (new ImpactOutcome("rows", false, true, 12), false),
            (new ImpactOutcome("rows", false, true, 3), true),
            (new ImpactOutcome("rows", true, true, 5), true),
            (new ImpactOutcome("skip", false, false, 0, Skipped: true), false),
            (new ImpactOutcome("variants", false, true, 12), false),
            (new ImpactOutcome("variants", false, true, 5), true)
        ], ["rows"]);
        await Assert.That(results.Length).IsEqualTo(3);
        await Assert.That(results[2].Milliseconds).IsEqualTo(17);
        await Assert.That(results[0].Failed).IsTrue();
        await Assert.That(results[0].Excluded).IsTrue();
        await Assert.That(results[0].Milliseconds).IsEqualTo(8);
        await Assert.That(results[1].Skipped).IsTrue();
    }

    [Test]
    public async Task Static_Test_Class_Constructor_Reaching_A_Change_Is_Shared_Setup()
    {
        const string before = """
            namespace TUnit.Core { class TestAttribute : System.Attribute { } }
            class Tests
            {
                static Tests() { Prepare(); }
                static void Prepare() { }
                [TUnit.Core.Test] public void Run() { }
            }
            """;
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        var helper = new SourceImpact();
        await Assert.That(helper.Compare(before, before.Replace("void Prepare() { }", "void Prepare() { _ = 1; }"))).IsTrue();
        Index(helper, before);
        var test = new SourceImpact();
        await Assert.That(test.Compare(before, before.Replace("void Run() { }", "void Run() { _ = 1; }"))).IsTrue();
        Index(test, before);

        await Assert.That(helper.SetupMayReachChange(project)).IsTrue();
        await Assert.That(test.SetupMayReachChange(project)).IsFalse();
    }

    [Test]
    [Arguments("(int x, int y) = new Pair();")]
    [Arguments("((int x, int y), int z) = (new Pair(), 0);")]
    [Arguments("foreach ((int x, int y) in new[] { new Pair() }) { }")]
    [Arguments("foreach (int item in new[] { new Wrapped() }) { }")]
    public async Task Deconstruction_And_Foreach_Reach_Element_Conversion_Helper(string statement)
    {
        var before = """
            struct Wrapped
            {
                public static implicit operator int(Wrapped value) => ConvertValue();
                static int ConvertValue() => 1;
            }
            class Pair
            {
                public void Deconstruct(out Wrapped x, out int y) { x = default; y = 0; }
            }
            class Caller
            {
                void Run() { STATEMENT }
                void Plain() { var (x, y) = new Pair(); }
            }
            """.Replace("STATEMENT", statement);
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Caller::Run")).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Run", SuiteProject)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Plain", SuiteProject)).IsFalse();
    }

    [Test]
    [Arguments("var (x, y) = new Pair();")]
    [Arguments("var ((x, y), z) = (new Pair(), 0);")]
    public async Task Deconstruction_Reaches_Changed_Helper(string statement)
    {
        var before = """
            class Pair
            {
                public void Deconstruct(out int x, out int y) { x = Value(); y = 0; }
                int Value() => 1;
            }
            class Caller { void Run() { STATEMENT } }
            """.Replace("STATEMENT", statement);
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Caller::Run")).IsTrue();
    }

    [Test]
    [Arguments("$\"{1}\"")]
    [Arguments("$\"{1}\" + $\"{2}\"")]
    public async Task Interpolated_String_Reaches_Handler_Constructor_Helper(string expression)
    {
        var before = """
            [System.Runtime.CompilerServices.InterpolatedStringHandler]
            public ref struct Handler
            {
                public Handler(int literalLength, int formattedCount) { Prepare(); }
                static void Prepare() { }
                public void AppendFormatted(int value) { }
            }
            class Caller
            {
                void Log(Handler handler) { }
                void Run() { Log(EXPRESSION); }
                string Plain(int value) => $"{value}";
            }
            """.Replace("EXPRESSION", expression);
        var after = before.Replace("void Prepare() { }", "void Prepare() { _ = 1; }");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        await Assert.That(impact.CallsReachChange("Caller::Run", project)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Plain", project)).IsFalse();
    }

    [Test]
    [Arguments("Count")]
    [Arguments("Length")]
    public async Task Collection_Spread_Reaches_Inherited_Size_Helper(string property)
    {
        var before = """
            class Sized
            {
                public int SIZE => Measure();
                int Measure() => 1;
            }
            class Bag : Sized, System.Collections.Generic.IEnumerable<int>
            {
                public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield return 1; }
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            class Caller
            {
                int[] Run() => [..new Bag()];
                Bag Plain() => new Bag();
                int[] Copy(int[] values) => [..values];
            }
            """.Replace("SIZE", property);
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.CallsReachChange("Caller::Run", SuiteProject)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Plain", SuiteProject)).IsFalse();
        await Assert.That(impact.CallsReachChange("Caller::Copy", SuiteProject)).IsFalse();
    }

    [Test]
    [Arguments("Bag", "PrepareConstructor")]
    [Arguments("Built", "PrepareBuilder")]
    public async Task Collection_Expression_Reaches_Construction_Helper(string collection, string helper)
    {
        const string before = """
            class Bag : System.Collections.IEnumerable
            {
                public Bag() { PrepareConstructor(); }
                static void PrepareConstructor() { }
                public System.Collections.IEnumerator GetEnumerator() => throw null;
            }
            [System.Runtime.CompilerServices.CollectionBuilder(typeof(Builder), "Create")]
            class Built : System.Collections.Generic.IEnumerable<int>
            {
                public System.Collections.Generic.IEnumerator<int> GetEnumerator() => throw null;
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            static class Builder
            {
                public static Built Create(System.ReadOnlySpan<int> items) { PrepareBuilder(); return new Built(); }
                static void PrepareBuilder() { }
            }
            class Caller
            {
                void Bag() { Bag values = []; }
                void Built() { Built values = [1]; }
                void Plain() { int[] values = []; }
                T Generic<T>() where T : System.Collections.IEnumerable, new() => [];
            }
            """;
        var after = before.Replace($"void {helper}() {{ }}", $"void {helper}() {{ _ = 1; }}");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        await Assert.That(impact.ReachesChange("Caller::" + collection)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::" + collection, project)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Generic", project)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Plain", project)).IsFalse();
    }

    [Test]
    [Arguments("buffer?[0]", "Index")]
    [Arguments("buffer[^1]", "Length")]
    [Arguments("buffer?[^1]", "Length")]
    [Arguments("buffer[1..^1]", "Length")]
    [Arguments("buffer[1..^1]", "Slice")]
    [Arguments("buffer[i]", "Length")]
    [Arguments("buffer is [1]", "Index")]
    [Arguments("buffer is [1]", "Length")]
    [Arguments("buffer is [.. var rest]", "Slice")]
    public async Task Buffer_Access_Reaches_Changed_Helper(string expression, string member)
    {
        var before = """
            class Buffer
            {
                public int Length => ReadLength();
                public int this[int i] => ReadIndex();
                public Buffer Slice(int start, int count) { _ = ReadSlice(); return this; }
                int ReadLength() => 1;
                int ReadIndex() => 1;
                int ReadSlice() => 1;
            }
            class Caller { void Run(Buffer buffer, System.Index i) { _ = EXPRESSION; } }
            """.Replace("EXPRESSION", expression);
        var after = before.Replace($"int Read{member}() => 1", $"int Read{member}() => 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        await Assert.That(impact.CallsReachChange("Caller::Run", project)).IsTrue();
    }

    [Test]
    public async Task Nameof_And_Builtin_Index_Are_Not_Run_Time_Calls()
    {
        const string before = """
            class Caller
            {
                string Name() => nameof(Caller);
                int First(int[] values) => values[0];
                int Dynamic() { dynamic values = 1; return values[0]; }
                int Plain() => Seed();
                int Seed() => 1;
            }
            """;
        var after = before.Replace("int Seed() => 1", "int Seed() => 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        // nameof and builtin indexing cannot call user code, so neither taints its caller.
        await Assert.That(impact.CallsReachChange("Caller::Name", project)).IsFalse();
        await Assert.That(impact.CallsReachChange("Caller::First", project)).IsFalse();
        // A dynamic receiver still binds at run time, and the changed helper is reached.
        await Assert.That(impact.CallsReachChange("Caller::Dynamic", project)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Plain", project)).IsTrue();
    }

    [Test]
    public async Task Escaped_Nameof_And_Dynamic_Element_Arrays_Keep_Their_Right_Binding()
    {
        const string before = """
            class Caller
            {
                static int Seed() => 1;
                int Escaped() { dynamic @nameof = (System.Func<dynamic, int>)(value => 1); return @nameof(1); }
                int DynamicArray(dynamic[] values) => values[0];
                T GenericArray<T>(T[] values) => values[0];
                int DynamicReceiver() { dynamic values = 1; return values[0]; }
                int Plain(int[] values) => values[0];
            }
            """;
        var after = before.Replace("static int Seed() => 1", "static int Seed() => 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        // An @nameof identifier can invoke a real callable through a dynamic argument, and
        // array reads over dynamic or type-parameter elements are still plain array reads.
        await Assert.That(impact.CallsReachChange("Caller::Escaped", project)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::DynamicArray", project)).IsFalse();
        await Assert.That(impact.CallsReachChange("Caller::GenericArray", project)).IsFalse();
        // A dynamic receiver is still a run-time access, and a plain array read stays clean.
        await Assert.That(impact.CallsReachChange("Caller::DynamicReceiver", project)).IsTrue();
        await Assert.That(impact.CallsReachChange("Caller::Plain", project)).IsFalse();
    }

    [Test]
    [Arguments("==", "Equal")]
    [Arguments("!=", "Different")]
    public async Task Tuple_Comparison_Keeps_Suite_When_Element_Operator_Helper_Changes(string comparison, string helper)
    {
        var before = Suite.Replace("Helper();", $"_ = (new Value(), 0) {comparison} (new Value(), 0);") + """
            struct Value
            {
                public static bool operator ==(Value a, Value b) => Equal();
                public static bool operator !=(Value a, Value b) => Different();
                static bool Equal() => true;
                static bool Different() => true;
            }
            """;
        var after = before.Replace($"{helper}() => true", $"{helper}() => false");
        var (_, selected) = PlanSuite(before, after);
        await Assert.That(selected).IsEquivalentTo(["<project>"]);
    }

    [Test]
    [Arguments("(Wrapped, int) source = (default, 0); (int, int) target = source;", "Unwrap")]
    [Arguments("Wrapped value = default; value += 1;", "Wrap")]
    [Arguments("(Wrapped, int) source = (default, 0); var target = ((long, int))source;", "ToLong")]
    [Arguments("(Wrapped, int) source = (default, 0); var target = checked(((long, int))source);", "CheckedLong")]
    public async Task Compiler_Inserted_Conversions_Keep_Project_Selection(string statement, string helper)
    {
        var before = Suite.Replace("Helper();", statement) + """
            struct Wrapped
            {
                public static implicit operator int(Wrapped value) => Unwrap();
                public static implicit operator Wrapped(int value) => Wrap();
                public static int operator +(Wrapped value, int amount) => amount;
                public static explicit operator long(Wrapped value) => ToLong();
                public static explicit operator checked long(Wrapped value) => CheckedLong();
                static int Unwrap() => default;
                static Wrapped Wrap() => default;
                static long ToLong() => default;
                static long CheckedLong() => default;
            }
            """;
        var after = before.Replace($"{helper}() => default", $"{helper}() => throw new System.Exception()");
        var (_, selected) = PlanSuite(before, after);
        await Assert.That(selected).IsEquivalentTo(["<project>"]);
    }

    [Test]
    [Arguments("IsTrue")]
    [Arguments("IsFalse")]
    public async Task Truth_Operator_Reaching_A_Change_Is_Shared_Setup(string helper)
    {
        const string before = """
            class Flag
            {
                public static bool operator true(Flag f) => IsTrue();
                public static bool operator false(Flag f) => IsFalse();
                public static Flag operator &(Flag a, Flag b) => a;
                static bool IsTrue() => true;
                static bool IsFalse() => true;
            }
            class Caller { void Run(Flag f) { if (f) { } _ = f && f; } }
            """;
        var after = before.Replace($"{helper}() => true", $"{helper}() => false");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        await Assert.That(impact.SetupMayReachChange(project)).IsTrue();
    }

    [Test]
    public async Task Implicit_Disposal_Prevents_Pruning()
    {
        const string before = """
            class Resource : System.IDisposable
            {
                public Resource() { }
                public void Dispose() => Check();
                int Check() => 1;
            }
            class Caller { void Run() { using var resource = new Resource(); } }
            """;
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Caller::Run")).IsNull();
    }

    [Test]
    public async Task Implicit_Construction_Can_Trigger_Static_Side_Effects()
    {
        const string before = """
            static class Registry { public static int Value; }
            class Widget
            {
                static Widget() { Registry.Value = Calculate(); }
                static int Calculate() => 1;
            }
            class Caller
            {
                public int Run() { _ = new Widget(); return Registry.Value; }
            }
            """;
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Caller::Run")).IsTrue();
    }

    [Test]
    public async Task Inferred_Resources_Follow_Chained_References_And_Cannot_Exclude_Tests()
    {
        var config = new ImpactConfig();
        var test = new ProjectInfo("Test.csproj") { IsTest = true };
        ProjectInfo[] projects = [new("Worker.csproj") { Inputs = { "Worker.cs" } }, new("Api.csproj"), test];
        ServiceDiscovery.AddHost(config, projects, "Host.cs", """
            var bus = builder.AddRabbitMQ("bus");
            var worker = builder.AddProject<Projects.Worker>("worker");
            var api = builder.AddProject<Projects.Api>("api");
            api.WithReference(bus).WaitFor(worker);
            """);
        HashSet<string> active = [];
        Impact.Analyze(projects, config, ["Worker.cs"], active);
        await Assert.That(active).Contains("api");
        var planner = new TestPlanner(projects, config, [], [], ["Other.cs"], new(), false);
        var node = new ImpactTest("id", "Suite", "Run", new() { ["Resource"] = ["api"] });
        await Assert.That(planner.Reason(test, node, [])).IsNotNull();
    }

    [Test]
    public async Task Reading_Static_Readonly_Field_Reaches_Declaring_Type_Initializer()
    {
        var before = Suite.Replace("Helper();", "_ = Cache.Value;")
            .Replace("void Other() { }", "void Other() { _ = Cache.Constant; }") + """
            static class Cache
            {
                public static readonly int Value;
                public const int Constant = 0;
                static Cache() { Value = Calculate(); }
                static int Calculate() => 1;
            }
            """;
        var (source, selected) = PlanSuite(before, before.Replace("=> 1", "=> 2"));
        await Assert.That(source.ReachesChange("Shop.OrderTests::Totals")).IsTrue();
        await Assert.That(selected).IsEquivalentTo(["Totals"]);
    }

    [Test]
    public async Task Constructor_And_Static_Field_Initializers_Are_Calls()
    {
        const string before = """
            class Widget
            {
                static int Calculate() => 1;
                int value = Calculate();
                static int cached = Calculate();
                public Widget() { }
                public static int Read() => 0;
                public static Widget Create() => new Widget();
            }
            """;
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Widget::Create")).IsTrue();
        await Assert.That(impact.ReachesChange("Widget::Read")).IsTrue();
    }

    [Test]
    [Arguments("42", "int value")]
    [Arguments("{ 1, 42 }", "int key, int value")]
    public async Task Semantic_Graph_Follows_Collection_Initializer_Add(string element, string parameters)
    {
        var before = $$"""
            using System.Collections;
            class Bag : IEnumerable
            {
                public IEnumerator GetEnumerator() => null;
                public void Add({{parameters}}) { }
            }
            class Tests { void Check() { var bag = new Bag { {{element}} }; } }
            """;
        var after = before.Replace(") { }", ") { throw new System.Exception(); }");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Tests::Check")).IsTrue();
    }

    [Test]
    public async Task Semantic_Graph_Follows_Implicit_Conversions()
    {
        const string before = """
            class Price
            {
                public static Price Calculate() => new Price();
                public static implicit operator int(Price price) => ConvertPrice();
                private static int ConvertPrice() => 1;
            }
            class Tests { void Check() { int value = Price.Calculate(); } }
            """;
        var after = before.Replace("=> 1", "=> 2");
        var impact = new SourceImpact();
        await Assert.That(impact.Compare(before, after)).IsTrue();
        Index(impact, after);
        await Assert.That(impact.ReachesChange("Tests::Check")).IsTrue();
    }

    [Test]
    public async Task Setup_Detection_Recognizes_Aliases_And_Ignores_Text()
    {
        const string code = """
            using Setup = TUnit.Core.BeforeAttribute;
            namespace TUnit.Core { class BeforeAttribute : System.Attribute { } }
            class Fixture { [Setup] void Initialize() => Check(); void BeforeDataSource() => Check(); void Check() { } }
            """;
        var project = new ProjectInfo("Fixture.csproj") { Assemblies = { "Fixture" } };
        var source = new SourceImpact();
        await Assert.That(source.Compare(code, code.Replace("void Check() { }", "void Check() { _ = 1; }"))).IsTrue();
        Index(source, code);
        var cached = new SourceImpact();
        cached.Compare(code, code.Replace("void Check() { }", "void Check() { _ = 1; }"));
        cached.Merge(source.Snapshot());
        await Assert.That(cached.SetupMayReachChange(project)).IsTrue();

        var clean = new SourceImpact();
        var plain = code.Replace("[Setup] ", "");
        await Assert.That(clean.Compare(plain, plain.Replace("void Check() { }", "void Check() { _ = 1; }"))).IsTrue();
        Index(clean, plain);
        await Assert.That(clean.SetupMayReachChange(project)).IsFalse();
    }

    private const string TestStubs = """
        namespace TUnit.Core
        {
            class TestAttribute : System.Attribute { }
            class BeforeAttribute : System.Attribute { }
            class DependsOnAttribute : System.Attribute { public DependsOnAttribute(string name) { } }
        }
        """;

    private const string Suite = """
        namespace Shop
        {
            class OrderTests
            {
                [TUnit.Core.Test] public void Totals() { Helper(); System.Math.Abs(1); }
                [TUnit.Core.Test] public async System.Threading.Tasks.Task Async() { await System.Threading.Tasks.Task.Yield(); }
                [TUnit.Core.Test] public void Other() { }
                void Helper() { }
            }
        }
        """;

    private static readonly ProjectInfo SuiteProject = new("Tests.csproj") { Assemblies = { "Fixture" }, IsTest = true, Inputs = { "OrderTests.cs" } };

    private static ImpactTest SuiteTest(string method) => new("Shop.OrderTests." + method, "Shop.OrderTests", method, []);

    private static (SourceImpact Source, string[] Selected) PlanSuite(string before, string after)
    {
        var source = new SourceImpact();
        if (!source.Compare(before, after))
        {
            return (source, ["<imprecise>"]);
        }

        Index(source, TestStubs + after);
        var planner = new TestPlanner([SuiteProject], new(), [new Selection(SuiteProject.Path, true, "OrderTests.cs", [])], [],
            ["OrderTests.cs"], source, false, pruneSemantic: true);
        var testEdits = planner.OnlyTestSourcesChanged(SuiteProject) && !planner.SetupMayReachChange(SuiteProject, true);
        // Discovery only returns tests that still exist.
        var methods = new[] { "Totals", "Async", "Other", "Added" }.Where(m => after.Contains(" " + m + "()"));
        var selected = methods.Where(m => planner.Reason(SuiteProject, SuiteTest(m), [], false, testEdits) != null).ToArray();
        return (source, testEdits ? selected : ["<project>"]);
    }

    [Test]
    public async Task Added_Test_Selects_Only_Itself()
    {
        var after = Suite.Replace("void Helper() { }", "void Helper() { }\n[TUnit.Core.Test] public void Added() { System.Math.Abs(1); }");
        var (source, selected) = PlanSuite(Suite, after);
        await Assert.That(source.Changed).IsEquivalentTo(["Shop.OrderTests::Added"]);
        await Assert.That(selected).IsEquivalentTo(["Added"]);
    }

    [Test]
    public async Task Edited_Helper_Selects_Its_Callers_Only()
    {
        var (_, selected) = PlanSuite(Suite, Suite.Replace("void Helper() { }", "void Helper() { _ = 1; }"));
        await Assert.That(selected).IsEquivalentTo(["Totals"]);
    }

    [Test]
    public async Task Escaped_identifiers_match_manifest_and_call_keys()
    {
        var before = Suite.Replace("Helper();", "global::@class.@event.@return();") +
            "namespace @class { static class @event { public static void @return() { } } }";
        var (source, selected) = PlanSuite(before, before.Replace("@return() { }", "@return() { _ = 1; }"));
        await Assert.That(source.Changed).IsEquivalentTo(["class.event::return"]);
        await Assert.That(selected).IsEquivalentTo(["Totals"]);
    }

    [Test]
    public async Task Generic_method_groups_are_callback_entries()
    {
        var before = Suite.Replace("Helper();", "System.Threading.Tasks.Task.Run(Helper<int>);")
            .Replace("void Helper()", "static void Helper<T>()");
        var (_, selected) = PlanSuite(before, before.Replace("Helper<T>() { }", "Helper<T>() { _ = 1; }"));
        await Assert.That(selected).IsEquivalentTo(["<project>"]);
    }

    [Test]
    public async Task Primary_constructor_base_arguments_are_shared_setup()
    {
        var before = Suite.Replace("class OrderTests", "class Base(int n) { } class OrderTests() : Base(Configure())")
            .Replace("void Helper() { }", "void Helper() { } static int Configure() => 1;");
        var (_, selected) = PlanSuite(before, before.Replace("=> 1;", "=> 2;"));
        await Assert.That(selected).IsEquivalentTo(["<project>"]);
    }

    [Test]
    [Arguments("+=", "add")]
    [Arguments("-=", "remove")]
    public async Task Custom_event_accessors_reach_their_helpers(string operation, string accessor)
    {
        var publisher = "class Publisher { public event System.Action Changed { add { } remove { } } void OnChange() { } }"
            .Replace(accessor + " { }", accessor + " { OnChange(); }");
        var before = Suite.Replace("Helper(); System.Math.Abs(1);", $"var publisher = new Publisher(); publisher.Changed {operation} () => {{ }};") + publisher;
        var (source, selected) = PlanSuite(before, before.Replace("void OnChange() { }", "void OnChange() { _ = 1; }"));
        await Assert.That(source.Snapshot().Calls["Shop.OrderTests::Totals"]).Contains($"Publisher::{accessor}_Changed");
        await Assert.That(source.ReachesChange("Shop.OrderTests::Totals")).IsTrue();
        await Assert.That(selected).IsEquivalentTo(["Totals"]);
    }

    [Test]
    public async Task Referenced_module_initializers_survive_index_reuse_and_transitive_references()
    {
        const string app = """
            static class App
            {
                [System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Boot() => Check();
                static int Check() => 1;
                public static int Read() => 0;
            }
            """;
        var dependency = new SourceImpact();
        Index(dependency, app, "Application");
        var source = new SourceImpact();
        source.Compare(app, app.Replace("=> 1;", "=> 2;"));
        source.Merge(dependency.Snapshot());
        Index(source, TestStubs + Suite);
        var test = new ProjectInfo("Test.csproj") { IsTest = true, Assemblies = { "Fixture" }, References = { "Library.csproj" } };
        var library = new ProjectInfo("Library.csproj") { References = { "App.csproj" } };
        var application = new ProjectInfo("App.csproj") { Assemblies = { "Application" } };
        var planner = new TestPlanner([test, library, application, SuiteProject], new(), [], [], ["App.cs"], source, false, true);
        await Assert.That(planner.SetupMayReachChange(test, false)).IsTrue();
        await Assert.That(planner.SetupMayReachChange(SuiteProject, false)).IsFalse();
    }

    [Test]
    [Arguments("partial class Value", "public new int Pick() => 1;")]
    [Arguments("partial class Value", "[TUnit.Core.Test] public void Run() { }")]
    [Arguments("class Value : Base", "[TUnit.Core.Test] public void Run() { }")]
    public async Task Removing_Method_With_Possible_Inherited_Fallback_Keeps_Project_Selection(string declaration, string method)
    {
        // A different file can supply the base list for the partial declaration.
        var before = $"{declaration} {{ {method} }}";
        await Assert.That(new SourceImpact().Compare(before, before.Replace(method, ""))).IsFalse();
    }

    [Test]
    public async Task Removing_An_Overload_Selects_Callers_That_Rebind()
    {
        var before = Suite.Replace("Helper();", "Helper(1);")
            .Replace("void Helper() { }", "int Helper(int n) => 1; int Helper(long n) => 2;");
        var (_, selected) = PlanSuite(before, before.Replace("int Helper(int n) => 1;", ""));
        await Assert.That(selected).IsEquivalentTo(["Totals"]);
    }

    [Test]
    [Arguments("public static int Pick(this Value value) => 2;", false)]
    [Arguments("extension(Value value) { public int Pick() => 2; }", false)]
    [Arguments("public static int Other(this Value value) => 2;", true)]
    public async Task Removed_Instance_Method_Can_Rebind_To_An_Extension(string extension, bool precise)
    {
        const string before = "class Value { public int Pick() => 1; }";
        const string after = "class Value { }";
        var call = precise ? "Other" : "Pick";
        var code = after + " static class Extensions { " + extension + " }" +
            $" class Caller {{ int Run() => new Value().{call}(); }}";

        var source = new SourceImpact();
        await Assert.That(source.Compare(before, after)).IsTrue();
        Index(source, code);
        await Assert.That(source.Precise).IsEqualTo(precise);

        // Workspace analysis builds and caches the index independently of the Git diff.
        var part = new SourceImpact();
        Index(part, code);
        var cached = new SourceImpact();
        await Assert.That(cached.Compare(before, after)).IsTrue();
        await Assert.That(cached.Precise).IsTrue();
        cached.Merge(part.Snapshot());
        await Assert.That(cached.Precise).IsEqualTo(precise);
    }

    [Test]
    public async Task Removing_Statically_Imported_Overload_Keeps_Project_Selection()
    {
        const string method = "public static int Pick(int value) => 1;";
        const string before = """
            using static A;
            using static B;
            static class A { public static int Pick(int value) => 1; }
            static class B { public static int Pick(long value) => 2; }
            class Checks { int Run() => Pick(1); }
            """;
        // Pick(1) now calls B.Pick, so no current call points to A.Pick.
        await Assert.That(new SourceImpact().Compare(before, before.Replace(method, ""))).IsFalse();
        // The import can live in another file, including a global using.
        await Assert.That(new SourceImpact().Compare("static class A { " + method + " }", null)).IsFalse();
    }

    [Test]
    [Arguments("public static int Count(this int[] values) => 123;")]
    [Arguments("extension(int[] values) { public int Count() => 123; }")]
    public async Task Removing_Extensions_Keeps_Project_Selection_When_Calls_Can_Rebind(string member)
    {
        const string caller = "using System.Linq; class Checks { int Run() => new[] { 1 }.Count(); }";
        var before = caller + " static class LocalExtensions { " + member + " }";
        await Assert.That(new SourceImpact().Compare(before, before.Replace(member, ""))).IsFalse();
        await Assert.That(new SourceImpact().Compare(before, caller)).IsFalse();
        await Assert.That(new SourceImpact().Compare("static class LocalExtensions { " + member + " }", null)).IsFalse();
    }

    [Test]
    public async Task Coverage_Alone_Keeps_Calls_Rebound_To_A_New_Method()
    {
        const string before = "class Base { public int M() => 1; } class Derived : Base { }";
        const string after = "class Base { public int M() => 1; } class Derived : Base { public new int M() => 2; }";
        var source = new SourceImpact();
        await Assert.That(source.Compare(before, after)).IsTrue();
        Index(source, after + " namespace Shop { class OrderTests { int Totals() => new Derived().M(); } }");
        var planner = new TestPlanner([SuiteProject], new(), [new Selection(SuiteProject.Path, true, "Price.cs", [])],
            [], ["Price.cs"], source, coverage: true, semantic: false);
        var test = SuiteTest("Totals");
        var reason = planner.Reason(SuiteProject, test, new() { [test.Id] = ["Base::M"] }, canPrune: true);
        await Assert.That(reason).IsEqualTo("Call path to changed method");
    }

    [Test]
    public async Task Removed_Overload_Keeps_Tests_With_Recorded_Hits()
    {
        var source = new SourceImpact();
        const string before = "class Price { int Read(int n) => 1; int Read(long n) => 2; }";
        await Assert.That(source.Compare(before, before.Replace("int Read(int n) => 1;", ""))).IsTrue();
        var planner = new TestPlanner([SuiteProject], new(), [new Selection(SuiteProject.Path, true, "Price.cs", [])],
            [], ["Price.cs"], source, coverage: true, semantic: false);
        var test = SuiteTest("Totals");
        var reason = planner.Reason(SuiteProject, test, new() { [test.Id] = ["Price::Read"] }, canPrune: true);
        await Assert.That(reason).IsEqualTo("Observed Price::Read");
    }

    [Test]
    public async Task Removed_Test_Selects_No_Tests()
    {
        var (source, selected) = PlanSuite(Suite, Suite.Replace("[TUnit.Core.Test] public void Other() { }", ""));
        await Assert.That(source.Changed).IsEquivalentTo(["Shop.OrderTests::Other"]);
        await Assert.That(source.Precise).IsTrue();
        await Assert.That(selected).IsEmpty();
    }

    [Test]
    [Arguments("void Run() { _ = new Value(); }", true)]
    [Arguments("void Run() { _ = new Value(); }", false)]
    [Arguments("string Run() => typeof(Value).FullName;", true)]
    [Arguments("bool Run(object item) => item is Value;", false)]
    [Arguments("void Run(Value item) { }", true)]
    [Arguments("void Run() { }", false, "using Alias = Value;")]
    public async Task Type_Rebinding_Keeps_Project_Selection(string member, bool adding, string alias = "")
    {
        var caller = $$"""
            using External;
            namespace External { public class Value { public Value() => throw new System.Exception(); } }
            namespace Local
            {
                {{alias}}
                class Checks { {{member}} }
            }
            """;
        const string local = "namespace Local { class Value { public void Unused() { } } }";
        var source = new SourceImpact();
        await Assert.That(source.Compare(adding ? null : local, adding ? local : null)).IsTrue();
        await Assert.That(source.Precise).IsTrue();
        var part = new SourceImpact();
        Index(part, caller + (adding ? local : ""));
        source.Merge(part.Snapshot());
        await Assert.That(source.Precise).IsFalse();
    }

    [Test]
    public async Task Adding_Or_Removing_A_Type_Shadowing_An_Imported_Constructor_Keeps_Project_Selection()
    {
        const string before = """
            using External;
            namespace External { public class Value { } }
            class Checks { void Run() { _ = new Value(); } }
            """;
        const string added = """
            class Value
            {
                public Value() => throw new System.Exception();
                public void Unused() { }
            }
            """;
        await Assert.That(new SourceImpact().Compare(before, before + added)).IsFalse();
        await Assert.That(new SourceImpact().Compare(null, added)).IsFalse();
        await Assert.That(new SourceImpact().Compare(before + added, before)).IsFalse();
        await Assert.That(new SourceImpact().Compare(added, null)).IsFalse();
    }

    [Test]
    public async Task Added_And_Deleted_Test_Files_Are_Members()
    {
        var file = new SourceImpact();
        await Assert.That(file.Compare(null, Suite)).IsTrue();
        await Assert.That(file.Changed).Contains("Shop.OrderTests::Totals");
        var deleted = new SourceImpact();
        await Assert.That(deleted.Compare(Suite, null)).IsTrue();
        await Assert.That(deleted.Changed).Contains("Shop.OrderTests::Other");
        var added = new SourceImpact();
        await Assert.That(added.Compare(Suite, Suite.Replace("class OrderTests", "class NewTests { [TUnit.Core.Test] public void Fresh() { } } class OrderTests"))).IsTrue();
        await Assert.That(added.Changed).IsEquivalentTo(["Shop.NewTests::Fresh"]);
    }

    [Test]
    [Arguments("[TUnit.Core.Before] public void Setup() { }", "Removed hook")]
    [Arguments("class Hooks { [TUnit.Core.Before] public static void Setup() { } }", "Removed type with a hook")]
    [Arguments("public override string ToString() => \"\";", "Removed override")]
    public async Task Risky_Removals_Keep_Project_Selection(string member, string reason)
    {
        var before = Suite.Replace("void Helper() { }", "void Helper() { }\n" + member);
        var source = new SourceImpact();
        await Assert.That(source.Compare(before, Suite)).IsFalse().Because(reason);
    }

    [Test]
    [Arguments("[assembly: System.CLSCompliant(false)]\nclass A { }")]
    [Arguments("global using System.Linq;\nclass A { }")]
    [Arguments("partial class Existing { int value = 1; }")]
    [Arguments("enum Added { Changed } class Other { void Unused() { } }")]
    [Arguments("class Added { int Value => 2; void Unused() { } }")]
    [Arguments("class Added { int field = 2; void Unused() { } }")]
    [Arguments("class Added(int value) { void Unused() { } }")]
    [Arguments("class Outer { class Added { public Added() { } } void Unused() { } }")]
    public async Task Added_Files_That_Reach_Other_Code_Are_Imprecise(string file)
    {
        await Assert.That(new SourceImpact().Compare(null, file)).IsFalse();
    }

    [Test]
    [Arguments("[TUnit.Core.Before] public void Setup() => Helper();", "A hook calls the edited helper")]
    [Arguments("[TUnit.Core.DependsOn(nameof(Totals))] [TUnit.Core.Test] public void After() { }", "A test depends on the edited test")]
    [Arguments("static int counter;", "The test class has static mutable state")]
    [Arguments("System.Action Stored() => Helper;", "The edited helper is stored as a delegate")]
    public async Task Changes_Reached_Outside_Explicit_Calls_Keep_Project_Selection(string member, string reason)
    {
        var before = Suite.Replace("void Helper() { }", "void Helper() { }\n" + member);
        var edited = member.Contains("DependsOn") ? before.Replace("Helper(); System", "Helper(); _ = 1; System") : before.Replace("void Helper() { }", "void Helper() { _ = 1; }");
        var (_, selected) = PlanSuite(before, edited);
        await Assert.That(selected).IsEquivalentTo(["<project>"]).Because(reason);
    }

    [Test]
    public async Task Module_Initializer_And_Its_Callees_Keep_Project_Selection()
    {
        var before = Suite.Replace("void Helper() { }", "void Helper() { } static int Configure() => 1;");
        var added = before.Replace("static int Configure()", """
            [System.Runtime.CompilerServices.ModuleInitializer]
            internal static void Start() => Configure();
            static int Configure()
            """);
        var (_, startup) = PlanSuite(before, added);
        await Assert.That(startup).IsEquivalentTo(["<project>"]);
        var (_, helper) = PlanSuite(added, added.Replace("Configure() => 1;", "Configure() => 2;"));
        await Assert.That(helper).IsEquivalentTo(["<project>"]);
    }

    [Test]
    public async Task Only_the_generated_registrar_can_ignore_unknown_startup_calls()
    {
        const string app = "class Price { public static int Get() => 1; }";
        const string registrar = """
            [System.CodeDom.Compiler.GeneratedCode("TUnit", "1")]
            file static class TUnitInfrastructure
            {
                [System.Runtime.CompilerServices.ModuleInitializer]
                public static void Initialize() => Unknown.Run();
            }
            """;
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        bool RequiresSuite(string startup)
        {
            var source = new SourceImpact();
            source.Compare(app, app.Replace("=> 1", "=> 2"));
            Index(source, app + startup);
            return source.SetupMayReachChange(project, confined: false);
        }

        await Assert.That(RequiresSuite(registrar)).IsFalse();
        await Assert.That(RequiresSuite(registrar.Replace("\"TUnit\"", "\"AnotherTool\""))).IsTrue();
    }

    [Test]
    public async Task Application_Changes_Count_Hooks_That_Make_Unresolved_Calls()
    {
        const string app = "namespace Shop { class Pricing { public static int Price() => 1; } }";
        const string hooked = """
            namespace Shop
            {
                class OrderTests
                {
                    [TUnit.Core.Before] public void Start() => Host.Run();
                    [TUnit.Core.Test] public void Totals() { }
                }
            }
            """;
        var project = new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } };
        var source = new SourceImpact();
        await Assert.That(source.Compare(app, app.Replace("=> 1", "=> 2"))).IsTrue();
        // Host.Run does not resolve, so the hook's calls are unknown and it may reach Price at run time.
        Index(source, TestStubs + app + hooked);
        await Assert.That(source.SetupMayReachChange(project, confined: false)).IsTrue();

        var plain = new SourceImpact();
        plain.Compare(app, app.Replace("=> 1", "=> 2"));
        Index(plain, TestStubs + app + hooked.Replace("[TUnit.Core.Before] public void Start() => Host.Run();", ""));
        await Assert.That(plain.SetupMayReachChange(project, confined: false)).IsFalse();
    }

    [Test]
    [Arguments("only a comment", "", "", false)]
    [Arguments("a comment and a changed method", "class Other { void Run() { } }", "class Other { void Run() { Run(); } }", true)]
    [Arguments("a comment and a removed type", "class Other { }", "", true)]
    [Arguments("a comment and an added type", "", "class Other { }", true)]
    [Arguments("a comment and a file that cannot be compared", "#if A\nclass Other { }\n#endif", "#if B\nclass Other { }\n#endif", true)]
    [Arguments("a comment and a changed #nullable directive", "#nullable enable\nclass Other { }", "#nullable disable\nclass Other { }", true)]
    [Arguments("a comment and an analyzer input", null, null, true)]
    public async Task Hooks_That_Make_Unresolved_Calls_Only_Count_When_Something_Changed(string scenario, string? before, string? after, bool reaches)
    {
        const string app = "namespace Shop { class Pricing { public static int Price() => 1; } }";
        const string hooked = """
            namespace Shop
            {
                class OrderTests
                {
                    [TUnit.Core.Before] public void Start() => Host.Run();
                    [TUnit.Core.Test] public void Totals() { }
                }
            }
            """;
        var source = new SourceImpact();
        source.Read("Pricing.cs", app, "// note\n" + app, false);
        if (before == null)
        {
            source.ReadAnalyzerFile(".editorconfig", "");
        }
        else if (before != after)
        {
            source.Read("Other.cs", before, after, false);
        }

        Index(source, TestStubs + app + hooked + "\n" + after);
        // The comment keeps the whole edit precise, so the hook alone decides.
        await Assert.That(source.Precise).IsTrue().Because(scenario);
        await Assert.That(source.SetupMayReachChange(new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } }, confined: false)).IsEqualTo(reaches).Because(scenario);
    }

    [Test]
    [Arguments("a comment above the call", "    static int Price()", true)]
    [Arguments("a comment below the call", "    static int Log(", false)]
    public async Task A_Hook_Reaches_A_Call_Whose_Passed_Line_A_Comment_Moved(string scenario, string member, bool reaches)
    {
        const string app = "class Pricing\n{\n    static int Price() => Log();\n" +
            "    static int Log([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;\n" +
            "    [TUnit.Core.Before] void Start() => Price();\n}\n";
        var after = app.Replace(member, "    // note\n" + member);
        var source = new SourceImpact();
        source.Read("Pricing.cs", app, after, false);
        Index(source, after + TestStubs);
        var tree = CSharpSyntaxTree.ParseText(after + TestStubs);
        var compilation = CSharpCompilation.Create("Fixture", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        source.ResolveCallerLines("Pricing.cs", compilation.GetSemanticModel(tree));
        // Confined, so that only a followed call counts.
        await Assert.That(source.SetupMayReachChange(new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } })).IsEqualTo(reaches).Because(scenario);
    }

    [Test]
    public async Task A_Recording_Excludes_Tests_Despite_An_Unresolved_Shared_Hook()
    {
        const string app = "namespace App { public static class Price { public static int Read() => 1; } }";
        const string suite = """
            namespace Shop
            {
                class Hooks { [TUnit.Core.Before] public static void Setup() => System.Console.WriteLine(); }
                class OrderTests { [TUnit.Core.Test] public void Totals() => System.Console.WriteLine(); }
            }
            """;
        ProjectInfo[] projects = [new("App.csproj") { Assemblies = { "App" }, Sources = { "App.cs" }, Inputs = { "App.cs" } },
            new("Tests.csproj") { Assemblies = { "Fixture" }, IsTest = true, References = { "App.csproj" } }];
        var source = new SourceImpact();
        source.Read("App.cs", app, app.Replace("=> 1", "=> 2"), false);
        Index(source, TestStubs + app + suite);
        var planner = new TestPlanner(projects, new(), [new Selection("App.csproj", false, "App.cs", []), new Selection("Tests.csproj", true, "App.cs", [])],
            [], ["App.cs"], source, coverage: true, pruneSemantic: true);
        await Assert.That(planner.SetupMayReachChange(projects[1], false)).IsTrue();
        await Assert.That(planner.SetupMayReachChange(projects[1], false, recordedHooks: true)).IsFalse();
        await Assert.That(planner.CoversChanges(["App.csproj"], projects[1])).IsTrue();
        await Assert.That(planner.Observes(["App.Price::Read"])).IsTrue();
        await Assert.That(planner.MayLeaveProcess(projects[1])).IsFalse();

        // A test without recorded calls is only idle when the recording can say so.
        await Assert.That(Reason(idle: false)).IsNotNull();
        await Assert.That(Reason(idle: true)).IsNull();

        string? Reason(bool idle) => planner.Reason(projects[1], SuiteTest("Totals"), new() { ["Shop.OrderTests.Totals"] = [] }, canPrune: true, recordedIdle: idle);
    }

    [Test]
    public async Task A_Recording_Is_No_Evidence_When_The_Suite_Starts_A_Process()
    {
        var source = new SourceImpact();
        var compilation = CSharpCompilation.Create("Fixture",
            [CSharpSyntaxTree.ParseText("class Fixture { void Start() => System.Diagnostics.Process.Start(\"app\"); }")], ImpactReachabilityTests.References);
        source.Index(compilation.GetSemanticModel(compilation.SyntaxTrees[0]));
        ProjectInfo[] projects = [new("Helpers.csproj") { Assemblies = { "Fixture" } }, new("Tests.csproj") { Assemblies = { "Tests" }, IsTest = true, References = { "Helpers.csproj" } },
            new("Other.csproj") { Assemblies = { "Other" }, IsTest = true }];
        var planner = new TestPlanner(projects, new(), [], [], ["App.cs"], source, coverage: true);
        // A helper in a referenced project can start it too.
        await Assert.That(planner.MayLeaveProcess(projects[1])).IsTrue();
        await Assert.That(planner.MayLeaveProcess(projects[2])).IsFalse();
    }

    [Test]
    public async Task A_Recording_Does_Not_Judge_A_File_That_Only_A_Component_Claims()
    {
        const string app = "namespace App { public static class Price { public static int Read() => 1; } }";
        ProjectInfo[] projects = [new("App.csproj") { Sources = { "App.cs" }, Inputs = { "App.cs" } }, new("Tests.csproj") { IsTest = true, References = { "App.csproj" } }];
        var source = new SourceImpact();
        source.Read("App.cs", app, app.Replace("=> 1", "=> 2"), false);
        source.Read("web/app.ts", null, null, false);

        await Assert.That(Reason([])).IsNull();
        await Assert.That(Reason(["web"])).IsEqualTo("Unmarked test in a linked suite");

        string? Reason(string[] components) => new TestPlanner(projects, new(), [new Selection("Tests.csproj", true, "App.cs", []) { ActiveComponents = components }],
            [], ["App.cs", "web/app.ts"], source, coverage: true).Reason(projects[1], SuiteTest("Totals"), [], canPrune: true, recordedIdle: true);
    }

    [Test]
    public async Task An_Empty_Or_Damaged_Index_Is_Not_Called_Stale()
    {
        var root = Directory.CreateTempSubdirectory("impact-empty-index-");
        try
        {
            ProjectInfo[] projects = [new("Tests.csproj") { IsTest = true }];
            var index = new TestIndex(root.FullName, projects);
            await Assert.That(index.MissingReason(projects[0])).IsEqualTo("it has no index");
            await CacheFile.WriteAsync(Path.Combine(index.DirectoryFor(projects[0]), "manifest.bin"), new { Fingerprint = index.ManifestFingerprint(projects[0]), Tests = Array.Empty<object>() });
            await Assert.That(await index.LoadAsync(projects[0], false, false)).IsEmpty();
            await Assert.That(index.MissingReason(projects[0])).IsEqualTo("its index has no tests");

            index = new TestIndex(root.FullName, projects);
            await File.WriteAllTextAsync(Path.Combine(index.DirectoryFor(projects[0]), "manifest.bin"), "damaged");
            await Assert.That(await index.LoadAsync(projects[0], false, false)).IsNull();
            await Assert.That(index.MissingReason(projects[0])).IsEqualTo("its index cannot be read");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    public async Task Dynamic_Calls_Keep_A_Test_After_An_Unrelated_Edit()
    {
        var before = Suite.Replace("[TUnit.Core.Test] public void Other() { }", "[TUnit.Core.Test] public void Other() { dynamic value = 1; value.Run(); }");
        var (_, selected) = PlanSuite(before, before.Replace("void Helper() { }", "void Helper() { _ = 1; }"));
        await Assert.That(selected).IsEquivalentTo(["Totals", "Other"]);
    }

    private static void Index(SourceImpact impact, string code, string assembly = "Fixture")
    {
        var tree = CSharpSyntaxTree.ParseText(code);
        var compilation = CSharpCompilation.Create(assembly, [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        impact.Index(compilation.GetSemanticModel(tree));
    }

    [Test]
    public async Task Remote_Signals_Reach_Each_Owner_Across_Out_Of_Order_Cyclic_Links()
    {
        var map = new Engine.Services.ImpactTraceMap();
        map.Observe("worker", "billing");
        map.Link("worker", "queue");
        map.Link("queue", "worker");
        map.Register("api", "TestA");
        map.Register("web", "TestB");
        map.Link("queue", "api");
        map.Link("queue", "web");
        List<string> hits = [];
        map.Flush((test, signal) => hits.Add(test + "/" + signal));
        await Assert.That(hits).IsEquivalentTo(["TestA/service:billing", "TestB/service:billing"]);
    }

    [Test]
    public async Task Aspire_Local_Function_Calls_Keep_Separate_Roles_And_Dependencies()
    {
        var config = new ImpactConfig();
        ProjectInfo[] projects = [new("Api/Api.csproj") { Inputs = { "Api/Price.cs" } }];
        ServiceDiscovery.AddHost(config, projects, "Host/AppHost.cs", """
            var db = builder.AddPostgres("postgres");
            var api = AddRole("api").WithReference(db);
            var worker = AddRole("worker").WaitFor(api);

            IResourceBuilder<DotnetProjectResource> AddRole(string name)
            {
                return builder.AddDotnetProject(name, "../Api/Api.csproj");
            }

            class Other
            {
                void AddRole(string name) { }
                void Configure() { AddRole("unrelated"); }
            }
            """);

        await Assert.That(config.InferredComponents).IsEquivalentTo(["postgres", "api", "worker"]);
        await Assert.That(config.Components["api"].DependsOn).IsEquivalentTo(["postgres"]);
        await Assert.That(config.Components["worker"].DependsOn).IsEquivalentTo(["api"]);
        foreach (var role in new[] { "api", "worker" })
        {
            await Assert.That(config.Components[role].Projects).IsEquivalentTo(["Api/Api.csproj"]);
            await Assert.That(config.Components[role].Files).Contains("Host/AppHost.cs");
        }

        HashSet<string> active = [];
        Impact.Analyze(projects, config, ["Api/Price.cs"], active);
        await Assert.That(active).IsEquivalentTo(["api", "worker"]);
    }

    [Test]
    public async Task Aspire_Local_Function_Declared_Under_A_Case_Is_Visible_Throughout_The_Switch()
    {
        var config = new ImpactConfig();
        ServiceDiscovery.AddHost(config, [new("Api.csproj")], "Host.cs", """
            switch (mode)
            {
                case "api":
                    Role("api");
                    break;
                default:
                    Resource Role(string id) => builder.AddDotnetProject(id, "Api.csproj");
                    Role("worker");
                    break;
            }
            Role("outside");
            """);

        await Assert.That(config.Components.Keys).IsEquivalentTo(["api", "worker"]);
        await Assert.That(config.Components["worker"].Projects).IsEquivalentTo(["Api.csproj"]);
    }

    [Test]
    public async Task Aspire_Local_Functions_Require_A_Visible_Forwarder_And_Literal_Inputs()
    {
        var config = new ImpactConfig();
        ServiceDiscovery.AddHost(config, [new("Api.csproj")], "Host.cs", """
            void Configure()
            {
                Resource Role(string id) => builder.AddDotnetProject(id, "Api.csproj");
                Resource Dynamic(string id) => builder.AddDotnetProject(id, projectPath);
                Resource Other(string id) => builder.AddDotnetProject(otherName, "Api.csproj");
                Role("valid");
                Role(prefix + "computed");
                Role("invalid name");
                Dynamic("dynamic");
                Other("ignored");
                helper.Role("member");
            }
            void Unrelated() { Role("outside"); }
            """);

        await Assert.That(config.Components.Keys).IsEquivalentTo(["valid"]);
    }

    [Test]
    public async Task Aspire_Project_And_Worker_Dependencies_Are_Discovered_Without_Running_The_Host()
    {
        var config = new ImpactConfig();
        ProjectInfo[] projects = [new("Api/Api.csproj") { Inputs = { "Api/Price.cs" } }, new("Worker.csproj")];
        ServiceDiscovery.AddHost(config, projects, "Host/AppHost.cs", """
            var bus = builder.AddRabbitMQ("broker");
            var api = builder.AddDotnetProject("orders", "../Api/Api.csproj").WithReference(bus);
            builder.AddProject<Projects.Worker>("consumer").WithReference(bus).WaitFor(api);
            """);
        HashSet<string> active = [];
        Impact.Analyze(projects, config, ["Api/Price.cs"], active);
        await Assert.That(active).IsEquivalentTo(["orders", "consumer"]);
        HashSet<string> signals = [];
        ServiceDiscovery.AddSignals(signals, """
            broker.CreateSender("billing");
            migrationBuilder.AddColumn<int>(name: "Cost", table: "Orders");
            app.MapGet("/orders", Get);
            services.AddHostedService<BillingWorker>();
            """);
        await Assert.That(signals).Contains("Orders");
        await Assert.That(signals).Contains("billing");
        await Assert.That(signals).Contains("/orders");
        await Assert.That(signals).Contains("BillingWorker");
    }

    [Test]
    public async Task Contract_Changes_Match_Observed_Endpoints_And_Tables()
    {
        HashSet<string> signals = [];
        ContractSignals.Add(signals, "contracts/store.proto", "package\tshop; service Orders { rpc Place(Order) returns (Ack); }");
        ContractSignals.Add(signals, "openapi.yaml", "paths:\n  /orders/{id}:");
        ContractSignals.Add(signals, "migration.sql", "ALTER TABLE Orders ADD Discount INT");
        await Assert.That(signals).Contains("shop.Orders");
        await Assert.That(signals).Contains("/orders/{id}");
        await Assert.That(signals).Contains("Orders");
    }

    [Test]
    public async Task Partial_Recording_Cannot_Exclude_Tests_For_Shared_Sources()
    {
        ProjectInfo[] projects = [new("A.csproj") { Sources = { "Shared.cs" } },
            new("B.csproj") { Sources = { "Shared.cs" } }];
        var planner = new TestPlanner(projects, new(), [], [], ["Shared.cs"], new(), true, true);
        await Assert.That(planner.CoversChanges(["A.csproj"])).IsFalse();
        await Assert.That(planner.CoversChanges(["A.csproj", "B.csproj"])).IsTrue();
    }

    [Test]
    public async Task Central_Package_Edit_Preserves_Component_And_Test_File_Links()
    {
        const string file = "Directory.Packages.props";
        var config = new ImpactConfig { Components = { ["api"] = new Component { Files = [file], Tests = ["Test.csproj"] } } };
        ProjectInfo[] projects = [new("A.csproj"), new("Test.csproj"), new("Other.csproj") { Inputs = { file } }];
        HashSet<string> active = [];
        var build = Impact.Analyze(projects, config, [file], active, packageConsumers: new() { [file] = new(["A.csproj"], []) });
        await Assert.That(build.Select(s => s.Project)).IsEquivalentTo(["Test.csproj", "A.csproj"]);
        var planner = new TestPlanner(projects, config, build, active, [file], new(), false);
        var node = new ImpactTest("id", "Tests", "Run", new() { ["Files"] = [file] });
        await Assert.That(planner.Reason(projects[1], node, [])).IsEqualTo($"Files {file}");
    }

    [Test]
    public async Task Concurrent_Cache_Writes_Are_Atomic_And_Damaged_Entries_Are_Discarded()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "manifest.bin");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => CacheFile.WriteAsync(path, new[] { i, i })));
            var values = await CacheFile.ReadAsync<int[]>(path);
            await Assert.That(values![0]).IsEqualTo(values[1]);
            var data = await File.ReadAllBytesAsync(path);
            data[^1] ^= 1;
            await File.WriteAllBytesAsync(path, data);
            await Assert.That(await CacheFile.ReadAsync<int[]>(path)).IsNull();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.That(async () => await CacheFile.WriteAsync(path, data, cancelled.Token)).Throws<OperationCanceledException>();
            await Assert.That(directory.GetFiles().Length).IsEqualTo(1);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Compose_And_Upstream_Changes_Propagate_Through_Workers_To_Recorded_Signals()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "compose.yaml"), """
                x-template: &template
                  build: ./src
                services:
                  api:
                    <<: [*template, {build: ./ignored}]
                    environment: {OP: '<<'}
                  worker:
                    depends_on:
                      api:
                        condition: service_started
                """);
            var config = new ImpactConfig { ComposeFiles = ["compose.yaml"], Components =
            {
                ["api"] = new Component { Repositories = ["org/contracts"] },
                ["worker"] = new Component { Signals = ["orders.created"] }
            } };
            Compose.AddResources(config, directory.FullName);
            HashSet<string> active = [];
            var test = new ProjectInfo("Tests.csproj") { IsTest = true };
            Impact.Analyze([test], config, ["src/orders.proto"], active);
            await Assert.That(active).IsEquivalentTo(["api", "worker"]);
            active.Clear();
            Impact.Analyze([test], config, [], active, upstream: ["org/contracts"]);
            var planner = new TestPlanner([test], config, [], active, [], new(), false);
            var reason = planner.Reason(test, new("id", "Tests", "Run", []), new() { ["id"] = ["service:orders.created"] });
            await Assert.That(reason).IsEqualTo("Observed service:orders.created");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Test_Body_Selection_Keeps_Explicit_File_Links_And_Unknown_Calls()
    {
        var project = new ProjectInfo("Tests.csproj") { IsTest = true };
        var planner = new TestPlanner([project], new(), [], [], ["Smoke.cs"], new(), false, true);
        var test = new ImpactTest("id", "Tests", "Run", new() { ["Files"] = ["Smoke.cs"] });
        await Assert.That(planner.Reason(project, test, [], testEdits: true)).IsEqualTo("Files Smoke.cs");
        await Assert.That(planner.Reason(project, test with { Links = [] }, [], testEdits: true)).IsNotNull();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Deleted_File_That_Only_A_Component_Claims_Selects_The_Component(bool fallback)
    {
        string[] files = ["web/**"];
        var config = new ImpactConfig
        {
            Components = { ["web"] = new Component { Files = fallback ? [] : files, FallbackFiles = fallback ? files : [], Tests = ["Browser.csproj"] } }
        };
        ProjectInfo[] projects = [new("Api.csproj"), new("Browser.csproj") { IsTest = true }];
        var deleted = Impact.Analyze(projects, config, ["web/old.ts"], deletedFiles: ["web/old.ts"]);
        await Assert.That(deleted.Select(p => (p.Project, p.ComponentOnly))).IsEquivalentTo([("Browser.csproj", true)]);

        // Nothing claims the second file.
        var unclaimed = Impact.Analyze(projects, config, ["web/old.ts", "tools/old.sh"], deletedFiles: ["web/old.ts", "tools/old.sh"]);
        await Assert.That(unclaimed.Select(p => p.Reason)).IsEquivalentTo(["Full run (deleted tools/old.sh)", "Full run (deleted tools/old.sh)"]);
        // Nor can a component narrow the loss of a build file.
        var build = Impact.Analyze(projects, config, ["web/Old.props"], deletedFiles: ["web/Old.props"]);
        await Assert.That(build.Length).IsEqualTo(2);
    }

    [Test]
    public async Task Deleted_Project_Input_Selects_Its_Owner_And_Dependents()
    {
        ProjectInfo[] projects =
        [
            new("Api.csproj") { Inputs = { "src/Removed.cs" } },
            new("Api.Tests.csproj") { References = { "Api.csproj" }, IsTest = true },
            new("Other.Tests.csproj") { IsTest = true }
        ];
        var result = Impact.Analyze(projects, new(), ["src/Removed.cs"], deletedFiles: ["src/Removed.cs"]);
        await Assert.That(result.Select(r => r.Project)).IsEquivalentTo(["Api.csproj", "Api.Tests.csproj"]);
    }

    [Test]
    public async Task Deleted_File_No_Project_Used_Runs_Everything()
    {
        var result = Impact.Analyze([new("Api.csproj") { Inputs = { "src/Kept.cs" } }, new("Other.csproj")], new(),
            ["src/Kept.cs", "tools/old.sh"], deletedFiles: ["tools/old.sh"]);
        await Assert.That(result.Length).IsEqualTo(2);
        await Assert.That(result[0].Reason).IsEqualTo("Full run (deleted tools/old.sh)");
    }

    [Test]
    public async Task Ignored_Files_Do_Not_Widen_Selection()
    {
        var config = new ImpactConfig { Ignore = ["docs/**", "**/*.md"] };
        ProjectInfo[] projects = [new("Api.csproj") { Inputs = { "src/Api.cs" } }, new("Other.csproj")];

        var docsOnly = Impact.Analyze(projects, config, ["docs/guide.md", "README.md", "docs/old.md"], deletedFiles: ["docs/old.md"]);
        var mixed = Impact.Analyze(projects, config, ["docs/guide.md", "src/Api.cs"]);

        await Assert.That(docsOnly).IsEmpty();
        await Assert.That(mixed.Select(r => r.Project)).IsEquivalentTo(["Api.csproj"]);
    }

    [Test]
    public async Task Claimed_Files_Are_Never_Ignored()
    {
        var config = new ImpactConfig
        {
            Ignore = ["**/*.md", "**/*.props", "web/**"],
            Components = { ["web"] = new Component { Files = ["web/**"], Tests = ["E2E.csproj"] } }
        };
        ProjectInfo[] projects = [new("Api.csproj") { Inputs = { "src/Readme.md" } }, new("E2E.csproj"), new("Other.csproj")];

        var input = Impact.Analyze(projects, config, ["src/Readme.md"]);
        var component = Impact.Analyze(projects, config, ["web/app.tsx"]);
        var declared = Impact.Relevant(projects, config, ["notes/spec.md"], ["notes/spec.md"]);
        var build = Impact.Analyze(projects, config, ["Directory.Build.props"]);

        await Assert.That(input.Select(r => r.Project)).IsEquivalentTo(["Api.csproj"]);
        await Assert.That(component.Select(r => r.Project)).IsEquivalentTo(["E2E.csproj"]);
        await Assert.That(declared).IsEquivalentTo(["notes/spec.md"]);
        await Assert.That(build.Length).IsEqualTo(3);
    }

    [Test]
    public async Task Ignore_Rejects_Paths_Outside_The_Repository()
    {
        var config = new ImpactConfig { Ignore = ["../docs/**"] };
        await Assert.That(() => Impact.Analyze([new("Api.csproj")], config, ["README.md"])).Throws<InvalidDataException>();
    }

    [Test]
    public async Task Path_Identity_Follows_The_Platform()
    {
        var result = Impact.Analyze([new("Api.csproj") { Inputs = { "File.cs" } }, new("Other.csproj")], new(), ["file.cs"]);
        await Assert.That(result.Length).IsEqualTo(OperatingSystem.IsWindows() ? 1 : 2);
    }

    [Test]
    public async Task Framework_Scope_Requires_An_Isolated_Direct_Package_Change()
    {
        const string file = "Directory.Packages.props";
        var test = new ProjectInfo("Test.csproj")
        {
            Packages = { "A" },
            FrameworkPackages = { ["net10.0"] = new() { Framework = "net10.0", Packages = { "A" } } },
            Inputs = { "Test.cs" }
        };
        var library = new ProjectInfo("Library.csproj");
        var edit = new BuildInputs.PackageEdit([test.Path, library.Path], [new("a", "NET10.0")]);
        string[] Scope(params string[] changes) => Impact.Analyze([test, library], new(), changes,
            packageConsumers: new() { [file] = edit }).Single(s => s.Project == test.Path).TargetFrameworks;

        await Assert.That(Scope(file)).IsEquivalentTo(["net10.0"]);
        await Assert.That(Scope(file, "Test.cs")).IsEquivalentTo(["*"]);
        test.References.Add(library.Path);
        await Assert.That(Scope(file)).IsEquivalentTo(["*"]);
        test.References.Clear();
        test.FrameworkPackages.Clear();
        await Assert.That(Scope(file)).IsEquivalentTo(["*"]);
    }

    [Test]
    public async Task Framework_Condition_Must_Bound_The_Whole_Version_Edit()
    {
        const string xml = """<Project><ItemGroup Condition="'$(TargetFramework)' == 'net10.0'"><PackageVersion Include="A" Version="1"/></ItemGroup></Project>""";
        static string? Scope(string input) => BuildInputs.ChangedPackages(input, input.Replace("Version=\"1\"", "Version=\"2\"")).Single().Framework;

        await Assert.That(Scope(xml)).IsEqualTo("net10.0");
        await Assert.That(Scope(xml.Replace("net10.0'", "net10.0' Or '$(Configuration)' == 'Debug'"))).IsNull();
    }

    [Test]
    public async Task Package_Diff_Only_Narrows_Pure_Version_Changes()
    {
        const string xml = """<Project><ItemGroup><PackageVersion Include="A" Version="1"/><PackageVersion Include="B" Version="2"/></ItemGroup></Project>""";
        await Assert.That(BuildInputs.ChangedPackages(xml, xml.Replace("1", "3"))).IsEquivalentTo([new BuildInputs.PackageChange("A", null)]);
        await Assert.That(BuildInputs.ChangedPackages(xml, xml.Replace("1", "3").Replace("Include", "Update"))).IsEmpty();
    }

    [Test]
    public async Task Aspire_References_Propagate_To_Consumers()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "app.json"), """
                {"resources":{
                  "orders":{"type":"project.v0","path":"Orders.csproj"},
                  "web":{"type":"project.v0","path":"Web.csproj","env":{"api":"\u007borders.bindings.http.url}"}}
                }}
                """);
            var config = new ImpactConfig { AspireManifest = "app.json" };
            BuildInputs.AddAspireResources(config, directory.FullName);
            HashSet<string> active = [];
            Impact.Analyze([new("Orders.csproj") { Inputs = { "Order.cs" } }, new("Web.csproj")], config, ["Order.cs"], active);
            await Assert.That(active).IsEquivalentTo(["orders", "web"]);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Semantic_Graph_Follows_Method_Calls_And_Widens_On_Unknown_Bindings()
    {
        const string before = """
            namespace Store;
            class Price
            {
                int Calculate() => 12;
                int Helper() => Calculate();
                int Value => Calculate();
                int TestGetter() => Value + Other();
                int Test() => Helper();
                int Other() => 55;
                [System.Obsolete] int Unrelated() => Other();
                int Dynamic() => Missing();
            }
            """;
        var after = before.Replace("12", "42");
        var source = new SourceImpact();
        await Assert.That(source.Compare(before, after)).IsTrue();
        var tree = CSharpSyntaxTree.ParseText(after);
        var compilation = CSharpCompilation.Create("Test", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        source.Index(compilation.GetSemanticModel(tree));
        await Assert.That(source.ReachesChange("Store.Price::TestGetter")).IsTrue();
        await Assert.That(source.ReachesChange("Store.Price::Test")).IsTrue();
        await Assert.That(source.ReachesChange("Store.Price::Unrelated")).IsFalse();
        await Assert.That(source.ReachesChange("Store.Price::Dynamic")).IsNull();
        await Assert.That(source.Compare(before, before.Replace("Calculate", "Renamed"))).IsFalse();
    }

    [Test]
    public async Task Service_Observations_And_AlwaysRun_Add_Tests_Outside_The_Build_Graph()
    {
        var test = new ProjectInfo("Tests.csproj") { IsTest = true };
        var planner = new TestPlanner([test], new(), [], ["orders"], ["Order.cs"], new(), false);
        var node = new ImpactTest("id", "Tests", "Run", []);
        await Assert.That(planner.Reason(test, node, [])).IsNull();
        await Assert.That(planner.Reason(test, node, new() { ["id"] = ["service:orders"] })).IsEqualTo("Observed service:orders");
        node.Links["Always"] = ["true"];
        await Assert.That(planner.Reason(test, node, [])).IsEqualTo("AlwaysRun");
    }

    [Test]
    public async Task Generated_Identifiers_Escape_Paths_And_Reject_Collisions()
    {
        var code = Outputs.Generate([new("src/Store.Api.csproj")]);
        await Assert.That(Outputs.Generate([new("Path.csproj")])).Contains("class _Path");
        await Assert.That(code).Contains("class Store_Api");
        await Assert.That(code).Contains("src/Store.Api.csproj");
        await Assert.That(() => Outputs.Generate([new("a/Store.Api.csproj"), new("b/Store_Api.csproj")])).Throws<InvalidDataException>();
    }

    [Test]
    public async Task File_Links_Select_A_Test_Without_A_Project_Reference()
    {
        var project = new ProjectInfo("Tests.csproj") { IsTest = true };
        var planner = new TestPlanner([project], new(), [], [], ["sql/orders/001.sql"], new(), false);
        var migration = new ImpactTest("id", "Tests", "Migration", new() { ["Files"] = ["sql/**/*.sql"] });
        await Assert.That(planner.Reason(project, migration, [])).IsEqualTo("Files sql/**/*.sql");
        await Assert.That(planner.Reason(project, migration with { Links = [] }, [])).IsNull();
    }

    [Test]
    public async Task Empty_Changes_Only_Select_AlwaysRun()
    {
        var project = new ProjectInfo("Tests.csproj") { IsTest = true };
        var planner = new TestPlanner([project], new(), [], [], [], new(), false);
        var test = new ImpactTest("id", "Tests", "Smoke", new() { ["Type"] = ["Orders"] });
        await Assert.That(planner.Reason(project, test, [])).IsNull();
        test.Links["Always"] = ["true"];
        await Assert.That(planner.Reason(project, test, [])).IsEqualTo("AlwaysRun");
    }

    [Test]
    public async Task Graph_Does_Not_Embed_Raw_Project_Markup()
    {
        var graph = Outputs.Graph([new("</script><script>alert(1)</script>")], new(), []);
        await Assert.That(graph).DoesNotContain("<script>alert(1)");
    }
    [Test]
    public async Task Root_Compose_Build_Context_Activates_The_Service_Without_Owning_Every_File()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "compose.yaml"), """
                services:
                  api:
                    build: .
                """);
            var config = new ImpactConfig { ComposeFiles = ["compose.yaml"], Ignore = ["docs/**"] };
            Compose.AddResources(config, directory.FullName);
            await Assert.That(config.Components["api"].Files).DoesNotContain("**/*");

            var api = new ProjectInfo("src/Api/Api.csproj") { Inputs = { "src/Api/Program.cs" } };
            var tests = new ProjectInfo("tests/E2E/E2E.csproj") { IsTest = true };
            HashSet<string> active = [];
            var selected = Impact.Analyze([api, tests], config, ["src/Api/Program.cs"], active);
            await Assert.That(active).IsEquivalentTo(["api"]);
            await Assert.That(selected.Select(s => s.Project)).Contains("src/Api/Api.csproj");

            // Nothing owns a workflow file, so it still forces a full run.
            var unowned = Impact.Analyze([api, tests], config, [".github/workflows/ci.yml"]);
            await Assert.That(unowned).Count().IsEqualTo(2);
            await Assert.That(unowned.All(s => s.Reason.StartsWith("Full run", StringComparison.Ordinal))).IsTrue();

            // The root context does not stop an ignore glob from dropping a file.
            active.Clear();
            await Assert.That(Impact.Analyze([api, tests], config, ["docs/readme.md"], active)).IsEmpty();
            await Assert.That(active).IsEmpty();
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    [Arguments("&quot;")]
    [Arguments("&apos;")]
    [Arguments("`")]
    [Arguments("&#34;")]
    public async Task Environment_reads_in_xml_attributes_invalidate_caches(string quote)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var props = Path.Combine(directory.FullName, "Directory.Build.props");
            await File.WriteAllTextAsync(props, $"""
                <Project>
                  <ItemGroup Condition="$([System.Environment]::GetEnvironmentVariable({quote}BUILD_FLAVOR{quote})) == 'Release'" />
                </Project>
                """);
            var environment = new System.Collections.Hashtable { ["BUILD_FLAVOR"] = "Debug" };
            var before = EnvironmentDigest.Compute([props], environment);
            environment["BUILD_FLAVOR"] = "Release";
            await Assert.That(EnvironmentDigest.Compute([props], environment)).IsNotEqualTo(before);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Environment_Digest_Only_Hashes_Variables_That_Build_Files_Reference()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var props = Path.Combine(directory.FullName, "Directory.Build.props");
            await File.WriteAllTextAsync(props, """
                <Project>
                  <PropertyGroup Condition="'$(CI)' == 'true'">
                    <DefineConstants>$(DefineConstants);CI;$([System.Environment]::GetEnvironmentVariable('BUILD_FLAVOR'))</DefineConstants>
                  </PropertyGroup>
                </Project>
                """);
            System.Collections.Hashtable Env(params (string Name, string Value)[] values)
            {
                var table = new System.Collections.Hashtable();
                foreach (var (name, value) in values)
                {
                    table[name] = value;
                }

                return table;
            }

            var baseline = EnvironmentDigest.Compute([props], Env(("CI", "true"), ("PWD", "/a"), ("SHLVL", "1")));
            // Shell, session and dotnet host variables do not change the digest.
            await Assert.That(EnvironmentDigest.Compute([props], Env(("CI", "true"), ("PWD", "/b"), ("SHLVL", "2"),
                ("DOTNET_HOST_PATH", "/usr/bin/dotnet"), ("MSBuildSDKsPath", "/sdk")))).IsEqualTo(baseline);
            // Referenced variables do, including ones read through GetEnvironmentVariable.
            await Assert.That(EnvironmentDigest.Compute([props], Env(("CI", "false")))).IsNotEqualTo(baseline);
            await Assert.That(EnvironmentDigest.Compute([props], Env(("CI", "true"), ("BUILD_FLAVOR", "x")))).IsNotEqualTo(baseline);
            await Assert.That(EnvironmentDigest.Compute([props], Env(("CI", "true"), ("MSBUILDDISABLEFEATURESFROMVERSION", "17.10"))))
                .IsNotEqualTo(baseline);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Project_Reference_Order_Does_Not_Change_The_Cache_Key()
    {
        (string, IEnumerable<string>, bool)[] references = [("a", [], false), ("b", ["alias"], false)];

        var keys = WorkspaceAnalysis.ReferenceKeys(references).ToArray();

        await Assert.That(WorkspaceAnalysis.ReferenceKeys(references.AsEnumerable().Reverse()).SequenceEqual(keys)).IsTrue();
        await Assert.That(WorkspaceAnalysis.ReferenceKeys([("a", [], false), ("b", [], false)]).SequenceEqual(keys)).IsFalse();
    }

    [Test]
    public async Task Symbol_Level_Surface_Diff_Only_Rebinds_Files_Mentioning_Changed_Declaration()
    {
        // Issue #8201: adding a new public static method to a shared helper should only invalidate files mentioning the new name.
        var beforeTree = CSharpSyntaxTree.ParseText("namespace Lib; public static class Helper { public static int Add(int a, int b) => a + b; }", path: "Helper.cs");
        var afterTree = CSharpSyntaxTree.ParseText("namespace Lib; public static class Helper { public static int Add(int a, int b) => a + b; public static int Twice(int a) => a * 2; }", path: "Helper.cs");
        var consumerA = CSharpSyntaxTree.ParseText("namespace App; public static class ConsumerA { public static int Run() => Lib.Helper.Add(1, 2); }", path: "ConsumerA.cs");
        var consumerB = CSharpSyntaxTree.ParseText("namespace App; public static class ConsumerB { public static int Run() => Lib.Helper.Twice(2); }", path: "ConsumerB.cs");

        var oldSurface = WorkspaceCache.ExtractSurface(beforeTree, "old-surf", default);
        var newSurface = WorkspaceCache.ExtractSurface(afterTree, "new-surf", default);
        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["Helper.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: oldSurface)
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["Helper.cs"] = newSurface
            });

        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["Twice"]);
        await Assert.That(diff.ChangedBaseTypes).IsEmpty();

        // Index ConsumerA and ConsumerB in a compilation, then refresh with invalidatedNames = {"Twice"}.
        var compilation = CSharpCompilation.Create("App", [afterTree, consumerA, consumerB], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var hashes = WorkspaceAnalysis.HashFiles(compilation, default);
        var (initial, initialBound) = WorkspaceAnalysis.Refresh(compilation, null, hashes, default, reachable: true);
        await Assert.That(initialBound).IsEqualTo(3);

        var (_, rebound) = WorkspaceAnalysis.Refresh(compilation, initial, hashes, default, reachable: true,
            invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        // Only ConsumerB.cs mentions Twice; ConsumerA.cs (which calls Helper.Add) is reused without rebinding.
        await Assert.That(rebound).IsEqualTo(1);

        // When Helper.cs itself is also edited (different hash), Helper.cs + ConsumerB.cs rebind (2), ConsumerA.cs stays cached.
        var editedHashes = new Dictionary<string, string>(hashes) { ["Helper.cs"] = "changed-hash" };
        var (_, reboundWithEdit) = WorkspaceAnalysis.Refresh(compilation, initial, editedHashes, default, reachable: true,
            invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        await Assert.That(reboundWithEdit).IsEqualTo(2);
    }

    [Test]
    public async Task A_Changed_Constant_Invalidates_Constants_And_Enum_Values_That_Forward_It()
    {
        // ForwardedKey keeps its tokens when ResourceKey's value changes, but callers inline the new value.
        var keysBefore = CSharpSyntaxTree.ParseText("namespace Lib; public static class Keys { public const string ResourceKey = \"Greeting\"; }", path: "Keys.cs");
        var keysAfter = CSharpSyntaxTree.ParseText("namespace Lib; public static class Keys { public const string ResourceKey = \"Farewell\"; }", path: "Keys.cs");
        var forward = CSharpSyntaxTree.ParseText("""
            namespace Lib;
            public static class Forward
            {
                public const string ForwardedKey = Keys.ResourceKey;
                public const string Suffixed = ForwardedKey + "!";
                public const int Unrelated = 1;
            }
            public enum Kind { First = Forward.Suffixed == "Greeting!" ? 1 : 2, Second }
            """, path: "Forward.cs");
        var consumer = CSharpSyntaxTree.ParseText("namespace Lib; public static class Consumer { public static string Read() => Forward.Suffixed; }", path: "Consumer.cs");
        var other = CSharpSyntaxTree.ParseText("namespace Lib; public static class Other { public static int Read() => Forward.Unrelated; }", path: "Other.cs");

        // In the same project: the local diff names the forwarding constants and the enum value too.
        var forwardSurface = WorkspaceCache.ExtractSurface(forward, "forward", default);
        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["Keys.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(keysBefore, "old", default)),
                ["Forward.cs"] = new("h2", new SourceImpact().Snapshot(), Surface: forwardSurface)
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["Keys.cs"] = WorkspaceCache.ExtractSurface(keysAfter, "new", default),
                ["Forward.cs"] = forwardSurface
            });
        await Assert.That(diff.ProjectWide).IsFalse();
        // Second is First plus one.
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["ResourceKey", "ForwardedKey", "Suffixed", "First", "Second"]);

        // From a dependency: the incoming name expands over this project's surfaces, and the result is what flows downstream.
        var incoming = new WorkspaceCache.SurfaceDiff(false, new(StringComparer.Ordinal) { "ResourceKey" }, new(StringComparer.Ordinal));
        var expanded = WorkspaceCache.Expand(incoming, [forwardSurface]);
        await Assert.That(expanded.ChangedNames).IsEquivalentTo(["ResourceKey", "ForwardedKey", "Suffixed", "First", "Second"]);
        await Assert.That(WorkspaceCache.Expand(new WorkspaceCache.SurfaceDiff(false, new(StringComparer.Ordinal) { "Elsewhere" }, new(StringComparer.Ordinal)),
            [forwardSurface]).ChangedNames).IsEquivalentTo(["Elsewhere"]);

        // A file that names only the forwarding constant rebinds; one that names an unrelated constant stays cached.
        var beforeCompilation = CSharpCompilation.Create("Lib", [keysBefore, forward, consumer, other], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        // Both fixture compilations must be valid, so the rebind count reflects binding rather than an error in the enum initializer.
        await Assert.That(beforeCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(keysBefore, keysAfter);
        await Assert.That(afterCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var (_, rebound) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        // Keys.cs (edited), Forward.cs (names ResourceKey) and Consumer.cs (names Suffixed); not Other.cs.
        await Assert.That(rebound).IsEqualTo(3);
    }

    [Test]
    public async Task Adding_An_Interface_Member_Rebinds_Implementers_That_Do_Not_Name_It()
    {
        // Derived implements the new IContract.Run with the Run it inherits from Base, without naming Run.
        const string Before = "namespace Lib; public interface IContract { } public interface IChild : IContract { }";
        const string After = "namespace Lib; public interface IContract { void Run(); } public interface IChild : IContract { }";
        var beforeTree = CSharpSyntaxTree.ParseText(Before, path: "IContract.cs");
        var afterTree = CSharpSyntaxTree.ParseText(After, path: "IContract.cs");
        var baseTree = CSharpSyntaxTree.ParseText("namespace Lib; public class Base { public void Run() { } }", path: "Base.cs");
        var derived = CSharpSyntaxTree.ParseText("namespace Lib; public class Derived : Base, IContract { }", path: "Derived.cs");
        var child = CSharpSyntaxTree.ParseText("namespace Lib; public class Child : Base, IChild { }", path: "Child.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");

        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["IContract.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["IContract.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default)
            });
        await Assert.That(diff.ProjectWide).IsFalse();
        // The interface and the interface that extends it, so implementers of either rebind.
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["Run", "IContract", "IChild"]);

        var beforeCompilation = CSharpCompilation.Create("Lib", [beforeTree, baseTree, derived, child, unrelated], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);

        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(beforeTree, afterTree);
        var (refreshed, rebound) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        // IContract.cs (edited), Derived.cs and Child.cs. Base.cs only declares Run, and Other.cs names nothing that changed.
        await Assert.That(rebound).IsEqualTo(3);
        foreach (var (file, type) in new[] { ("Derived.cs", "Lib.Derived"), ("Child.cs", "Lib.Child") })
        {
            var implements = refreshed.Files[file].Reach!.SelectMany(part => part.Types).Where(pair => pair.Key == type).SelectMany(pair => pair.Value.Implements).ToArray();
            await Assert.That(implements.Any(pair => pair.Key.Contains("IContract") && pair.Value.Any(member => member.Contains("Base")))).IsTrue();
        }
    }

    [Test]
    public async Task An_Interface_That_Extends_A_Changed_One_Through_An_Alias_Rebinds_Its_Implementers()
    {
        // IChild names IContract only through a local alias; Worker implements the new Run with the one it inherits from Base.
        var beforeTree = CSharpSyntaxTree.ParseText("namespace Lib; public interface IContract { }", path: "IContract.cs");
        var afterTree = CSharpSyntaxTree.ParseText("namespace Lib; public interface IContract { void Run(); }", path: "IContract.cs");
        var child = CSharpSyntaxTree.ParseText("using Parent = Lib.IContract; namespace Lib; public interface IChild : Parent { }", path: "IChild.cs");
        var baseTree = CSharpSyntaxTree.ParseText("namespace Lib; public class Base { public void Run() { } }", path: "Base.cs");
        var worker = CSharpSyntaxTree.ParseText("namespace Lib; public class Worker : Base, IChild { }", path: "Worker.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        var trees = new[] { child, baseTree, worker, unrelated };
        var previous = new Dictionary<string, WorkspaceAnalysis.FileIndex>
        {
            ["IContract.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
        };
        var current = new Dictionary<string, WorkspaceCache.FileSurface> { ["IContract.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default) };
        foreach (var tree in trees)
        {
            var surface = WorkspaceCache.ExtractSurface(tree, tree.FilePath, default);
            previous[tree.FilePath] = new("h", new SourceImpact().Snapshot(), Surface: surface);
            current[tree.FilePath] = surface;
        }

        var diff = WorkspaceCache.DiffSurfaces(previous, current);
        await Assert.That(diff.ProjectWide).IsFalse();
        // Worker too: a class that derives from a changed interface.
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["Run", "IContract", "Parent", "IChild", "Worker"]);

        var beforeCompilation = CSharpCompilation.Create("Lib", [beforeTree, .. trees], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(beforeTree, afterTree);
        var (refreshed, rebound) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        // IContract.cs (edited), IChild.cs (names IContract) and Worker.cs (names IChild); Base.cs declares Run, Other.cs nothing.
        await Assert.That(rebound).IsEqualTo(3);
        var implements = refreshed.Files["Worker.cs"].Reach!.SelectMany(part => part.Types).Where(pair => pair.Key == "Lib.Worker")
            .SelectMany(pair => pair.Value.Implements).ToArray();
        await Assert.That(implements.Any(pair => pair.Key.Contains("IContract") && pair.Value.Any(member => member.Contains("Base")))).IsTrue();
    }

    [Test]
    public async Task A_Class_That_Derives_From_A_Changed_One_Through_An_Alias_Rebinds_Its_Implementers()
    {
        // Middle names Base only through a local alias; Derived inherits Run from GrandBase until Base redeclares it.
        var beforeTree = CSharpSyntaxTree.ParseText("namespace Lib; public class Base : GrandBase { }", path: "Base.cs");
        var afterTree = CSharpSyntaxTree.ParseText("namespace Lib; public class Base : GrandBase { public new void Run() { } }", path: "Base.cs");
        var grand = CSharpSyntaxTree.ParseText("namespace Lib; public class GrandBase { public void Run() { } } public interface IContract { void Run(); }", path: "GrandBase.cs");
        var middle = CSharpSyntaxTree.ParseText("using Parent = Lib.Base; namespace Lib; public class Middle : Parent { }", path: "Middle.cs");
        var derived = CSharpSyntaxTree.ParseText("namespace Lib; public class Derived : Middle, IContract { }", path: "Derived.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        var trees = new[] { grand, middle, derived, unrelated };
        var previous = new Dictionary<string, WorkspaceAnalysis.FileIndex>
        {
            ["Base.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
        };
        var current = new Dictionary<string, WorkspaceCache.FileSurface> { ["Base.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default) };
        foreach (var tree in trees)
        {
            var surface = WorkspaceCache.ExtractSurface(tree, tree.FilePath, default);
            previous[tree.FilePath] = new("h", new SourceImpact().Snapshot(), Surface: surface);
            current[tree.FilePath] = surface;
        }

        var diff = WorkspaceCache.DiffSurfaces(previous, current);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).Contains("Parent");
        await Assert.That(diff.ChangedNames).Contains("Middle");
        await Assert.That(diff.ChangedNames).Contains("Derived");

        var beforeCompilation = CSharpCompilation.Create("Lib", [beforeTree, .. trees], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(beforeTree, afterTree);
        var (refreshed, _) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        var implements = refreshed.Files["Derived.cs"].Reach!.SelectMany(part => part.Types).Where(pair => pair.Key == "Lib.Derived")
            .SelectMany(pair => pair.Value.Implements).ToArray();
        await Assert.That(implements.Any(pair => pair.Key.Contains("IContract") && pair.Value.Any(member => member.Contains("Lib.Base")))).IsTrue();
    }

    [Test]
    [Arguments("public static readonly ResourceManager Manager = new(\"Lib.{0}\", typeof(Holder).Assembly);")]
    [Arguments("public static ResourceManager Manager { get; } = new ResourceManager(\"Lib.{0}\", typeof(Holder).Assembly);")]
    [Arguments("private static ResourceManager? _manager; public static ResourceManager Manager => _manager ??= new(\"Lib.{0}\", typeof(Holder).Assembly);")]
    public async Task Retargeting_A_Resource_Manager_Rebinds_Readers_In_Other_Files(string member)
    {
        // A reader records the base name that the manager's construction gives, which no declaration token of the member spells.
        const string header = "using System.Resources; namespace Lib; public static class Holder { ";
        var beforeTree = CSharpSyntaxTree.ParseText(header + member.Replace("{0}", "One") + " }", path: "Holder.cs");
        var afterTree = CSharpSyntaxTree.ParseText(header + member.Replace("{0}", "Two") + " }", path: "Holder.cs");
        var reader = CSharpSyntaxTree.ParseText("namespace Lib; public static class Reader { public static string? Read() => Holder.Manager.GetString(\"Greeting\"); }", path: "Reader.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        var trees = new[] { reader, unrelated };
        var previous = new Dictionary<string, WorkspaceAnalysis.FileIndex>
        {
            ["Holder.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
        };
        var current = new Dictionary<string, WorkspaceCache.FileSurface> { ["Holder.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default) };
        foreach (var tree in trees)
        {
            var surface = WorkspaceCache.ExtractSurface(tree, tree.FilePath, default);
            previous[tree.FilePath] = new("h", new SourceImpact().Snapshot(), Surface: surface);
            current[tree.FilePath] = surface;
        }

        var diff = WorkspaceCache.DiffSurfaces(previous, current);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).Contains("Manager");

        var beforeCompilation = CSharpCompilation.Create("Lib", [beforeTree, .. trees], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        await Assert.That(Reads(initial)).Contains("Lib.One::Greeting");
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(beforeTree, afterTree);
        var (refreshed, rebound) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        // Holder.cs (edited) and Reader.cs (names Manager); Other.cs is reused.
        await Assert.That(rebound).IsEqualTo(2);
        await Assert.That(Reads(refreshed)).IsEquivalentTo(["Lib.Two::Greeting"]);

        static string[] Reads(WorkspaceAnalysis.ProjectIndex index) => index.Files["Reader.cs"].Reach!
            .SelectMany(part => part.Members.Values).SelectMany(m => m.Resources ?? []).ToArray();
    }

    [Test]
    [Arguments("a constructor assignment")]
    [Arguments("a constant in another file")]
    public async Task Retargeting_A_Manager_Without_Changing_Its_Declaration_Rebinds_Readers(string scenario)
    {
        // The surface hashes here are the ones production computes: declaration tokens without bodies. A manager whose base name
        // changes in a constructor body, or through a constant declared elsewhere, must still rebind the files that read it.
        var constructor = scenario == "a constructor assignment";
        var holderBefore = constructor
            ? "using System.Resources; namespace Lib; public static class Holder { public static readonly ResourceManager Manager; static Holder() { Manager = new(\"Lib.One\", typeof(Holder).Assembly); } }"
            : "using System.Resources; namespace Lib; public static class Holder { public static readonly ResourceManager Manager = new(Keys.ResourceBase, typeof(Holder).Assembly); }";
        var holderAfter = constructor ? holderBefore.Replace("Lib.One", "Lib.Two") : holderBefore;
        var keysBefore = "namespace Lib; public static class Keys { public const string ResourceBase = \"Lib.One\"; }";
        var keysAfter = constructor ? keysBefore : keysBefore.Replace("Lib.One", "Lib.Two");
        var reader = CSharpSyntaxTree.ParseText("namespace Lib; public static class Reader { public static string? Read() => Holder.Manager.GetString(\"Greeting\"); }", path: "Reader.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        SyntaxTree[] before = [CSharpSyntaxTree.ParseText(holderBefore, path: "Holder.cs"), CSharpSyntaxTree.ParseText(keysBefore, path: "Keys.cs"), reader, unrelated];
        SyntaxTree[] after = [CSharpSyntaxTree.ParseText(holderAfter, path: "Holder.cs"), CSharpSyntaxTree.ParseText(keysAfter, path: "Keys.cs"), reader, unrelated];
        var previous = before.ToDictionary(t => t.FilePath, t => new WorkspaceAnalysis.FileIndex("h", new SourceImpact().Snapshot(), Surface: Surface(t)));
        var current = after.ToDictionary(t => t.FilePath, Surface);

        var diff = WorkspaceCache.Expand(WorkspaceCache.DiffSurfaces(previous, current), current.Values);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).Contains("Manager");

        var beforeCompilation = CSharpCompilation.Create("Lib", before, ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        await Assert.That(Reads(initial)).Contains("Lib.One::Greeting");
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(before[0], after[0]).ReplaceSyntaxTree(before[1], after[1]);
        var (refreshed, _) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        await Assert.That(Reads(refreshed)).IsEquivalentTo(["Lib.Two::Greeting"]).Because(scenario);

        static WorkspaceCache.FileSurface Surface(SyntaxTree tree) =>
            WorkspaceCache.ExtractSurface(tree, Convert.ToHexString(WorkspaceAnalysis.Digest(tree, false, default)), default);

        static string[] Reads(WorkspaceAnalysis.ProjectIndex index) => index.Files["Reader.cs"].Reach!
            .SelectMany(part => part.Members.Values).SelectMany(m => m.Resources ?? []).ToArray();
    }

    [Test]
    public async Task Published_Surfaces_Describe_The_Text_The_Compilation_Indexed()
    {
        // The warm path reads each file's surface before the compilation reads the file again. An edit in between must not publish
        // the earlier surface beside the new text's hash and bindings.
        var root = Path.Combine(Path.GetTempPath(), "impact-surfaces-root");
        var path = Path.Combine(root, "Code.cs");
        var readTree = CSharpSyntaxTree.ParseText("namespace Lib; public class Code { public int Get() => 1; }", path: path);
        var compiledTree = CSharpSyntaxTree.ParseText("namespace Lib; public class Code { public int Get() => 1; public int Added() => 2; }", path: path);
        var key = WorkspaceCache.NormalizePath(path, root);
        var readSurface = WorkspaceCache.ExtractSurface(readTree, Convert.ToHexString(WorkspaceAnalysis.Digest(readTree, false, default)), default);
        var readHashes = new Dictionary<string, string> { [key] = Convert.ToHexString(WorkspaceAnalysis.Digest(readTree, true, default)) };
        var readSurfaces = new Dictionary<string, WorkspaceCache.FileSurface> { [key] = readSurface };

        var edited = CSharpCompilation.Create("Lib", [compiledTree], ImpactReachabilityTests.References);
        var editedSurfaces = WorkspaceAnalysis.SurfacesForCompilation(edited, WorkspaceAnalysis.HashFiles(edited, default), readSurfaces, readHashes,
            new HashSet<string>(), new Dictionary<string, string>(), root, default);
        await Assert.That(ReferenceEquals(editedSurfaces[key], readSurface)).IsFalse();
        await Assert.That(editedSurfaces[key].SimpleNames.Values).Contains("Added");

        // Unchanged text keeps the surface already read.
        var same = CSharpCompilation.Create("Lib", [readTree], ImpactReachabilityTests.References);
        var sameSurfaces = WorkspaceAnalysis.SurfacesForCompilation(same, WorkspaceAnalysis.HashFiles(same, default), readSurfaces, readHashes,
            new HashSet<string>(), new Dictionary<string, string>(), root, default);
        await Assert.That(ReferenceEquals(sameSurfaces[key], readSurface)).IsTrue();
    }

    [Test]
    public async Task Retargeting_A_Manager_In_Another_Partial_Part_Rebinds_Readers()
    {
        // HolderInit.cs assigns the manager that Holder.cs declares, with a target-typed construction that never spells ResourceManager.
        const string declaration = "using System.Resources; namespace Lib; public static partial class Holder { public static readonly ResourceManager Manager; }";
        const string initBefore = "namespace Lib; public static partial class Holder { static Holder() { Manager = new(\"Lib.One\", typeof(Holder).Assembly); } }";
        var initAfter = initBefore.Replace("Lib.One", "Lib.Two");
        var holder = CSharpSyntaxTree.ParseText(declaration, path: "Holder.cs");
        var reader = CSharpSyntaxTree.ParseText("namespace Lib; public static class Reader { public static string? Read() => Holder.Manager.GetString(\"Greeting\"); }", path: "Reader.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        var before = CSharpSyntaxTree.ParseText(initBefore, path: "HolderInit.cs");
        var after = CSharpSyntaxTree.ParseText(initAfter, path: "HolderInit.cs");
        SyntaxTree[] unchanged = [holder, reader, unrelated];
        // Holder.cs declares the manager, so every part of Holder, in any file, is one that may retarget it.
        var holders = WorkspaceCache.ProjectManagerHolders([.. unchanged, after], new HashSet<string>(), default);
        await Assert.That(holders).Count().IsEqualTo(1);
        var previous = unchanged.Append(before).ToDictionary(t => t.FilePath, t => new WorkspaceAnalysis.FileIndex("h", new SourceImpact().Snapshot(), Surface: Surface(t, holders)));
        var current = unchanged.Append(after).ToDictionary(t => t.FilePath, t => Surface(t, holders));

        var diff = WorkspaceCache.Expand(WorkspaceCache.DiffSurfaces(previous, current), current.Values);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).Contains("Holder");
        // The warm path learns the holders from the reused surfaces.
        await Assert.That(WorkspaceCache.ProjectManagerHolders(current.Values)).IsEquivalentTo(holders);

        var beforeCompilation = CSharpCompilation.Create("Lib", [.. unchanged, before], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        await Assert.That(Reads(initial)).Contains("Lib.One::Greeting");
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(before, after);
        var (refreshed, _) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        await Assert.That(Reads(refreshed)).IsEquivalentTo(["Lib.Two::Greeting"]);
        await Assert.That(ReferenceEquals(refreshed.Files["Other.cs"], initial.Files["Other.cs"])).IsTrue();

        static WorkspaceCache.FileSurface Surface(SyntaxTree tree, HashSet<string> holders) =>
            WorkspaceCache.ExtractSurface(tree, Convert.ToHexString(WorkspaceAnalysis.Digest(tree, false, default)), default, null, holders);

        static string[] Reads(WorkspaceAnalysis.ProjectIndex index) => index.Files["Reader.cs"].Reach!
            .SelectMany(part => part.Members.Values).SelectMany(m => m.Resources ?? []).ToArray();
    }

    [Test]
    public async Task A_Partial_Type_Without_Resource_Managers_Keeps_Body_Edits_Narrow()
    {
        // ServiceInit.cs assigns a target-typed construction to a field of a partial type that no part gives a ResourceManager.
        const string declaration = "namespace Lib; public sealed class Client { public Client(int retries) { } } public partial class Service { private Client _client; public void Call() { } }";
        const string initBefore = "namespace Lib; public partial class Service { public Service() { _client = new(1); } }";
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(declaration, path: "Service.cs"),
            CSharpSyntaxTree.ParseText("namespace Lib; public static class Caller { public static void Run() => new Service().Call(); }", path: "Caller.cs")
        };
        var before = CSharpSyntaxTree.ParseText(initBefore, path: "ServiceInit.cs");
        var after = CSharpSyntaxTree.ParseText(initBefore.Replace("new(1)", "new(2)"), path: "ServiceInit.cs");
        var compilation = CSharpCompilation.Create("Lib", [.. trees, after], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var holders = WorkspaceCache.ProjectManagerHolders([.. trees, after], new HashSet<string>(), default);
        await Assert.That(holders).IsEmpty();
        var previous = trees.Append(before).ToDictionary(t => t.FilePath, t => new WorkspaceAnalysis.FileIndex("h", new SourceImpact().Snapshot(), Surface: Surface(t, holders)));
        var current = trees.Append(after).ToDictionary(t => t.FilePath, t => Surface(t, holders));
        var diff = WorkspaceCache.Expand(WorkspaceCache.DiffSurfaces(previous, current), current.Values);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).IsEmpty();

        static WorkspaceCache.FileSurface Surface(SyntaxTree tree, HashSet<string> holders) =>
            WorkspaceCache.ExtractSurface(tree, Convert.ToHexString(WorkspaceAnalysis.Digest(tree, false, default)), default, null, holders);
    }

    [Test]
    public async Task Retargeting_A_Manager_Declared_Through_A_Global_Alias_In_Another_File_Rebinds_Readers()
    {
        // GlobalUsings.cs names ResourceManager RM for the whole project; Holder.cs never spells ResourceManager.
        var root = Path.Combine(Path.GetTempPath(), "impact-global-alias-root");
        const string holderBefore = "namespace Lib; public static class Holder { public static readonly RM Manager = new(\"Lib.One\", typeof(Holder).Assembly); }";
        var globals = CSharpSyntaxTree.ParseText("global using RM = System.Resources.ResourceManager;", path: Path.Combine(root, "GlobalUsings.cs"));
        var reader = CSharpSyntaxTree.ParseText("namespace Lib; public static class Reader { public static string? Read() => Holder.Manager.GetString(\"Greeting\"); }",
            path: Path.Combine(root, "Reader.cs"));
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: Path.Combine(root, "Other.cs"));
        var before = CSharpSyntaxTree.ParseText(holderBefore, path: Path.Combine(root, "Holder.cs"));
        var after = CSharpSyntaxTree.ParseText(holderBefore.Replace("Lib.One", "Lib.Two"), path: Path.Combine(root, "Holder.cs"));
        SyntaxTree[] unchanged = [globals, reader, unrelated];
        var beforeCompilation = CSharpCompilation.Create("Lib", [.. unchanged, before], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(before, after);
        await Assert.That(afterCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        // The surfaces production extracts from each compilation.
        var beforeSurfaces = Surfaces(beforeCompilation);
        var afterSurfaces = Surfaces(afterCompilation);
        var holderKey = WorkspaceCache.NormalizePath(after.FilePath, root);
        var previous = beforeSurfaces.ToDictionary(pair => pair.Key, pair => new WorkspaceAnalysis.FileIndex("h", new SourceImpact().Snapshot(), Surface: pair.Value));
        var diff = WorkspaceCache.Expand(WorkspaceCache.DiffSurfaces(previous, afterSurfaces), afterSurfaces.Values);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).Contains("Manager");

        // The warm path extracts the edited file alone, with the aliases that the reused surfaces recorded: the same surface.
        var warmAliases = WorkspaceCache.ProjectManagerAliases(beforeSurfaces.Where(pair => pair.Key != holderKey).Select(pair => pair.Value));
        await Assert.That(warmAliases).IsEquivalentTo(["RM"]);
        var warm = WorkspaceCache.ExtractSurface(after, Convert.ToHexString(WorkspaceAnalysis.Digest(after, false, default)), default, warmAliases);
        await Assert.That(warm.SurfaceHash).IsEqualTo(afterSurfaces[holderKey].SurfaceHash);

        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        await Assert.That(Reads(initial)).Contains("Lib.One::Greeting");
        var (refreshed, _) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        await Assert.That(Reads(refreshed)).IsEquivalentTo(["Lib.Two::Greeting"]);
        await Assert.That(ReferenceEquals(refreshed.Files[unrelated.FilePath], initial.Files[unrelated.FilePath])).IsTrue();

        Dictionary<string, WorkspaceCache.FileSurface> Surfaces(Compilation compilation) => WorkspaceAnalysis.SurfacesForCompilation(compilation,
            WorkspaceAnalysis.HashFiles(compilation, default), new Dictionary<string, WorkspaceCache.FileSurface>(), new Dictionary<string, string>(),
            new HashSet<string>(), new Dictionary<string, string>(), root, default);

        string[] Reads(WorkspaceAnalysis.ProjectIndex index) => index.Files[reader.FilePath].Reach!
            .SelectMany(part => part.Members.Values).SelectMany(m => m.Resources ?? []).ToArray();
    }

    [Test]
    public async Task A_Field_Initializer_Edit_In_A_Type_Without_Resource_Managers_Changes_No_Name()
    {
        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["Box.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(
                    CSharpSyntaxTree.ParseText("namespace Lib; public static class Box { public static readonly string Name = \"One\"; static void M() { } }"), "old", default))
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["Box.cs"] = WorkspaceCache.ExtractSurface(
                    CSharpSyntaxTree.ParseText("namespace Lib; public static class Box { public static readonly string Name = \"Two\"; static void M() { var x = 1; } }"), "new", default)
            });
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).IsEmpty();
    }

    [Test]
    [Arguments("public enum Kind { First = 254, Second, Third = 7 }", "public enum Kind { First = 255, Second, Third = 7 }", new[] { "First", "Second" })]
    [Arguments("public enum Kind { First, Second, Third }", "public enum Kind { First, Inserted, Second, Third }", new[] { "Inserted", "Second", "Third" })]
    [Arguments("public enum Kind { First, Second, Third }", "public enum Kind { Second, First, Third }", new[] { "First", "Second", "Third" })]
    [Arguments("public enum Kind { First, Second, Third = 9, Fourth }", "public enum Kind { First, Second = 4, Third = 9, Fourth }", new[] { "Second" })]
    public async Task An_Implicit_Enum_Value_Changes_With_Its_Predecessor(string before, string after, string[] expected)
    {
        // Pick((int)Kind.Second) can bind to another overload when Second's implicit value moves past a type's range.
        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["Kind.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText("namespace Lib; " + before), "old", default))
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["Kind.cs"] = WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText("namespace Lib; " + after), "new", default)
            });
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_Constant_That_Reads_An_Implicit_Enum_Value_Changes_When_The_Enum_Starts_Elsewhere()
    {
        // Key keeps its tokens when Kind starts at 1, but (int)Kind.Second is then 2 and Key's inlined value changes.
        var kindBefore = WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText("namespace Lib; public enum Kind { First = 0, Second }"), "old", default);
        var kindAfter = WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText("namespace Lib; public enum Kind { First = 1, Second }"), "new", default);
        var keys = WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText(
            "namespace Lib; public static class Keys { public const string Key = (int)Kind.Second == 1 ? \"Greeting\" : \"Farewell\"; }"), "keys", default);
        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["Kind.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: kindBefore),
                ["Keys.cs"] = new("h2", new SourceImpact().Snapshot(), Surface: keys)
            },
            new Dictionary<string, WorkspaceCache.FileSurface> { ["Kind.cs"] = kindAfter, ["Keys.cs"] = keys });
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["First", "Second", "Key"]);
    }

    [Test]
    public async Task A_File_Compared_As_A_Whole_Still_Expands_A_Scoped_Diff()
    {
        // Forward.cs is unchanged. A nullable context does not make it project-wide; a conditional block does, but its
        // forwarding constants are still known, so the dependency's changed Key reaches readers of KeyForReader either way.
        var incoming = new WorkspaceCache.SurfaceDiff(false, new(StringComparer.Ordinal) { "Key" }, new(StringComparer.Ordinal));
        var nullable = WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText("""
            #nullable enable
            namespace Lib;
            public static class Forward { public const string KeyForReader = Keys.Key; public static string? Maybe() => null; }
            """), "nullable", default);
        await Assert.That(nullable.ProjectWide).IsFalse();
        await Assert.That(WorkspaceCache.Expand(incoming, [nullable]).ChangedNames).IsEquivalentTo(["Key", "KeyForReader"]);

        var conditional = WorkspaceCache.ExtractSurface(CSharpSyntaxTree.ParseText("""
            namespace Lib;
            public static class Forward
            {
            #if DEBUG
                public static int Debug => 1;
            #endif
                public const string KeyForReader = Keys.Key;
            }
            """), "conditional", default);
        await Assert.That(conditional.ProjectWide).IsTrue();
        await Assert.That(WorkspaceCache.Expand(incoming, [conditional]).ChangedNames).IsEquivalentTo(["Key", "KeyForReader"]);

        // A file that the compilation holds as several trees keeps the maps of each.
        var linked = WorkspaceCache.ExtractSurface([
            CSharpSyntaxTree.ParseText("namespace Lib; public static partial class Forward { public const string KeyForReader = Keys.Key; }"),
            CSharpSyntaxTree.ParseText("namespace Lib; public static partial class Forward { public const string Other = \"x\"; }")], "linked", default);
        await Assert.That(linked.ProjectWide).IsTrue();
        await Assert.That(WorkspaceCache.Expand(incoming, [linked]).ChangedNames).IsEquivalentTo(["Key", "KeyForReader"]);

        // A surface saved without its maps cannot say what else changes, so a non-empty diff rebinds everything; an empty one does not.
        var unknown = new WorkspaceCache.FileSurface("old", true, [], [], [], []);
        await Assert.That(WorkspaceCache.Expand(incoming, [unknown]).ProjectWide).IsTrue();
        await Assert.That(WorkspaceCache.Expand(WorkspaceCache.SurfaceDiff.Empty, [unknown]).ProjectWide).IsFalse();
    }

    [Test]
    public async Task Redeclaring_A_Base_Member_Rebinds_Derived_Implementers_That_Do_Not_Name_It()
    {
        // Derived implements IContract.Run with GrandBase.Run until Base hides it with its own Run. Derived names neither Run nor
        // GrandBase, and Further derives from Derived without naming Base.
        const string Before = "namespace Lib; public class Base : GrandBase { }";
        const string After = "namespace Lib; public class Base : GrandBase { public new void Run() { } }";
        var beforeTree = CSharpSyntaxTree.ParseText(Before, path: "Base.cs");
        var afterTree = CSharpSyntaxTree.ParseText(After, path: "Base.cs");
        var grand = CSharpSyntaxTree.ParseText("namespace Lib; public class GrandBase { public void Run() { } }", path: "GrandBase.cs");
        var contract = CSharpSyntaxTree.ParseText("namespace Lib; public interface IContract { void Run(); }", path: "IContract.cs");
        var derived = CSharpSyntaxTree.ParseText("namespace Lib; public class Derived : Base, IContract { }", path: "Derived.cs");
        var further = CSharpSyntaxTree.ParseText("namespace Lib; public class Further : Derived { }", path: "Further.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        var trees = new[] { grand, contract, derived, further, unrelated };
        var previous = new Dictionary<string, WorkspaceAnalysis.FileIndex>
        {
            ["Base.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
        };
        var current = new Dictionary<string, WorkspaceCache.FileSurface> { ["Base.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default) };
        foreach (var tree in trees)
        {
            var surface = WorkspaceCache.ExtractSurface(tree, tree.FilePath, default);
            previous[tree.FilePath] = new("h", new SourceImpact().Snapshot(), Surface: surface);
            current[tree.FilePath] = surface;
        }

        var diff = WorkspaceCache.DiffSurfaces(previous, current);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["Run", "Base", "Derived", "Further"]);

        var beforeCompilation = CSharpCompilation.Create("Lib", [beforeTree, .. trees], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(beforeTree, afterTree);
        var (refreshed, _) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        var implements = refreshed.Files["Derived.cs"].Reach!.SelectMany(part => part.Types).Where(pair => pair.Key == "Lib.Derived")
            .SelectMany(pair => pair.Value.Implements).ToArray();
        await Assert.That(implements.Any(pair => pair.Key.Contains("IContract") && pair.Value.Any(member => member.StartsWith("Lib.Base::", StringComparison.Ordinal)))).IsTrue();
        await Assert.That(refreshed.Files["Other.cs"]).IsSameReferenceAs(initial.Files["Other.cs"]);

        // A public static member can fill a static abstract slot of an interface in any project, so adding one marks its class.
        var helper = DiffOneFile("namespace Lib; public class Base { }", "namespace Lib; public class Base { public static int Twice(int a) => a * 2; }");
        await Assert.That(helper.ChangedNames).IsEquivalentTo(["Twice", "Base"]);
        // A private static helper cannot fill a slot, so it keeps derived indexes.
        var hidden = DiffOneFile("namespace Lib; public class Base { }", "namespace Lib; public class Base { private static int Twice(int a) => a * 2; }");
        await Assert.That(hidden.ChangedNames).IsEquivalentTo(["Twice"]);
    }

    [Test]
    public async Task Redeclaring_A_Static_Base_Member_Rebinds_Implementers_Of_A_Slot_Declared_In_Another_Project()
    {
        // Library project: GrandBase.Run fills the slot until Base hides it. Consumer project: the static abstract IContract.Run and Derived.
        const string Before = "namespace Lib; public class Base : GrandBase { }";
        const string After = "namespace Lib; public class Base : GrandBase { public new static void Run() { } }";
        var beforeTree = CSharpSyntaxTree.ParseText(Before, path: "Base.cs");
        var afterTree = CSharpSyntaxTree.ParseText(After, path: "Base.cs");
        var grand = CSharpSyntaxTree.ParseText("namespace Lib; public class GrandBase { public static void Run() { } }", path: "GrandBase.cs");
        var contract = CSharpSyntaxTree.ParseText("namespace App; public interface IContract { static abstract void Run(); }", path: "IContract.cs");
        var derived = CSharpSyntaxTree.ParseText("namespace App; public class Derived : Lib.Base, IContract { }", path: "Derived.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace App; public class Other { public void Go() { } }", path: "Other.cs");

        // The library's own diff knows no static slot, yet must still name Base.
        var libraryDiff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["Base.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default)),
                ["GrandBase.cs"] = new("h", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(grand, "g", default))
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["Base.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default),
                ["GrandBase.cs"] = WorkspaceCache.ExtractSurface(grand, "g", default)
            });
        await Assert.That(libraryDiff.ProjectWide).IsFalse();
        await Assert.That(libraryDiff.ChangedNames).Contains("Base");

        // The consumer expands the incoming names over its own surfaces, as the warm path does.
        var consumerDiff = WorkspaceCache.Expand(libraryDiff, [
            WorkspaceCache.ExtractSurface(contract, "c", default),
            WorkspaceCache.ExtractSurface(derived, "d", default),
            WorkspaceCache.ExtractSurface(unrelated, "o", default)]);
        await Assert.That(consumerDiff.ChangedNames).Contains("Derived");

        var references = ImpactReachabilityTests.References;
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var libraryBefore = CSharpCompilation.Create("Lib", [beforeTree, grand], references, options);
        var libraryAfter = libraryBefore.ReplaceSyntaxTree(beforeTree, afterTree);
        var consumerBefore = CSharpCompilation.Create("App", [contract, derived, unrelated], [.. references, libraryBefore.ToMetadataReference()], options);
        var consumerAfter = consumerBefore.ReplaceReference(consumerBefore.References.Last(), libraryAfter.ToMetadataReference());
        var (initial, _) = WorkspaceAnalysis.Refresh(consumerBefore, null, WorkspaceAnalysis.HashFiles(consumerBefore, default), default, reachable: true);
        var (refreshed, _) = WorkspaceAnalysis.Refresh(consumerAfter, initial, WorkspaceAnalysis.HashFiles(consumerAfter, default), default,
            reachable: true, invalidatedNames: consumerDiff.ChangedNames, invalidatedBaseTypes: consumerDiff.ChangedBaseTypes);
        var implements = refreshed.Files["Derived.cs"].Reach!.SelectMany(part => part.Types).Where(pair => pair.Key == "App.Derived")
            .SelectMany(pair => pair.Value.Implements).ToArray();
        await Assert.That(implements.Any(pair => pair.Key.Contains("IContract") && pair.Value.Any(member => member.StartsWith("Lib.Base::", StringComparison.Ordinal)))).IsTrue();
        await Assert.That(refreshed.Files["Other.cs"]).IsSameReferenceAs(initial.Files["Other.cs"]);
    }

    [Test]
    public async Task Redeclaring_A_Static_Base_Member_Rebinds_Derived_Implementers_Of_A_Static_Abstract_Slot()
    {
        // GrandBase.Run fills the static abstract IContract.Run for Derived until Base hides it with its own static Run.
        const string Before = "namespace Lib; public class Base : GrandBase { }";
        const string After = "namespace Lib; public class Base : GrandBase { public new static void Run() { } }";
        var beforeTree = CSharpSyntaxTree.ParseText(Before, path: "Base.cs");
        var afterTree = CSharpSyntaxTree.ParseText(After, path: "Base.cs");
        var grand = CSharpSyntaxTree.ParseText("namespace Lib; public class GrandBase { public static void Run() { } }", path: "GrandBase.cs");
        var contract = CSharpSyntaxTree.ParseText("namespace Lib; public interface IContract { static abstract void Run(); }", path: "IContract.cs");
        var derived = CSharpSyntaxTree.ParseText("namespace Lib; public class Derived : Base, IContract { }", path: "Derived.cs");
        var unrelated = CSharpSyntaxTree.ParseText("namespace Lib; public class Other { public void Go() { } }", path: "Other.cs");
        var trees = new[] { grand, contract, derived, unrelated };
        var previous = new Dictionary<string, WorkspaceAnalysis.FileIndex>
        {
            ["Base.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
        };
        var current = new Dictionary<string, WorkspaceCache.FileSurface> { ["Base.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default) };
        foreach (var tree in trees)
        {
            var surface = WorkspaceCache.ExtractSurface(tree, tree.FilePath, default);
            previous[tree.FilePath] = new("h", new SourceImpact().Snapshot(), Surface: surface);
            current[tree.FilePath] = surface;
        }

        var diff = WorkspaceCache.DiffSurfaces(previous, current);
        await Assert.That(diff.ProjectWide).IsFalse();
        await Assert.That(diff.ChangedNames).IsEquivalentTo(["Run", "Base", "Derived"]);

        var beforeCompilation = CSharpCompilation.Create("Lib", [beforeTree, .. trees], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (initial, _) = WorkspaceAnalysis.Refresh(beforeCompilation, null, WorkspaceAnalysis.HashFiles(beforeCompilation, default), default, reachable: true);
        var afterCompilation = beforeCompilation.ReplaceSyntaxTree(beforeTree, afterTree);
        var (refreshed, _) = WorkspaceAnalysis.Refresh(afterCompilation, initial, WorkspaceAnalysis.HashFiles(afterCompilation, default), default,
            reachable: true, invalidatedNames: diff.ChangedNames, invalidatedBaseTypes: diff.ChangedBaseTypes);
        var implements = refreshed.Files["Derived.cs"].Reach!.SelectMany(part => part.Types).Where(pair => pair.Key == "Lib.Derived")
            .SelectMany(pair => pair.Value.Implements).ToArray();
        await Assert.That(implements.Any(pair => pair.Key.Contains("IContract") && pair.Value.Any(member => member.StartsWith("Lib.Base::", StringComparison.Ordinal)))).IsTrue();
        await Assert.That(refreshed.Files["Other.cs"]).IsSameReferenceAs(initial.Files["Other.cs"]);
    }

    [Test]
    public async Task A_Raw_Hash_Describes_Only_The_Text_That_Was_Indexed()
    {
        var temp = Directory.CreateTempSubdirectory("impact-raw-hash-");
        try
        {
            var file = Path.Combine(temp.FullName, "Code.cs");
            await File.WriteAllTextAsync(file, "class Code { }");
            var indexed = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(file), System.Text.Encoding.UTF8);
            await Assert.That(WorkspaceCache.RawFileSha256IfMatches(file, indexed)).IsEqualTo(WorkspaceCache.RawFileSha256(file));

            // Edited after MSBuild read it: the hash would describe text that the index does not.
            await File.WriteAllTextAsync(file, "class Code { int Value; }");
            await Assert.That(WorkspaceCache.RawFileSha256IfMatches(file, indexed)).IsNull();
            File.Delete(file);
            await Assert.That(WorkspaceCache.RawFileSha256IfMatches(file, indexed)).IsNull();
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    [Arguments("global using System.Linq; namespace Lib; public class A { }", true)]
    [Arguments("[assembly: System.CLSCompliant(false)]\nnamespace Lib; public class A { }", true)]
    [Arguments("namespace Lib; public class A { public static implicit operator int(A a) => 0; }", true)]
    [Arguments("namespace Lib; public class A { public static int Twice(int a) => a * 2; }", false)]
    public async Task Project_Wide_Surface_Changes_Fall_Back_To_Full_Reindex(string afterCode, bool expectsProjectWide)
    {
        var beforeTree = CSharpSyntaxTree.ParseText("namespace Lib; public class A { }", path: "A.cs");
        var afterTree = CSharpSyntaxTree.ParseText(afterCode, path: "A.cs");
        var diff = WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["A.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["A.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default)
            });
        await Assert.That(diff.ProjectWide).IsEqualTo(expectsProjectWide);
    }

    private static WorkspaceCache.SurfaceDiff DiffOneFile(string before, string after)
    {
        var beforeTree = CSharpSyntaxTree.ParseText(before, path: "A.cs");
        var afterTree = CSharpSyntaxTree.ParseText(after, path: "A.cs");
        return WorkspaceCache.DiffSurfaces(
            new Dictionary<string, WorkspaceAnalysis.FileIndex>
            {
                ["A.cs"] = new("h1", new SourceImpact().Snapshot(), Surface: WorkspaceCache.ExtractSurface(beforeTree, "old", default))
            },
            new Dictionary<string, WorkspaceCache.FileSurface>
            {
                ["A.cs"] = WorkspaceCache.ExtractSurface(afterTree, "new", default)
            });
    }

    [Test]
    [Arguments("using Result = A.Result; namespace Lib; public static class Factory { public static Result Make() => new(); }",
        "using Result = B.Result; namespace Lib; public static class Factory { public static Result Make() => new(); }", "Make")]
    [Arguments("namespace Lib { using Base = A.Base; public class Derived : Base { } }",
        "namespace Lib { using Base = B.Base; public class Derived : Base { } }", "Derived")]
    [Arguments("using A; namespace Lib; public static class Factory { public static Result Make() => new(); }",
        "using B; namespace Lib; public static class Factory { public static Result Make() => new(); }", "Make")]
    public async Task Changing_A_Local_Import_Invalidates_The_Declarations_It_Retargets(string before, string after, string name)
    {
        // The declaration tokens stay the same, but the alias or import makes them name another type.
        var diff = DiffOneFile(before, after);
        await Assert.That(diff.ProjectWide || diff.ChangedNames.Contains(name)).IsTrue();
        if (name == "Derived")
        {
            await Assert.That(diff.ProjectWide || diff.ChangedBaseTypes.Contains("Lib.Derived")).IsTrue();
        }
    }

    [Test]
    public async Task Body_Edit_With_Unchanged_Imports_Changes_No_Declaration()
    {
        var diff = DiffOneFile(
            "using Result = A.Result; namespace Lib; public static class Factory { public static Result Make() => new(); }",
            "using Result = A.Result; namespace Lib; public static class Factory { public static Result Make() { return new(); } }");
        await Assert.That(diff.HasChanges).IsFalse();
    }

    [Test]
    public async Task Adding_A_Constructor_To_A_Generic_Type_Invalidates_Callers_By_Type_Name()
    {
        // new Box<string>(1) binds to the added Box(int) overload; the caller names Box, not the type parameter.
        var diff = DiffOneFile(
            "namespace Lib; public class Box<T> { public Box(long value) { } }",
            "namespace Lib; public class Box<T> { public Box(long value) { } public Box(int value) { } }");
        await Assert.That(diff.ChangedNames).Contains("Box");
        await Assert.That(diff.ChangedNames).DoesNotContain("T>");
    }

    [Test]
    public async Task Dependency_Diff_Applies_Only_To_Indexes_Bound_Against_Its_Starting_Point()
    {
        // A scoped run can refresh a shared library without rebinding this project; its diff then starts after this index.
        var diff = new WorkspaceCache.SurfaceDiff(false, new(StringComparer.Ordinal) { "Make" }, new(StringComparer.Ordinal));
        var prior = WorkspaceAnalysis.DependencySurfaceKey(["lib-v2"]);
        var current = WorkspaceAnalysis.DependencySurfaceKey(["lib-v3"]);
        WorkspaceAnalysis.ProjectIndex Bound(string key) => new([], DependencySurfaceKey: key);

        await Assert.That(WorkspaceAnalysis.DependencyDiff(Bound(prior), true, prior, current, diff)).IsSameReferenceAs(diff);
        await Assert.That(WorkspaceAnalysis.DependencyDiff(Bound(current), true, prior, current, diff)).IsSameReferenceAs(diff);
        var stale = WorkspaceAnalysis.DependencyDiff(Bound(WorkspaceAnalysis.DependencySurfaceKey(["lib-v1"])), true, prior, current, diff);
        await Assert.That(stale.ProjectWide).IsTrue();
        await Assert.That(WorkspaceAnalysis.DependencyDiff(null, false, prior, current, diff)).IsSameReferenceAs(diff);
        // The order in which dependencies are listed does not matter.
        await Assert.That(WorkspaceAnalysis.DependencySurfaceKey(["a", "b"])).IsEqualTo(WorkspaceAnalysis.DependencySurfaceKey(["b", "a"]));
        await Assert.That(WorkspaceAnalysis.DependencySurfaceKey([])).IsEqualTo("");
    }

    [Test]
    public async Task A_Dependency_Compilation_Change_Reaches_Consumers_That_A_Scoped_Run_Skipped()
    {
        // Retargeting a reference alias changes no declaration token, only the compilation key. A consumer bound against the old
        // key must not see an unchanged dependency surface in a later run.
        var empty = new SourceImpact.CallIndex([], [], [], [], [], []);
        var files = new Dictionary<string, WorkspaceAnalysis.FileIndex> { ["Lib/Facade.cs"] = new("hash", empty) };
        var before = WorkspaceAnalysis.ComputeProjectSurfaceDigest("key-with-alias-A", files);
        var after = WorkspaceAnalysis.ComputeProjectSurfaceDigest("key-with-alias-B", files);
        await Assert.That(after).IsNotEqualTo(before);
        await Assert.That(WorkspaceAnalysis.ComputeProjectSurfaceDigest("key-with-alias-B", files)).IsEqualTo(after);

        // Run 1 rewrote the facade with the new key; the consumer was skipped and still records the old one. In run 2 the facade's
        // prior and current digests agree, so only the consumer's record shows that nothing says what changed.
        var consumer = new WorkspaceAnalysis.ProjectIndex([], DependencySurfaceKey: WorkspaceAnalysis.DependencySurfaceKey([before]));
        var current = WorkspaceAnalysis.DependencySurfaceKey([after]);
        var diff = WorkspaceAnalysis.DependencyDiff(consumer, true, current, current, WorkspaceCache.SurfaceDiff.Empty);
        await Assert.That(diff.ProjectWide).IsTrue();
    }

    [Test]
    public async Task A_Content_Edit_To_A_File_That_Names_A_Resource_Re_Evaluates_Its_Project()
    {
        var temp = Directory.CreateTempSubdirectory("impact-naming-");
        try
        {
            var source = Path.Combine(temp.FullName, "Labels.cs");
            var build = Path.Combine(temp.FullName, "Lib.csproj");
            await File.WriteAllTextAsync(source, "namespace Old; class Labels { }");
            await File.WriteAllTextAsync(build, "<Project />");
            var project = new ProjectInfo(build) { Sources = { source }, Inputs = { source } };
            // Evaluation reads the name and the digest of the same bytes.
            await Assert.That(ResxImpact.DependentTypeName(Path.Combine(temp.FullName, "Labels.resx"), null, useConvention: true, out var read, out var digest))
                .IsEqualTo("Old.Labels");
            await Assert.That(read).IsEqualTo(source);
            project.NamingInputs.Add(source);
            project.NamingDigests[source] = digest!;
            var other = new ProjectInfo(Path.Combine(temp.FullName, "Other.csproj"));
            var snapshot = GraphStore.CreateSnapshot("key", [project, other]);
            await Assert.That(snapshot.Naming!.Keys).Contains(source);
            await Assert.That(snapshot.Imports.Keys).DoesNotContain(source);

            var changed = new HashSet<string>(StringComparer.Ordinal);
            GraphStore.CollectChanged(snapshot, changed, CancellationToken.None);
            await Assert.That(changed).IsEmpty();

            // The first class moves to another namespace: the .resx manifest name changes with it.
            await File.WriteAllTextAsync(source, "namespace New; class Labels { }");
            GraphStore.CollectChanged(snapshot, changed, CancellationToken.None);
            await Assert.That(changed).Contains(source);
            await Assert.That(GraphStore.CanReuse(project, project.Path, changed)).IsFalse();
            await Assert.That(GraphStore.CanReuse(other, other.Path, changed)).IsTrue();

            // Only the naming role matters: a project that merely compiles a changed file keeps its evaluation.
            var compiles = new ProjectInfo(Path.Combine(temp.FullName, "Compiles.csproj")) { Sources = { source } };
            await Assert.That(GraphStore.CanReuse(compiles, compiles.Path, changed)).IsTrue();

            // An edit between evaluation's read and the snapshot: the snapshot keeps the digest of what was read, not of the edit,
            // so the next run still sees the file as changed instead of pairing the new text with the old name.
            var raced = GraphStore.CreateSnapshot("key", [project]);
            var racedChanged = new HashSet<string>(StringComparer.Ordinal);
            GraphStore.CollectChanged(raced, racedChanged, CancellationToken.None);
            await Assert.That(racedChanged).Contains(source);

            // A naming input without a recorded digest is never trusted.
            var unread = new ProjectInfo(build);
            unread.NamingInputs.Add(source);
            var unreadChanged = new HashSet<string>(StringComparer.Ordinal);
            GraphStore.CollectChanged(GraphStore.CreateSnapshot("key", [unread]), unreadChanged, CancellationToken.None);
            await Assert.That(unreadChanged).Contains(source);

            // A naming input that exists but cannot be opened re-evaluates its project instead of failing the graph read.
            project.NamingDigests[source] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(source)));
            var locked = GraphStore.CreateSnapshot("key", [project]);
            var lockedChanged = new HashSet<string>(StringComparer.Ordinal);
            using (new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                GraphStore.CollectChanged(locked, lockedChanged, CancellationToken.None);
            }

            await Assert.That(lockedChanged).Contains(source);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    // compilationKeyMatches, hasCachedGenerated, hasAnyGenerator, ownBytesChanged, keyMatches, ownInputsChanged, typeCollector, depInvalidates
    [Arguments("a comment edit in a project with generators", true, true, true, true, true, false, false, false, false)]
    [Arguments("a comment edit in a project without generators", true, true, false, true, true, false, false, false, true)]
    [Arguments("unchanged source bytes", true, true, true, false, true, false, false, false, true)]
    [Arguments("unchanged bytes and an unrelated dependency change", true, true, true, false, false, false, false, false, true)]
    [Arguments("a changed compilation", false, true, true, false, true, false, false, false, false)]
    public async Task Generators_Rerun_When_Their_Source_Bytes_Change_Though_Tokens_Do_Not(string scenario, bool compilationKeyMatches,
        bool hasCachedGenerated, bool hasAnyGenerator, bool ownBytesChanged, bool keyMatches, bool ownInputsChanged, bool typeCollector,
        bool depInvalidates, bool expected)
    {
        // The generated-input key hashes tokens, so a generator that reads a marker comment sees new input under the same key.
        await Assert.That(WorkspaceAnalysis.GeneratorInputsUnchanged(compilationKeyMatches, hasCachedGenerated, hasAnyGenerator, ownBytesChanged,
            keyMatches, ownInputsChanged, typeCollector, depInvalidates)).IsEqualTo(expected).Because(scenario);
    }

    [Test]
    public async Task A_Refresh_That_Only_Updates_Raw_Hashes_Is_Published()
    {
        // A formatting-only edit rebinds nothing but changes the raw hash; unless it is written, every later warm run sees the same
        // byte change and reruns the project's generators.
        var tree = CSharpSyntaxTree.ParseText("namespace Lib; public class Code { public int Get() => 1; }", path: "Code.cs");
        var compilation = CSharpCompilation.Create("Lib", [tree], ImpactReachabilityTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var hashes = WorkspaceAnalysis.HashFiles(compilation, default);
        var (cached, _) = WorkspaceAnalysis.Refresh(compilation, null, hashes, default, reachable: true,
            rawHashes: new Dictionary<string, string> { ["Code.cs"] = "OLD" }, compilationKey: "key", generatedInputKey: "gen");

        var (same, sameBound) = WorkspaceAnalysis.Refresh(compilation, cached, hashes, default, reachable: true,
            rawHashes: new Dictionary<string, string> { ["Code.cs"] = "OLD" }, compilationKey: "key", generatedInputKey: "gen");
        await Assert.That(sameBound).IsEqualTo(0);
        await Assert.That(WorkspaceAnalysis.NeedsPublish(cached, same, sameBound)).IsFalse();

        var (reformatted, reformattedBound) = WorkspaceAnalysis.Refresh(compilation, cached, hashes, default, reachable: true,
            rawHashes: new Dictionary<string, string> { ["Code.cs"] = "NEW" }, compilationKey: "key", generatedInputKey: "gen");
        await Assert.That(reformattedBound).IsEqualTo(0);
        await Assert.That(reformatted.Files["Code.cs"].RawSha256).IsEqualTo("NEW");
        await Assert.That(WorkspaceAnalysis.NeedsPublish(cached, reformatted, reformattedBound)).IsTrue();
        await Assert.That(WorkspaceAnalysis.NeedsPublish(null, reformatted, 0)).IsTrue();

        // Rerun generators that emit the same tokens with a different comment still leave new text to publish.
        var withGenerated = same with { GeneratedSources = new() { ["obj/Gen.g.cs"] = "// v1\nclass Gen { }" } };
        var regenerated = same with { GeneratedSources = new() { ["obj/Gen.g.cs"] = "// v2\nclass Gen { }" } };
        var unchangedGenerated = same with { GeneratedSources = new() { ["obj/Gen.g.cs"] = "// v1\nclass Gen { }" } };
        await Assert.That(WorkspaceAnalysis.NeedsPublish(withGenerated, regenerated, 0)).IsTrue();
        await Assert.That(WorkspaceAnalysis.NeedsPublish(withGenerated, unchangedGenerated, 0)).IsFalse();
    }

    [Test]
    public async Task Raw_Hashes_Describe_Only_The_Text_The_Compilation_Indexed()
    {
        var temp = Directory.CreateTempSubdirectory("impact-indexed-raw-");
        try
        {
            var stable = Path.Combine(temp.FullName, "Stable.cs");
            var edited = Path.Combine(temp.FullName, "Edited.cs");
            await File.WriteAllTextAsync(stable, "namespace Lib; class Stable { }");
            await File.WriteAllTextAsync(edited, "namespace Lib; class Edited { }");
            var trees = new[] { stable, edited }.Select(path => CSharpSyntaxTree.ParseText(Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllBytes(path), (int)new FileInfo(path).Length), path: path))
                .Append(CSharpSyntaxTree.ParseText("class Generated { }", path: Path.Combine(temp.FullName, "obj", "Generated.g.cs")))
                .ToArray();
            var compilation = CSharpCompilation.Create("Lib", trees, ImpactReachabilityTests.References);

            // The file changes on disk after the compilation read it, as when an editor saves during a warm run.
            await File.WriteAllTextAsync(edited, "namespace Lib; class Edited { int Changed; }");
            var hashes = await WorkspaceAnalysis.IndexedRawHashesAsync(compilation, new HashSet<string>([trees[2].FilePath]), temp.FullName, CancellationToken.None);

            await Assert.That(hashes[WorkspaceCache.NormalizePath(stable, temp.FullName)]).IsEqualTo(WorkspaceCache.RawFileSha256(stable));
            await Assert.That(hashes.ContainsKey(WorkspaceCache.NormalizePath(edited, temp.FullName))).IsFalse();
            await Assert.That(hashes.Count).IsEqualTo(1);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    public async Task An_Unusable_Graph_Lock_Lets_Evaluation_Continue_Without_Caching()
    {
        var temp = Directory.CreateTempSubdirectory("impact-graph-lock-");
        try
        {
            var lockPath = Path.Combine(temp.FullName, "graph-x.bin.lock");
            Directory.CreateDirectory(lockPath);
            await Assert.That(await GraphStore.TryLockAsync(lockPath, CancellationToken.None)).IsNull();

            var usable = Path.Combine(temp.FullName, "graph-y.bin.lock");
            using var held = await GraphStore.TryLockAsync(usable, CancellationToken.None);
            await Assert.That(held).IsNotNull();
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    public async Task Importing_A_Semantic_Index_Never_Replaces_A_Local_One()
    {
        var temp = Directory.CreateTempSubdirectory("impact-import-");
        try
        {
            var local = Path.Combine(temp.FullName, "symbols-AA.bin");
            var archived = Path.Combine(temp.FullName, "archived.bin");
            await CacheFile.WriteAsync(local, "local");
            await CacheFile.WriteAsync(archived, "archived");
            var bytes = await File.ReadAllBytesAsync(archived);

            // The destination already exists, as when a worker publishes it between import's check and its write.
            await Assert.That(await CacheFile.WriteRawAsync(local, bytes, overwrite: false)).IsFalse();
            await Assert.That(await CacheFile.ReadAsync<string>(local)).IsEqualTo("local");
            await Assert.That(Directory.GetFiles(temp.FullName).Select(f => Path.GetFileName(f))).IsEquivalentTo(new[] { "symbols-AA.bin", "archived.bin" });

            var absent = Path.Combine(temp.FullName, "symbols-BB.bin");
            await Assert.That(await CacheFile.WriteRawAsync(absent, bytes, overwrite: false)).IsTrue();
            await Assert.That(await CacheFile.ReadAsync<string>(absent)).IsEqualTo("archived");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    [Arguments(".editorconfig", "root = true", true)]
    [Arguments(".globalconfig", "", true)]
    [Arguments("Rules.globalconfig", "dotnet_diagnostic.CA1000.severity = none", true)]
    [Arguments("Rules.ini", "# rules\nis_global = true\nbuild_property.Flag = on", true)]
    [Arguments("Rules.ini", "[*.cs]\nis_global = true", false)]
    [Arguments("Banned.txt", "M:System.Console.Beep", false)]
    public async Task Deleted_Analyzer_Configs_Are_Restored_As_Analyzer_Configs(string name, string text, bool expected)
    {
        // A project can list a global config under any name in GlobalAnalyzerConfigFiles.
        await Assert.That(WorkspaceAnalysis.IsAnalyzerConfig(Path.Combine("repo", "Lib", name), text)).IsEqualTo(expected);
    }

    [Test]
    public async Task Warm_Compilation_Keeps_The_Signing_Key_For_InternalsVisibleTo()
    {
        var temp = Directory.CreateTempSubdirectory("impact-signing-");
        try
        {
            var project = Path.Combine(temp.FullName, "Lib", "Lib.csproj");
            await Assert.That(WorkspaceCache.SigningKeyPath("key.snk", project)).IsEqualTo(Path.Combine(temp.FullName, "Lib", "key.snk"));
            var key = Path.Combine(temp.FullName, "key.snk");
            await Assert.That(WorkspaceCache.SigningKeyPath(key, project)).IsEqualTo(key);

            await File.WriteAllBytesAsync(key, [1, 2, 3]);
            var first = WorkspaceCache.SigningKeyEntry(key, temp.FullName);
            await File.WriteAllBytesAsync(key, [4, 5, 6]);
            var second = WorkspaceCache.SigningKeyEntry(key, temp.FullName);
            // Another key gives another public key, so the cached compilation no longer matches.
            await Assert.That(second.NormalizedPath).IsEqualTo(first.NormalizedPath);
            await Assert.That(second.ContentHash).IsNotEqualTo(first.ContentHash);

            // The warm path compiles with the key, so the assembly has the public key that InternalsVisibleTo names.
            using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048))
            {
                await File.WriteAllBytesAsync(key, rsa.ExportCspBlob(true));
            }

            var source = Path.Combine(temp.FullName, "Lib", "Code.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, "namespace Lib; public static class Code { }");
            var references = ImpactReachabilityTests.References.OfType<PortableExecutableReference>()
                .Select(r => new WorkspaceCache.MetadataRefSpec(r.FilePath!, [], false)).ToArray();
            var spec = new WorkspaceCache.ProjectSpec("lib", "Lib/Lib.csproj", false, "Lib", "Lib", "net10.0", "", (int)LanguageVersion.Preview, [],
                (int)DocumentationMode.Parse, (int)SourceCodeKind.Regular, new(), (int)OutputKind.DynamicallyLinkedLibrary, 0, 4, 0, false, false, 0, 0,
                new(), true, null, 0, ["Lib/Code.cs"], [], [], references, [], [], [], CryptoKeyFile: "key.snk", PublicSign: true);
            using var workspace = new AdhocWorkspace();
            var id = WorkspaceCache.EnsureAdhocProject(workspace, spec, new Dictionary<string, WorkspaceCache.ProjectSpec> { ["lib"] = spec },
                new(), temp.FullName, false, null, new WorkspaceCache.CachedAnalyzerAssemblyLoader());
            var compilation = (await workspace.CurrentSolution.GetProject(id)!.GetCompilationAsync())!;
            await Assert.That(compilation.Assembly.Identity.PublicKey.IsEmpty).IsFalse();
            await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    [Timeout(300_000)] // Bounds a hang only; a healthy run finishes in well under a second.
    public async Task Single_Flight_Cache_Lock_Serializes_Concurrent_Writers(CancellationToken testToken)
    {
        // Issue #8197: concurrent workers sharing a cache serialize per-project cache population. Ordering is asserted with signals,
        // never with elapsed time; the token only stops work that hangs.
        var temp = Directory.CreateTempSubdirectory("impact-lock-");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var lockPath = Path.Combine(temp.FullName, "symbols-test.bin.lock");
        var active = 0;
        var maxActive = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? first = null;
        Task<IDisposable>? secondAcquire = null;
        try
        {
            first = Task.Run(async () =>
            {
                using var _ = await CacheFile.AcquireLockAsync(lockPath, stop.Token);
                var current = Interlocked.Increment(ref active);
                maxActive = Math.Max(maxActive, current);
                entered.SetResult();
                await release.Task.WaitAsync(stop.Token);
                Interlocked.Decrement(ref active);
            }, stop.Token);

            await entered.Task.WaitAsync(stop.Token);

            // The first holder is paused inside the lock: a second acquisition started now must stay pending until it is released.
            secondAcquire = CacheFile.AcquireLockAsync(lockPath, stop.Token);
            await Assert.That(secondAcquire.IsCompleted).IsFalse();
            release.TrySetResult();

            using (await secondAcquire)
            {
                var current = Interlocked.Increment(ref active);
                maxActive = Math.Max(maxActive, current);
                Interlocked.Decrement(ref active);
            }

            await first;
            await Assert.That(maxActive).IsEqualTo(1);
        }
        finally
        {
            await StopAndDeleteAsync(temp, stop, release, first, secondAcquire);
        }
    }

    [Test]
    [Timeout(300_000)] // Bounds a hang only; a healthy run finishes in well under a second.
    public async Task Cache_Lock_Classifies_A_Held_Lock_File_As_Contention(CancellationToken testToken)
    {
        // A lock held by another process must be waited for, not reported as a permanent failure.
        var temp = Directory.CreateTempSubdirectory("impact-lock-");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var lockPath = Path.Combine(temp.FullName, "held.lock");
        var holder = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Task<IDisposable>? acquire = null;
        try
        {
            IOException? contention = null;
            try
            {
                using var second = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error)
            {
                contention = error;
            }

            await Assert.That(contention).IsNotNull();
            await Assert.That(CacheFile.IsContention(contention!, lockPath))
                .IsTrue().Because($"HResult 0x{contention!.HResult:X8}: {contention.Message}");

            // Held by the file stream: the acquisition waits, and is granted once the holder lets go.
            acquire = CacheFile.AcquireLockAsync(lockPath, stop.Token);
            await Assert.That(acquire.IsCompleted).IsFalse();
            holder.Dispose();
            (await acquire).Dispose();
        }
        finally
        {
            holder.Dispose();
            await StopAndDeleteAsync(temp, stop, null, null, acquire);
        }
    }

    [Test]
    [Timeout(300_000)] // Bounds a hang only; a healthy run finishes in well under a second.
    public async Task Cache_Lock_Fails_Instead_Of_Waiting_When_A_Directory_Occupies_The_Lock_Path(CancellationToken testToken)
    {
        // A directory at the lock path never clears: acquisition must fail so the caller's fallback runs. The failure is asserted
        // directly; a wait that never ends is stopped by the test's token, not inferred from a deadline.
        var temp = Directory.CreateTempSubdirectory("impact-lock-");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        Task<IDisposable>? retry = null;
        try
        {
            var lockPath = Path.Combine(temp.FullName, "blocked.lock");
            Directory.CreateDirectory(lockPath);
            Exception? failure = null;
            try
            {
                (await CacheFile.AcquireLockAsync(lockPath, stop.Token)).Dispose();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failure = error;
            }

            await Assert.That(failure).IsNotNull();
            if (failure is IOException io)
            {
                await Assert.That(CacheFile.IsContention(io, lockPath)).IsFalse();
            }

            // The in-process gate is released after the failure.
            Directory.Delete(lockPath);
            retry = CacheFile.AcquireLockAsync(lockPath, stop.Token);
            (await retry).Dispose();
        }
        finally
        {
            await StopAndDeleteAsync(temp, stop, null, null, retry);
        }
    }

    // Releases a paused holder, cancels whatever is still waiting, awaits every started task and disposes any lease one of them was
    // granted, so nothing touches the fixture directory after it is deleted.
    private static async Task StopAndDeleteAsync(DirectoryInfo temp, CancellationTokenSource stop, TaskCompletionSource? release,
        Task? holder, params Task<IDisposable>?[] acquisitions)
    {
        release?.TrySetResult();
        await stop.CancelAsync();
        foreach (var task in acquisitions)
        {
            if (task == null)
            {
                continue;
            }

            try
            {
                (await task).Dispose();
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
            {
            }
        }

        if (holder != null)
        {
            try
            {
                await holder;
            }
            catch (OperationCanceledException)
            {
            }
        }

        temp.Delete(true);
    }

    [Test]
    public async Task Cache_Export_And_Import_Include_Portable_Semantic_Call_Indexes()
    {
        // Issue #8200: cache export/import carries portable symbols-*.bin call indexes across checkouts.
        var temp = Directory.CreateTempSubdirectory("impact-exchange-");
        try
        {
            var sourceCache = Path.Combine(temp.FullName, "src-cache");
            var destCache = Path.Combine(temp.FullName, "dst-cache");
            var archive = Path.Combine(temp.FullName, "calls.br");
            var symbolFile = WorkspaceCache.ProjectSymbolFile(sourceCache, "src/Lib/Lib.csproj", "Lib", "net10.0", "Release", null);
            var index = new WorkspaceAnalysis.ProjectIndex(
                new Dictionary<string, WorkspaceAnalysis.FileIndex>(StringComparer.Ordinal)
                {
                    ["src/Lib/Lib.cs"] = new("hash1", new SourceImpact().Snapshot(), RawSha256: "raw1")
                },
                CompilationKey: "comp-key");
            await CacheFile.WriteAsync(symbolFile, index);

            await Tooling.CacheAsync("export", archive, new TestIndex(sourceCache, []), sourceCache, [], default);
            await Assert.That(File.Exists(archive)).IsTrue();

            await Tooling.CacheAsync("import", archive, new TestIndex(destCache, []), destCache, [], default);
            var importedPath = WorkspaceCache.ProjectSymbolFile(destCache, "src/Lib/Lib.csproj", "Lib", "net10.0", "Release", null);
            var imported = await CacheFile.ReadAsync<WorkspaceAnalysis.ProjectIndex>(importedPath);
            await Assert.That(imported).IsNotNull();
            await Assert.That(imported!.CompilationKey).IsEqualTo("comp-key");
            await Assert.That(imported.Files.ContainsKey("src/Lib/Lib.cs")).IsTrue();

            // Verify config text normalization strips checkout root paths.
            var normA = WorkspaceCache.NormalizeConfigText("build_property.projectdir = /repoA/src/Lib/", "/repoA");
            var normB = WorkspaceCache.NormalizeConfigText("build_property.projectdir = /repoB/src/Lib/", "/repoB");
            await Assert.That(normA).IsEqualTo(normB);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    public async Task Plan_Exporter_Writes_Replayable_Plans_And_Reports_Verified_Empty_Selections()
    {
        // Issue #8195: export per-project ImpactPlan JSON files from one analysis and identify verified empty selections.
        var temp = Directory.CreateTempSubdirectory("impact-export-");
        try
        {
            var exportDir = Path.Combine(temp.FullName, "plans");
            var cacheDir = Path.Combine(temp.FullName, "cache");
            var dllA = Path.Combine(temp.FullName, "SuiteA.dll");
            var dllB = Path.Combine(temp.FullName, "SuiteB.dll");
            await File.WriteAllBytesAsync(dllA, [1, 2, 3, 4]);
            await File.WriteAllBytesAsync(dllB, [5, 6, 7, 8]);

            var projA = new ProjectInfo("tests/SuiteA/SuiteA.csproj")
            {
                IsTest = true,
                Assemblies = { "SuiteA" },
                Outputs = { dllA },
                OutputFrameworks = { [dllA] = "net10.0" }
            };
            var projB = new ProjectInfo("tests/SuiteB/SuiteB.csproj")
            {
                IsTest = true,
                Assemblies = { "SuiteB" },
                Outputs = { dllB },
                OutputFrameworks = { [dllB] = "net10.0" }
            };
            ProjectInfo[] projects = [projA, projB];
            var index = new TestIndex(cacheDir, projects);

            // Seed cached per-target manifests matching both projects' fingerprints.
            var testsA = new[]
            {
                // An AlwaysRun link makes the planner keep Hit; nothing changed, so it excludes Skip.
                new ImpactTest("SuiteA.Tests.Hit", "SuiteA.Tests", "Hit", new() { ["Always"] = [] }),
                new ImpactTest("SuiteA.Tests.Skip", "SuiteA.Tests", "Skip", [])
            };
            var testsB = new[]
            {
                new ImpactTest("SuiteB.Tests.Other", "SuiteB.Tests", "Other", [])
            };
            await CacheFile.WriteAsync(Path.Combine(index.DirectoryFor(projA), "manifest.bin"),
                new { Fingerprint = index.ManifestFingerprint(projA), Tests = testsA, Manifests = new[] { new analysis::TUnit.Engine.ImpactData.ImpactManifest("SuiteA", testsA, 1, "net10.0") } });
            await CacheFile.WriteAsync(Path.Combine(index.DirectoryFor(projB), "manifest.bin"),
                new { Fingerprint = index.ManifestFingerprint(projB), Tests = testsB, Manifests = new[] { new analysis::TUnit.Engine.ImpactData.ImpactManifest("SuiteB", testsB, 1, "net10.0") } });

            var source = new SourceImpact();
            var planner = new TestPlanner(projects, new(), [], [], [], source, false, true);
            var runner = new Runner(projects, index, planner, [new Selection(projA.Path, true, "Changed", [])], "base");
            // The runner's own selection decides what each plan excludes, as `export` does.
            var selections = await runner.SelectAsync("list", semantic: false, coverage: false, manifest: null, native: null, shadow: false, exportPlans: true);
            await Assert.That(runner.Excluded[projA.Path]).IsEquivalentTo(["SuiteA.Tests.Skip"]);
            var exported = await PlanExporter.ExportAsync(exportDir, projects, selections, runner, index, full: false, pruneSemantic: true, coverage: false, default);

            await Assert.That(exported).Count().IsEqualTo(2);
            var planA = exported.Single(e => e.Project == projA.Path);
            var planB = exported.Single(e => e.Project == projB.Path);
            await Assert.That(planA.Plan).IsEqualTo(Path.Combine(exportDir, "SuiteA.json"));
            await Assert.That(planA.Empty).IsFalse();
            await Assert.That(planA.SelectedTests).IsEqualTo(1);
            await Assert.That(planA.PlanSha256).IsNotNull();

            await Assert.That(planB.Plan).IsEqualTo(Path.Combine(exportDir, "SuiteB.json"));
            await Assert.That(planB.Empty).IsTrue();
            await Assert.That(planB.SelectedTests).IsEqualTo(0);
            await Assert.That(planB.TotalTests).IsEqualTo(1);

            // Read each file the way the engine replays it, against that host's hash and test inventory, and check what it skips.
            var replayA = await Expected("SuiteA", dllA, testsA).ReadAsync(planA.Plan!, default);
            await Assert.That(replayA.Excluded).IsEquivalentTo(["SuiteA.Tests.Skip"]);
            await Assert.That(replayA.Digest).IsEqualTo(planA.PlanSha256);
            var replayB = await Expected("SuiteB", dllB, testsB).ReadAsync(planB.Plan!, default);
            await Assert.That(replayB.Excluded).IsEquivalentTo(["SuiteB.Tests.Other"]);
            await Assert.That(replayB.Digest).IsEqualTo(planB.PlanSha256);

            static analysis::TUnit.Engine.Services.ImpactPlan Expected(string assembly, string host, ImpactTest[] tests) =>
                new(1, assembly, "net10.0", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(host))),
                    tests.Select(t => t.Id).Order(StringComparer.Ordinal).ToArray(), []);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    public async Task Plan_Exporter_Gives_Every_Host_Its_Own_Plan_File_When_Flattened_Names_Collide()
    {
        // a/Tests.csproj flattens to a.Tests, the same name as the uniquely named c/a.Tests.csproj.
        var temp = Directory.CreateTempSubdirectory("impact-export-");
        try
        {
            var exportDir = Path.Combine(temp.FullName, "plans");
            var index = new TestIndex(Path.Combine(temp.FullName, "cache"), []);
            var projects = new List<ProjectInfo>();
            foreach (var (path, assembly) in new[] { ("a/Tests.csproj", "TestsA"), ("b/Tests.csproj", "TestsB"), ("c/a.Tests.csproj", "TestsC") })
            {
                var dll = Path.Combine(temp.FullName, assembly + ".dll");
                await File.WriteAllBytesAsync(dll, System.Text.Encoding.UTF8.GetBytes(assembly));
                projects.Add(new ProjectInfo(path)
                {
                    IsTest = true,
                    Assemblies = { assembly },
                    Outputs = { dll },
                    OutputFrameworks = { [dll] = "net10.0" }
                });
            }

            index = new TestIndex(Path.Combine(temp.FullName, "cache"), projects.ToArray());
            foreach (var project in projects)
            {
                var assembly = project.Assemblies.Single();
                var tests = new[] { new ImpactTest($"{assembly}.Tests.Run", $"{assembly}.Tests", "Run", []) };
                await CacheFile.WriteAsync(Path.Combine(index.DirectoryFor(project), "manifest.bin"),
                    new { Fingerprint = index.ManifestFingerprint(project), Tests = tests, Manifests = new[] { new analysis::TUnit.Engine.ImpactData.ImpactManifest(assembly, tests, 1, "net10.0") } });
            }

            var all = projects.ToArray();
            var selections = all.Select(p => new Selection(p.Path, true, "Changed", [])).ToArray();
            var runner = new Runner(all, index, new TestPlanner(all, new(), [], [], [], new SourceImpact(), false, true), selections, "base");
            var exported = await PlanExporter.ExportAsync(exportDir, all, selections, runner, index, full: false, pruneSemantic: true, coverage: false, default);

            await Assert.That(exported).Count().IsEqualTo(3);
            await Assert.That(exported.Select(e => e.Plan).Distinct(StringComparer.OrdinalIgnoreCase).Count()).IsEqualTo(3);
            foreach (var item in exported)
            {
                // Each reported file still holds that host's plan and digest.
                var bytes = await File.ReadAllBytesAsync(item.Plan!);
                await Assert.That(analysis::TUnit.Engine.Services.ImpactPlan.Digest(bytes)).IsEqualTo(item.PlanSha256);
                using var document = System.Text.Json.JsonDocument.Parse(bytes);
                await Assert.That(document.RootElement.GetProperty("Assembly").GetString()).IsEqualTo(item.Assembly);
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    public async Task Plan_Exporter_Reuses_A_Discovery_That_Found_No_Impact_Metadata()
    {
        // A selected xUnit or MSTest host was already listed by selection and produced no metadata. Export must not
        // start the host a second time; the path does not exist, so a second discovery would fail the export.
        var temp = Directory.CreateTempSubdirectory("impact-export-");
        try
        {
            var dll = Path.Combine(temp.FullName, "Legacy.dll");
            await File.WriteAllBytesAsync(dll, [1, 2, 3, 4]);
            var project = new ProjectInfo(Path.Combine(temp.FullName, "missing", "Legacy.Tests.csproj"))
            {
                IsTest = true,
                Assemblies = { "Legacy" },
                Outputs = { dll },
                OutputFrameworks = { [dll] = "net10.0" }
            };
            ProjectInfo[] projects = [project];
            var index = new TestIndex(Path.Combine(temp.FullName, "cache"), projects);
            index.WithoutMetadata.Add(project.Path);
            var selections = new[] { new Selection(project.Path, true, "Changed", []) };
            var runner = new Runner(projects, index, new TestPlanner(projects, new(), [], [], [], new SourceImpact(), false, true), selections, "base");

            var exported = await PlanExporter.ExportAsync(Path.Combine(temp.FullName, "plans"), projects, selections, runner, index,
                full: false, pruneSemantic: false, coverage: false, default);

            var result = exported.Single();
            await Assert.That(result.Plan).IsNull();
            await Assert.That(result.Empty).IsFalse();
            await Assert.That(await index.LoadManifestsAsync(project, discover: true, refresh: false)).IsNull();
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Test]
    public async Task Plan_Exporter_File_Names_Stay_Unique_Across_Framework_Suffixes()
    {
        // A multi-targeted Foo.csproj and a single-targeted Foo.net10.0.csproj both produce Foo.net10.0.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = PlanExporter.ReserveFileName(used, "Foo.net10.0", "Foo.csproj\0net10.0");
        var second = PlanExporter.ReserveFileName(used, "Foo.net10.0", "Foo.net10.0.csproj\0");
        var third = PlanExporter.ReserveFileName(used, "foo.NET10.0", "other");

        await Assert.That(first).IsEqualTo("Foo.net10.0.json");
        await Assert.That(second).IsNotEqualTo(first);
        await Assert.That(second).StartsWith("Foo.net10.0.");
        await Assert.That(third).IsNotEqualTo(first);
        await Assert.That(third).IsNotEqualTo(second);
    }
}
