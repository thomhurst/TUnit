using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// A data source whose value is an IAsyncEnumerable is enumerated through IAsyncEnumerable&lt;T&gt;,
/// whatever shape the concrete type gives that interface, and in every mode. The AOT run matters on
/// its own: a member declared object reaches the same enumeration from generated code, and a
/// platform without dynamic code takes the reflective path there rather than the cached delegate.
/// </summary>
public class AsyncEnumerableDataSourceShapeTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task Every_Shape_Yields_Both_Rows()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject/AsyncEnumerableDataSourceShapeTests/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(8),
                result => result.ResultSummary.Counters.Passed.ShouldBe(8),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0)
            ]);
    }
}
