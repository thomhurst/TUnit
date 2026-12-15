using System.Diagnostics.CodeAnalysis;
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions.Messages;
using TUnit.Engine;
using TUnit.Engine.CommandLineProviders;
using TUnit.Engine.Framework;
using TUnit.Engine.Reporters.Html;

namespace TUnit.UnitTests;

public class TestShardTests
{
    private sealed class Root;
    private sealed class Left;
    private sealed class Right;
    private sealed class Leaf;
    private sealed class Independent;

    [Test]
    [Arguments("1/2", true, false)]
    [Arguments("2/2", true, false)]
    [Arguments("1/1", true, true)]
    [Arguments("1/2", false, true)]
    public async Task OnlyPartitionedRunsConflictWithImpactShadow(string shard, bool shadow, bool valid)
    {
        var provider = new ShardCommandProvider(new TUnitExtension());
        var result = await provider.ValidateCommandLineOptionsAsync(new Options(shard, shadow));

        await Assert.That(result.IsValid).IsEqualTo(valid);
        if (!valid)
        {
            await Assert.That(result.ErrorMessage).Contains("--impact-shadow");
            await Assert.That(result.ErrorMessage).Contains("--shard");
        }
    }

    private sealed class Options(string shard, bool shadow) : ICommandLineOptions
    {
        public bool IsOptionSet(string optionName) => TryGetOptionArgumentList(optionName, out _);

        public bool TryGetOptionArgumentList(string optionName, [NotNullWhen(true)] out string[]? arguments)
        {
            arguments = optionName switch
            {
                "shard" => [shard],
                "impact" => [],
                "impact-shadow" when shadow => [],
                _ => null
            };
            return arguments != null;
        }
    }

    [Test]
    public async Task DiscoveryOrderDoesNotChangeDependencyPartitions()
    {
        var contexts = new List<TestContext>();

        ExecutableTest Create<T>(ExecutableTest? prerequisite = null) where T : class
        {
            var current = TestContext.Current!;
            var name = typeof(T).Name;
            var metadata = DependsOnTests.CreateTestMetadata<T>(name, name);
            var builder = new TestBuilderContext { TestMetadata = metadata.MethodMetadata };
            var context = new TestContext(name, current.ServiceProvider, current.ClassContext, builder, CancellationToken.None);
            contexts.Add(context);
            return new ExecutableTest((_, _) => throw new NotSupportedException(), (_, _, _, _) => throw new NotSupportedException())
            {
                TestId = name,
                Arguments = [],
                Metadata = metadata,
                Context = context,
                Dependencies = prerequisite is null ? [] :
                    [new ResolvedDependency { Test = prerequisite, Metadata = TestDependency.FromClass(prerequisite.Metadata.TestClassType) }]
            };
        }

        try
        {
            var root = Create<Root>();
            var left = Create<Left>(root);
            var right = Create<Right>(root);
            var leaf = Create<Leaf>(left);
            var independent = Create<Independent>();
            AbstractExecutableTest[][] orders =
            [
                [root, left, right, leaf, independent],
                [independent, leaf, right, left, root],
                [right, root, independent, left, leaf]
            ];

            foreach (var order in orders)
            {
                // Right has the lowest hash in the connected group.
                for (var index = 1; index <= 5; index++)
                {
                    var tests = order.ToList();
                    new TestShard(index, 5).Apply(tests);
                    string[] expected = index switch
                    {
                        3 => [nameof(Leaf), nameof(Left), nameof(Right), nameof(Root)],
                        4 => [nameof(Independent)],
                        _ => []
                    };
                    await Assert.That(tests.Select(t => t.TestId).OrderBy(id => id, StringComparer.Ordinal))
                        .IsEquivalentTo(expected);
                }
            }
        }
        finally
        {
            foreach (var context in contexts)
            {
                context.RemoveFromRegistry();
            }
        }
    }

    [Test]
    [Arguments("0/2")]
    [Arguments("2/1")]
    [Arguments("1/0")]
    [Arguments("1/-1")]
    [Arguments("1/2147483648")]
    [Arguments("1")]
    [Arguments("1/2/3")]
    [Arguments("x/2")]
    [Arguments("1/")]
    [Arguments("/2")]
    [Arguments(" 1/2")]
    public async Task RejectsInvalidShard(string value)
    {
        await Assert.That(TestShard.Parse([value])).IsNull();
    }

    [Test]
    public async Task AcceptsOneBasedBounds()
    {
        await Assert.That(TestShard.Parse(["1/4"])).IsEqualTo(new TestShard(1, 4));
        await Assert.That(TestShard.Parse(["4/4"])).IsEqualTo(new TestShard(4, 4));
    }

    [Test]
    public async Task ShardIsReportedAlongsideUserProperties()
    {
        var node = new TestNode
        {
            Uid = new TestNodeUid("sample"),
            DisplayName = "Sample",
            Properties = new PropertyBag(PassedTestNodeStateProperty.CachedInstance, new TestMetadataProperty("Owner", "Team"))
        };

        var result = HtmlReporter.ExtractTestResult("sample", node, null, null, 0, null, shardLabel: "2/4");

        await Assert.That(result.CustomProperties!.Single(p => p.Key == "TUnit.Shard").Value).IsEqualTo("2/4");
        await Assert.That(result.CustomProperties!.Single(p => p.Key == "Owner").Value).IsEqualTo("Team");
    }
}
