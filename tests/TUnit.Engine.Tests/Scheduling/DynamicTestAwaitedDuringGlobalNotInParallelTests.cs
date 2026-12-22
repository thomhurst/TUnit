using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests.Scheduling;

/// <summary>
/// Regression for https://github.com/thomhurst/TUnit/issues/8223: a test that waited for a
/// dynamic test it had added hung while a global <c>[NotInParallel]</c> test was queued.
/// </summary>
public class DynamicTestAwaitedDuringGlobalNotInParallelTests(TestMode testMode) : InvokableTestBase(testMode)
{
    // With few slots, the tests queued behind the exclusive test would take all of them.
    [Test]
    [Arguments("4")]
    [Arguments("64")]
    public async Task DynamicTest_RunsWhileAnExclusiveTestIsQueued(string maximumParallelTests)
    {
        await RunTestsWithFilter("/*/TUnit.TestProject.Bugs._8223/*/*",
        [
            result => result.ResultSummary.Outcome.ShouldBe("Completed"),
            result => result.ResultSummary.Counters.Total.ShouldBe(15),
            result => result.ResultSummary.Counters.Passed.ShouldBe(15),
            result => result.ResultSummary.Counters.Failed.ShouldBe(0),
        ],
        new RunOptions().WithArgument("--maximum-parallel-tests").WithArgument(maximumParallelTests));
    }
}
