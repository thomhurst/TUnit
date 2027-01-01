using Shouldly;
using TUnit.Engine.Tests.Enums;
using TUnit.Engine.Tests.Scheduling;

namespace TUnit.Engine.Tests;

/// <summary>
/// #8251: an exception thrown by Dispose or DisposeAsync of a test class is logged with the name
/// of the test, and the test still passes.
/// </summary>
public class Issue8251Tests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    [Arguments("ThrowingAsyncDisposalTests", "Passes_Async", "Intentional DisposeAsync failure (#8251)")]
    [Arguments("ThrowingSyncDisposalTests", "Passes_Sync", "Intentional Dispose failure (#8251)")]
    public async Task Disposal_Exception_Is_Logged_And_Test_Passes(string className, string testName, string message)
    {
        var process = new ProcessResultCapture();

        await RunTestsWithFilter($"/*/TUnit.TestProject.Bugs._8251/{className}/*",
        [
            _ => process.AssertEndedWithoutCrash(0),
            result => result.ResultSummary.Outcome.ShouldBe("Completed"),
            result => result.ResultSummary.Counters.Total.ShouldBe(1),
            result => result.ResultSummary.Counters.Passed.ShouldBe(1),
            _ =>
            {
                var line = process.Result!.StandardOutput.Split('\n')
                    .Single(x => x.Contains("Error disposing test instance", StringComparison.Ordinal));
                line.ShouldContain(className);
                line.ShouldContain(testName);
                line.ShouldContain(message);
            },
        ],
        new RunOptions().Capture(process));
    }
}
