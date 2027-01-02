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

    /// <summary>
    /// Fail-fast stops tests that wait for a shared fixture without a slot. They never started, so
    /// they are skipped and run no After(Test) hooks. Only the tests that hold one of the four
    /// slots when the run is cancelled can be reported as failed, and those do run their hooks.
    /// </summary>
    [Test]
    public async Task FailFast_SkipsTestsThatWaitForSharedWork_WithoutTheirHooks()
    {
        // Each After(Test) hook leaves a file here, counted after the test process has exited.
        var hooksDirectory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"tunit-shared-work-after-hooks-{Guid.NewGuid():N}")).FullName;

        try
        {
            await RunTestsWithFilter(
                "/*/TUnit.TestProject.SharedWorkSlotsFailFast/*/*",
                [
                    result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                    result => result.Results.Length.ShouldBe(41),
                    result => result.Results.Count(x => x.Outcome == "NotExecuted").ShouldBeGreaterThanOrEqualTo(36),
                    result => Directory.GetFiles(hooksDirectory).Length
                        .ShouldBe(40 - result.Results.Count(x => x.Outcome == "NotExecuted")),
                ],
                new RunOptions()
                    .WithArgument("--fail-fast")
                    .WithArgument("--maximum-parallel-tests")
                    .WithArgument("4")
                    .WithEnvironmentVariable("TUNIT_SHARED_WORK_AFTER_HOOKS_PATH", hooksDirectory));
        }
        finally
        {
            Directory.Delete(hooksDirectory, recursive: true);
        }
    }
}
