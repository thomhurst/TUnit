using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

public class SlowSharedFixtureTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task Eager_Fixtures_Start_Before_Their_Tests()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.SlowSharedFixtures/EagerFixture*/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(7),
                result => result.ResultSummary.Counters.Passed.ShouldBe(6),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(1),
            ]);
    }

    /// <summary>
    /// The failure belongs to the tests that use the fixture, not to the run or to an unobserved task.
    /// </summary>
    [Test]
    public async Task Failed_Eager_Fixture_Fails_Only_The_Tests_That_Use_It()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.SlowSharedFixtures/FailingEagerFixtureTests/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(3),
                result => result.ResultSummary.Counters.Passed.ShouldBe(1),
                result => result.ResultSummary.Counters.Failed.ShouldBe(2),
            ],
            new RunOptions().WithArgument("--fail-on-unobserved-task-exceptions"));
    }
}
