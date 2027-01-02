using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests.Scheduling;

public class SharedWorkSlotTests(TestMode testMode) : InvokableTestBase(testMode)
{
    /// <summary>
    /// Tests that wait for a shared fixture or a [Before(Class)] hook that another test runs
    /// leave their parallel slots to unrelated tests. Four slots, of which the test that starts
    /// the fixture and the one that starts the hook keep one each.
    /// </summary>
    [Test]
    public async Task Tests_Waiting_For_Shared_Work_Do_Not_Hold_Back_Unrelated_Tests()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.SharedWorkSlots/*/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(81),
                result => result.ResultSummary.Counters.Passed.ShouldBe(81),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
            ],
            new RunOptions().WithArgument("--maximum-parallel-tests").WithArgument("4"));
    }
}
