using Microsoft.Testing.Platform.Extensions.Messages;
using TUnit.Engine;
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
    public async Task DiscoveryOrderDoesNotChangeDependencyPartitions()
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

        try
        {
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
            foreach (var test in orders[0])
            {
                test.Context.RemoveFromRegistry();
            }
        }
    }

    private static ExecutableTest Create<T>(ExecutableTest? prerequisite = null) where T : class
    {
        var current = TestContext.Current!;
        var name = typeof(T).Name;
        var metadata = DependsOnTests.CreateTestMetadata<T>(name, name);
        var builder = new TestBuilderContext { TestMetadata = metadata.MethodMetadata };
        return new ExecutableTest(_ => throw new NotSupportedException(), (_, _, _, _) => throw new NotSupportedException())
        {
            TestId = name,
            Arguments = [],
            Metadata = metadata,
            Context = new TestContext(name, current.ServiceProvider, current.ClassContext, builder, CancellationToken.None),
            Dependencies = prerequisite is null ? [] :
                [new ResolvedDependency { Test = prerequisite, Metadata = TestDependency.FromClass(prerequisite.Metadata.TestClassType) }]
        };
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
