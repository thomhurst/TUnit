using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests.Scheduling;

/// <summary>
/// Regression for https://github.com/thomhurst/TUnit/issues/8095.
///
/// An unconstrained test with <c>[DependsOn]</c> on a keyed <c>[NotInParallel]</c> test ran it
/// inline through dependency recursion, which never took the key, so tests sharing the key
/// overlapped. TestRunner now takes the keys for tests it reaches that way.
/// </summary>
public class KeyedNotInParallelDependsOnTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task KeyedNotInParallel_HoldsItsKey_EvenWhenRunByADependent()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        await RunTestsWithFilter("/*/TUnit.TestProject.Bugs._8095/*/*",
        [
            result => result.ResultSummary.Outcome.ShouldBe("Completed"),
            result => result.ResultSummary.Counters.Total.ShouldBe(8),
            result => result.ResultSummary.Counters.Passed.ShouldBe(8),
            result => result.ResultSummary.Counters.Failed.ShouldBe(0),
        ],
        new RunOptions().WithForcefulCancellationToken(cts.Token));
    }

    [Test]
    public async Task DynamicBatchWaitingForAKey_DoesNotStopLaterBatches()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));

        await RunTestsWithFilter("/*/TUnit.TestProject.Bugs._8095.DynamicBatches/*/*",
        [
            result => result.ResultSummary.Outcome.ShouldBe("Completed"),
            result => result.ResultSummary.Counters.Total.ShouldBe(4),
            result => result.ResultSummary.Counters.Passed.ShouldBe(4),
            result => result.ResultSummary.Counters.Failed.ShouldBe(0),
        ],
        new RunOptions().WithForcefulCancellationToken(cts.Token));
    }

    [Test]
    public async Task DynamicBatchesRunSideBySide_KeepParallelGroupsApart()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));

        await RunTestsWithFilter("/*/TUnit.TestProject.Bugs._8095.DynamicGroups/*/*",
        [
            result => result.ResultSummary.Outcome.ShouldBe("Completed"),
            result => result.ResultSummary.Counters.Total.ShouldBe(3),
            result => result.ResultSummary.Counters.Passed.ShouldBe(3),
            result => result.ResultSummary.Counters.Failed.ShouldBe(0),
        ],
        new RunOptions().WithForcefulCancellationToken(cts.Token));
    }
}
