using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// <c>TestContext.Current.Events.OnTestEnd?.Add(...)</c> inside a test, as the migration guide shows, used to add
/// nothing: the getters returned <c>null</c> until something else created the event, and code inside a test has no
/// other way to create it. The handlers must now run, for the subscribing test only.
/// </summary>
public class EventsSubscribedInsideTheTestTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task Handlers_Added_Inside_A_Test_Run_For_That_Test_Only()
    {
        var disposedPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            await RunTestsWithFilter("/*/TUnit.TestProject.EventsSubscribedInsideTheTest/*/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(7),
                result => result.ResultSummary.Counters.Passed.ShouldBe(7),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
            ], new RunOptions().WithEnvironmentVariable("TUNIT_EVENTS_INSIDE_TEST_DISPOSED_PATH", disposedPath));

            File.ReadAllLines(disposedPath).OrderBy(x => x, StringComparer.Ordinal).ShouldBe(
            [
                "Subscribes",
                "Subscribes_In_The_First_Row(1)",
                "Subscribes_With_A_Shared_Fixture",
            ]);
        }
        finally
        {
            File.Delete(disposedPath);
        }
    }
}
