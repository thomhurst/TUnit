using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// https://github.com/thomhurst/TUnit/issues/8211: class-level data sources stay isolated
/// between the test methods of one class, in both modes. A mutation of a class argument in
/// one method is not visible to another, and a stateful class-level source still supplies a
/// row to every method. Exact counts also catch a method that silently loses its rows.
/// </summary>
public class Issue8211Tests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    [Arguments("ClassArgumentsArrayIsolationTests")]
    [Arguments("StatefulClassDataSourceIsolationTests")]
    public async Task Class_Data_Sources_Are_Isolated_Between_Methods(string className)
    {
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject.Bugs._8211/{className}/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(2),
                result => result.ResultSummary.Counters.Passed.ShouldBe(2),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(0)
            ]);
    }
}
