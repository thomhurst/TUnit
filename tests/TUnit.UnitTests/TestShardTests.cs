using Microsoft.Testing.Platform.Extensions.Messages;
using TUnit.Engine;
using TUnit.Engine.Reporters.Html;

namespace TUnit.UnitTests;

public class TestShardTests
{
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
