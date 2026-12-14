using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

public class ShardTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task ShardsPartitionFilteredClassesAndTheirPrerequisites()
    {
        // Fixed expectations pin the same assignment across processes and discovery modes.
        await CheckShard("1/2", "First", "Second");
        await CheckShard("2/2", "Left", "Prerequisite", "Right");
        await CheckShard("1/1", "First", "Left", "Prerequisite", "Right", "Second");
    }

    private Task CheckShard(string shard, params string[] expected)
    {
        return RunTestsWithFilter(
            "/*/*/Shard*/*[Category=ShardSample]",
            [
                result => result.ResultSummary.Counters.Passed.ShouldBe(expected.Length),
                result => result.Results.Select(x => x.TestName).OrderBy(x => x, StringComparer.Ordinal)
                    .ShouldBe(expected)
            ],
            new RunOptions().WithArgument("--shard").WithArgument(shard));
    }
}
