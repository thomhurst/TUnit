using System.Globalization;
using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

public class DependsOnTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task Test()
    {
        await RunTestsWithFilter(
            "/*/*/DependsOnTests/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(2),
                result => result.ResultSummary.Counters.Passed.ShouldBe(2),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(0),
                result =>
                {
                    // Compares the two events, not a duration, so a slow runner cannot fail it.
                    var test1End = DateTime.Parse(result.Results.First(x => x.TestName!.StartsWith("Test1")).EndTime!, CultureInfo.InvariantCulture);
                    var test2Start = DateTime.Parse(result.Results.First(x => x.TestName!.StartsWith("Test2")).StartTime!, CultureInfo.InvariantCulture);

                    test2Start.ShouldBeGreaterThanOrEqualTo(test1End, "Test2 should start after Test1 has finished");
                }
            ]);
    }
}
