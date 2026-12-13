using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Cli;
using TUnit.Engine.ImpactData;

namespace TUnit.UnitTests;

public class ImpactAnalysisTests
{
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
        var result = Impact.Analyze([new("Api.csproj"), new("Other.csproj")], config, ["src/Removed.cs"], deletedFile: "src/Removed.cs");
        await Assert.That(result.Length).IsEqualTo(2);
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
                  "web":{"type":"project.v0","path":"Web.csproj","env":{"api":"{orders.bindings.http.url}"}}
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
                int Test() => Helper();
                int Other() => 55;
                int Unrelated() => Other();
                int Dynamic() => Missing();
            }
            """;
        var after = before.Replace("12", "42");
        var source = new SourceImpact();
        await Assert.That(source.Compare(before, after)).IsTrue();
        var tree = CSharpSyntaxTree.ParseText(after);
        var compilation = CSharpCompilation.Create("Test", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        source.Index(compilation.GetSemanticModel(tree));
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
