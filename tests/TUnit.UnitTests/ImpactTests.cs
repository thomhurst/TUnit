using TUnit.Cli;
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
    [Arguments("Domain.csproj")]
    public async Task Uncertain_Changes_Select_Everything(string file)
    {
        var selected = Plan(file);
        await Assert.That(selected.Length).IsEqualTo(5);
        await Assert.That(selected.SelectMany(p => p.ExcludedComponents)).IsEmpty();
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
