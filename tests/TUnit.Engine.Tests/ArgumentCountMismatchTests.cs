using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// A data row that does not match the test method's parameters must fail the test with the
/// argument-count message. Source-generated invokers build that message with
/// <c>TUnit.Core.Helpers.GeneratedThrowHelper</c> rather than with an interpolated string of their
/// own, so these tests pin the text a user actually sees end to end.
/// </summary>
public class ArgumentCountMismatchTests(TestMode testMode) : InvokableTestBase(testMode)
{
    private const string ClassName = "ArgumentCountMismatchTests";

    [Test]
    public async Task Fixed_Arity_Too_Few_Arguments_Reports_The_Expected_Count()
    {
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject/{ClassName}/Fixed_Arity_Too_Few_Arguments",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Failed.ShouldBe(1),
                result =>
                {
                    var errorMessage = result.Results.Single().Output?.ErrorInfo?.Message;
                    errorMessage.ShouldNotBeNull();
                    // Reflection mode names the parameter left without a value instead of counting
                    // arguments; that difference predates the shared helper (see issue #7442).
                    errorMessage.ShouldContain(testMode == TestMode.Reflection
                        ? "Expected a value for required parameter 'second'"
                        : "Expected exactly 2 arguments, but got 1");
                }
            ]);
    }

    [Test]
    public async Task Optional_Parameter_Too_Many_Arguments_Reports_The_Accepted_Range()
    {
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject/{ClassName}/Optional_Parameter_Too_Many_Arguments",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Failed.ShouldBe(1),
                result =>
                {
                    var errorMessage = result.Results.Single().Output?.ErrorInfo?.Message;
                    errorMessage.ShouldNotBeNull();
                    // Reflection mode compares against the declared parameter count, so it reports
                    // the exact-count message where the generated switch reports its range.
                    errorMessage.ShouldContain(testMode == TestMode.Reflection
                        ? "Expected exactly 2 arguments, but got 3"
                        : "Expected between 1 and 2 arguments, but got 3");
                }
            ]);
    }
}
