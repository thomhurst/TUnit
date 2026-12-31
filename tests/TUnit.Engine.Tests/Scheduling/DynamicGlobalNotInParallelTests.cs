using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests.Scheduling;

/// <summary>
/// Regression for https://github.com/thomhurst/TUnit/issues/8096.
///
/// The global <c>[NotInParallel]</c> lock started disabled because the initial tests had no
/// global <c>[NotInParallel]</c> test, so it did not count the tests running inside it. A
/// dynamic <c>[NotInParallel]</c> test then enabled it and started alongside them.
/// </summary>
public class DynamicGlobalNotInParallelTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task DynamicGlobalNotInParallel_WaitsForTestsAlreadyRunning()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        await RunTestsWithFilter("/*/TUnit.TestProject.Bugs._8096/*/*",
        [
            result => result.ResultSummary.Outcome.ShouldBe("Completed"),
            result => result.ResultSummary.Counters.Total.ShouldBe(5),
            result => result.ResultSummary.Counters.Passed.ShouldBe(5),
            result => result.ResultSummary.Counters.Failed.ShouldBe(0),
        ],
        new RunOptions().WithForcefulCancellationToken(cts.Token));
    }
}
