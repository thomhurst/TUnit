extern alias analysis;

using analysis::TUnit.ImpactAnalysis;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class ImpactTests
{
    [Test]
    public async Task Wall_time_estimate_accounts_for_overlapping_projects_and_rescheduling()
    {
        await Assert.That(ImpactSchedule.EstimateSavings([(10, true), (8, false)], 2)).IsEqualTo(0d);
        await Assert.That(ImpactSchedule.EstimateSavings([(10, true), (8, false)], 1)).IsEqualTo(8d);
        await Assert.That(ImpactSchedule.EstimateSavings([(10, true), (8, false), (6, true)], 2)).IsEqualTo(4d);
        await Assert.That(ImpactSchedule.EstimateSavings([(5, false), (8, false)], 2)).IsEqualTo(8d);
        await Assert.That(ImpactSchedule.EstimateSavings([], 2)).IsEqualTo(0d);
    }

    private const string Suite = "tests/Integration.csproj";

    private static Selection[] Plan(params string[] changes)
    {
        ProjectInfo[] projects =
        [
            new("Domain.csproj") { Inputs = { "src/Order.cs" } },
            new("Api.csproj") { References = { "Domain.csproj" } },
            new("Unit.csproj") { References = { "Api.csproj" }, IsTest = true },
            new(Suite) { Inputs = { "tests/Setup.cs" } },
            new("Other.fsproj")
        ];
        var config = new ImpactConfig
        {
            Components =
            {
                ["orders"] = new Component { Projects = ["Api.csproj"] },
                ["checkout"] = new Component { DependsOn = ["orders"], Tests = [Suite] },
                ["payments"] = new Component { Files = ["contracts/**/*.json"], Tests = [Suite] }
            }
        };
        return Impact.Analyze(projects, config, changes);
    }

    [Test]
    public async Task Follows_Transitive_References_And_Logical_Links()
    {
        var selected = Plan("src/Order.cs");
        await Assert.That(selected.Select(p => p.Project)).IsEquivalentTo(["Domain.csproj", "Api.csproj", "Unit.csproj", Suite]);
        var linked = selected.Single(p => p.Project == Suite);
        await Assert.That(linked.IsTest).IsTrue();
        await Assert.That(linked.Reason).Contains("src/Order.cs");
        await Assert.That(linked.Reason).Contains("component checkout");
        await Assert.That(linked.ExcludedComponents).IsEquivalentTo(["payments"]);
    }

    [Test]
    public async Task Glob_Alone_Selects_A_Suite()
    {
        var linked = Plan("contracts/v2/payment.json").Single();
        await Assert.That(linked.Project).IsEqualTo(Suite);
        await Assert.That(linked.ExcludedComponents).IsEquivalentTo(["checkout"]);
    }

    [Test]
    public async Task Fallback_Ownership_Is_Resolved_Per_File()
    {
        ProjectInfo[] projects = [new(Suite), new("Backend.csproj") { IsTest = true }];
        var config = new ImpactConfig
        {
            Ignore = ["web/**"],
            Components =
            {
                ["Shell"] = new Component { FallbackFiles = ["web/**"], Tests = [Suite] },
                ["Chat"] = new Component { Files = ["web/chat/**"], Tests = [Suite] }
            }
        };

        const string chat = "web/chat/message.ts";
        const string router = "web/router.ts";
        var specific = Impact.Analyze(projects, config, [chat]).Single();
        await Assert.That(specific.ActiveComponents).IsEquivalentTo(["Chat"]);
        await Assert.That(specific.ExcludedComponents).IsEquivalentTo(["Shell"]);
        var shared = Impact.Analyze(projects, config, [router]).Single();
        await Assert.That(shared.ActiveComponents).IsEquivalentTo(["Shell"]);
        await Assert.That(shared.ExcludedComponents).IsEquivalentTo(["Chat"]);
        var combined = Impact.Analyze(projects, config, [chat, router]).Single();
        await Assert.That(combined.ActiveComponents.SequenceEqual(["Chat", "Shell"])).IsTrue();
        await Assert.That(combined.RunAll).IsFalse();
    }

    [Test]
    public async Task Aspire_Project_Ownership_Precedes_Fallback_And_Survives_A_Suite_Edit()
    {
        ProjectInfo[] projects = [new(Suite) { Inputs = { "tests/Setup.cs" } }, new("Api.csproj") { Inputs = { "Api.cs" } }];
        var config = new ImpactConfig
        {
            Components =
            {
                ["orders"] = new Component { Tests = [Suite] },
                ["shared"] = new Component { FallbackFiles = ["Api*"], Tests = [Suite] }
            }
        };
        ServiceDiscovery.AddHost(config, projects, "Host/AppHost.cs", """
            builder.AddProject<Projects.Api>("orders");
            """);

        var linked = Impact.Analyze(projects, config, ["Api.cs"]).Single(p => p.Project == Suite);
        await Assert.That(linked.ActiveComponents).IsEquivalentTo(["orders"]);
        await Assert.That(linked.RunAll).IsFalse();
        var mixed = Impact.Analyze(projects, config, ["Api.cs", "tests/Setup.cs"]).Single(p => p.Project == Suite);
        await Assert.That(mixed.ActiveComponents).IsEquivalentTo(["orders"]);
        await Assert.That(mixed.RunAll).IsTrue();
    }

    [Test]
    [Arguments("contracts/payment.json")]
    [Arguments("tests/Setup.cs")]
    public async Task Combining_Changes_Widens_Selection(string file)
    {
        var linked = Plan("src/Order.cs", file).Single(p => p.Project == Suite);
        await Assert.That(linked.ExcludedComponents).IsEmpty();
    }

    [Test]
    [Arguments("unknown")]
    [Arguments("Directory.Build.props")]
    [Arguments("tunit.impact.json")]
    [Arguments("global.json")]
    [Arguments("nuget.config")]
    public async Task Uncertain_Changes_Select_Everything(string file)
    {
        var selected = Plan(file);
        await Assert.That(selected.Length).IsEqualTo(5);
        await Assert.That(selected.SelectMany(p => p.ExcludedComponents)).IsEmpty();
    }

    [Test]
    public async Task Project_File_Selects_The_Project_And_Its_Dependents()
    {
        var selected = Plan("Domain.csproj");
        await Assert.That(selected.Select(p => p.Project)).IsEquivalentTo(["Domain.csproj", "Api.csproj", "Unit.csproj", Suite]);
        await Assert.That(selected.Any(p => p.Reason.StartsWith("Full run (", StringComparison.Ordinal))).IsFalse();
        await Assert.That(Plan("tests/Integration.csproj").Select(p => p.Project)).IsEquivalentTo([Suite]);
    }

    [Test]
    [Arguments("tests/Directory.Build.targets")]
    [Arguments("tests/Focused.props")]
    public async Task Imported_Build_File_Selects_Only_Its_Importers(string file)
    {
        ProjectInfo[] projects =
        [
            new("src/Domain.csproj") { Inputs = { "Directory.Build.props" } },
            new("tests/Unit.csproj") { References = { "src/Domain.csproj" }, IsTest = true, Inputs = { "Directory.Build.props", file } },
            new("tests/Other.csproj") { IsTest = true, Inputs = { "Directory.Build.props" } }
        ];

        var selected = Impact.Analyze(projects, new ImpactConfig(), [file]);

        await Assert.That(selected.Select(p => p.Project)).IsEquivalentTo(["tests/Unit.csproj"]);
        await Assert.That(Impact.Analyze(projects, new ImpactConfig(), ["Directory.Build.props"]).Length).IsEqualTo(3);
    }

    [Test]
    public async Task Build_File_Claimed_Only_By_A_Glob_Selects_Everything()
    {
        ProjectInfo[] projects = [new("src/Domain.csproj"), new("tests/Unit.csproj") { IsTest = true }];
        var config = new ImpactConfig { Components = { ["build"] = new Component { Files = ["eng/**"], Tests = ["tests/Unit.csproj"] } } };

        var selected = Impact.Analyze(projects, config, ["eng/Unused.targets"]);

        await Assert.That(selected.Length).IsEqualTo(2);
        await Assert.That(selected.All(p => p.Reason.StartsWith("Full run (", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Build_Input_Only_Fixture_Selects_Its_Harness_Without_Becoming_A_Test_Host()
    {
        var fixture = new ProjectInfo("Fixture.csproj") { BuildInputOnly = true, Inputs = { "Fixture.cs" } };
        var harness = new ProjectInfo("Harness.csproj") { IsTest = true, References = { fixture.Path } };
        ProjectInfo[] projects = [fixture, harness];
        GraphStore.MergeBaseline(projects, [new(fixture.Path) { IsTest = true }]);
        var config = new ImpactConfig
        {
            Components = { ["service"] = new Component { Files = ["service/**"], Tests = [fixture.Path] } }
        };

        var selected = Impact.Analyze(projects, config, ["Fixture.cs"]);

        await Assert.That(selected.Single(s => s.Project == fixture.Path).IsTest).IsFalse();
        await Assert.That(selected.Single(s => s.Project == harness.Path).IsTest).IsTrue();
        await Assert.That(Impact.Analyze(projects, config, ["service/schema.json"])).IsEmpty();
        await Assert.That(fixture.IsTest).IsFalse();
    }

    [Test]
    [Arguments("[CoversProject(\"src/Api/Api.csproj\")]", true)]
    [Arguments("[CoversProject", true)]
    [Arguments("using Link = TUnit.Core.CoversProjectAttribute;", true)]
    [Arguments("global using Link = global::TUnit.Core.CoversFilesAttribute ;", true)]
    [Arguments("using Link = TUnit.Core.CoversAttribute;", true)]
    [Arguments("using Link = TUnit.Core.CoversProjectAttributeFactory;", false)]
    [Arguments("[CoversFiles // contract paths", true)]
    [Arguments("[CoversComponent /* service */", true)]
    [Arguments("    CoversAttribute   ", true)]
    [Arguments("[Test, AlwaysRun]", true)]
    [Arguments("[Test, global::TUnit.Core.AlwaysRun]", true)]
    [Arguments("    TUnit.Core.AlwaysRun,", true)]
    [Arguments("    Test, AlwaysRun]", true)]
    [Arguments("[Category(Name = \"slow\"), AlwaysRun]", true)]
    [Arguments("void M([AlwaysRun] int value)", true)]
    [Arguments("    Category(Name = \"slow\"), AlwaysRun]", true)]
    [Arguments("var flags = new[] { assignment.AlwaysRun, false };", false)]
    [Arguments("var flag = flags[assignment.AlwaysRun];", false)]
    [Arguments("bool[] flags = [false, assignment.AlwaysRun];", false)]
    [Arguments("Check(false, assignment.AlwaysRun, true);", false)]
    [Arguments("[TUnit.Core.AlwaysRun()]", true)]
    [Arguments("[<AlwaysRun; Test>]", true)]
    [Arguments("[<TUnit.Core.AlwaysRun;", true)]
    [Arguments("<AlwaysRun>", true)]
    [Arguments("<AlwaysRun _", true)]
    [Arguments("<TUnit.Core.CoversProject _ ' arguments follow", true)]
    [Arguments("<AlwaysRun_Other>", false)]
    [Arguments("AlwaysRun _flag;", false)]
    [Arguments("var flag = assignment.AlwaysRun;", false)]
    [Arguments("    AlwaysRun // next line closes the list", true)]
    [Arguments("using Link = TUnit.Core.AlwaysRunAttribute;", true)]
    [Arguments("var assignment = new { AlwaysRun = true };", false)]
    [Arguments("await Assert.That(assignment.AlwaysRun).IsTrue();", false)]
    [Arguments("public bool AlwaysRun { get; set; }", false)]
    [Arguments("[assembly: CoversFiles(\"contracts/**\")]", true)]
    [Arguments("[Covers<OrderService>]", true)]
    [Arguments("    [CoversComponentAttribute(\"orders\")]", true)]
    [Arguments("/// <summary>Covers background connection of clients.</summary>", false)]
    [Arguments("// AlwaysRun is not used here", false)]
    [Arguments("public Task RecoversAsync() => Task.CompletedTask;", false)]
    [Arguments("var discoversCovers = true;", false)]
    public async Task Link_Detection_Ignores_Prose_And_Other_Identifiers(string line, bool expected)
    {
        await Assert.That(Impact.DeclaresLink(line)).IsEqualTo(expected);
    }

    [Test]
    public async Task Git_Tracks_Both_Sides_Of_Renames_And_Untracked_Files()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            await Repository.GitAsync(root, "init", "--quiet");
            await File.WriteAllTextAsync(Path.Combine(root, "My App.csproj"), "<Project />");
            await File.WriteAllTextAsync(Path.Combine(root, "Before.cs"), "// before");
            await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), "ignored.txt");
            await Repository.GitAsync(root, "add", "-f", ".");
            await Repository.GitAsync(root, "-c", "user.name=Test", "-c", "user.email=test@example.org",
                "commit", "--no-gpg-sign", "--no-verify", "-m", "baseline");
            await Repository.GitAsync(root, "mv", "Before.cs", "After.cs");
            await File.WriteAllTextAsync(Path.Combine(root, "new file.cs"), "// new");
            await File.WriteAllTextAsync(Path.Combine(root, "ignored.txt"), "ignored");

            var repository = await Repository.ReadAsync("HEAD", root);

            await Assert.That(repository.Projects).IsEquivalentTo(["My App.csproj"]);
            await Assert.That(repository.Changes).IsEquivalentTo(["After.cs", "Before.cs", "new file.cs"]);
        }
        finally
        {
            // Git can mark objects read-only on Windows.
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;
            }

            directory.Delete(true);
        }
    }

    [Test]
    public async Task Git_Does_Not_List_A_File_Deleted_Without_Staging()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            await Repository.GitAsync(root, "init", "--quiet");
            await File.WriteAllTextAsync(Path.Combine(root, "App.csproj"), "<Project />");
            await File.WriteAllTextAsync(Path.Combine(root, "Kept.cs"), "// kept");
            await File.WriteAllTextAsync(Path.Combine(root, "Deleted.cs"), "// deleted");
            await Repository.GitAsync(root, "add", ".");
            await Repository.GitAsync(root, "-c", "user.name=Test", "-c", "user.email=test@example.org",
                "commit", "--no-gpg-sign", "--no-verify", "-m", "baseline");
            File.Delete(Path.Combine(root, "Deleted.cs"));

            var deleted = await Repository.ReadAsync("HEAD", root);
            await Repository.GitAsync(root, "checkout", "--", "Deleted.cs");
            var restored = await Repository.ReadAsync("HEAD", root);

            await Assert.That(deleted.Files).IsEquivalentTo(["App.csproj", "Kept.cs"]);
            await Assert.That(deleted.Changes).IsEquivalentTo(["Deleted.cs"]);
            await Assert.That(restored.Files).IsEquivalentTo(["App.csproj", "Deleted.cs", "Kept.cs"]);
        }
        finally
        {
            // Git can mark objects read-only on Windows.
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;
            }

            directory.Delete(true);
        }
    }

    [Test]
    public async Task Clean_Tree_Selects_Nothing()
    {
        await Assert.That(Plan()).IsEmpty();
    }

    [Test]
    public async Task Broken_Links_Fail_Even_When_Nothing_Changed()
    {
        var config = new ImpactConfig { Components = { ["orders"] = new Component { Files = ["contracts/**"], Tests = ["typo.csproj"] } } };
        await Assert.That(() => Impact.Analyze([], config, [])).Throws<InvalidDataException>();
    }

    [Test]
    public async Task Excludes_Only_Tests_Whose_Links_Are_All_Inactive()
    {
        HashSet<string> inactive = new(StringComparer.OrdinalIgnoreCase) { "payments", "accounts" };
        const string key = "TUnit.Impact.Component";
        await Assert.That(ImpactFilter.Include(null, inactive)).IsTrue();
        await Assert.That(ImpactFilter.Include(new() { [key] = ["orders", "payments"] }, inactive)).IsTrue();
        await Assert.That(ImpactFilter.Include(new() { [key] = ["unknown"] }, inactive)).IsTrue();
        await Assert.That(ImpactFilter.Include(new() { [key] = ["Payments", "accounts"] }, inactive)).IsFalse();
    }
}

#pragma warning disable TUNITEXP002
[CoversComponent("checkout")]
public class ImpactMetadataTests
{
    [Test, CoversComponent("orders")]
    public async Task Class_And_Method_Links_Are_Additive()
    {
        var properties = TestContext.Current!.Metadata.TestDetails.CustomProperties;
        await Assert.That(properties["TUnit.Impact.Component"]).IsEquivalentTo(["checkout", "orders"]);
    }
}
#pragma warning restore TUNITEXP002
