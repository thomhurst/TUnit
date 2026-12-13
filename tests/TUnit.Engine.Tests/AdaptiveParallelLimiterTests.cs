using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

public class AdaptiveParallelLimiterTests(TestMode testMode) : InvokableTestBase(testMode)
{
    // The tests themselves assert that the limiter never admits more than its highest limit.
    // How far the limit moves depends on the machine, so nothing here depends on it.
    [Test]
    public async Task TestsBehindAnAdaptiveLimiter_AllRun_WithinItsHighestLimit()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject/AdaptiveParallelLimiterTests/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(200),
                result => result.ResultSummary.Counters.Passed.ShouldBe(200),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(0)
            ]);
    }
}
