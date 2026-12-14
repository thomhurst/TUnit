using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Cli;
using TUnit.Engine.ImpactData;

namespace TUnit.UnitTests;

public class ImpactAnalysisTests
{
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
    public async Task Static_Fixture_Constructor_Is_Shared_Setup()
    {
        var impact = new SourceImpact();
        Index(impact, """
            namespace TUnit.Core { class TestAttribute : System.Attribute { } }
            class Tests { static Tests() { } [TUnit.Core.Test] public void Run() { } }
            """);
        await Assert.That(impact.HasSharedSetup(new ProjectInfo("Tests.csproj") { Assemblies = { "Fixture" } })).IsTrue();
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
            class Fixture { [Setup] void Initialize() { } }
            """;
        var project = new ProjectInfo("Fixture.csproj") { Assemblies = { "Fixture" } };
        var source = new SourceImpact();
        Index(source, code);
        var cached = new SourceImpact();
        cached.Merge(source.Snapshot());
        await Assert.That(cached.HasSharedSetup(project)).IsTrue();
        var clean = new SourceImpact();
        Index(clean, "class Fixture { void BeforeDataSource() { } }");
        await Assert.That(clean.HasSharedSetup(project)).IsFalse();
    }

    private static void Index(SourceImpact impact, string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code);
        var compilation = CSharpCompilation.Create("Fixture", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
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
        var build = Impact.Analyze(projects, config, [file], active, packageConsumers: new() { [file] = ["A.csproj"] });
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
    public async Task Global_Namespace_Ids_Agree_Across_Discovery_Modes()
    {
        var generated = Engine.Services.ImpactSession.NormalizeId("<global namespace>.Tests.1.1.Orders.1.1.0");
        var reflection = Engine.Services.ImpactSession.NormalizeId(".Tests.1.1.Orders.1.1.0");
        await Assert.That(generated).IsEqualTo(reflection);
    }

    [Test]
    public async Task Deleted_Input_Overrides_A_Matching_Glob()
    {
        var config = new ImpactConfig { Components = { ["api"] = new Component { Files = ["src/**"] } } };
        var result = Impact.Analyze([new("Api.csproj"), new("Other.csproj")], config, ["src/Removed.cs"], deletedFiles: ["src/Removed.cs"]);
        await Assert.That(result.Length).IsEqualTo(2);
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
    public async Task Package_Diff_Only_Narrows_Pure_Version_Changes()
    {
        const string xml = """<Project><ItemGroup><PackageVersion Include="A" Version="1"/><PackageVersion Include="B" Version="2"/></ItemGroup></Project>""";
        await Assert.That(BuildInputs.ChangedPackages(xml, xml.Replace("1", "3"))).IsEquivalentTo(["A"]);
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
}
