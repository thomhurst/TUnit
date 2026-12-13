using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// End-to-end regression tests for https://github.com/thomhurst/TUnit/issues/7442.
/// An empty data source still runs its test once with no values. A required constructor or method parameter then has
/// no value: both modes must fail that test with a clear message, rather than an array-index error (source-generated)
/// or a silent null or default (reflection). Optional parameters keep their defaults and explicit nulls are kept.
/// </summary>
public class Bug7442MissingRequiredArgumentTests(TestMode testMode) : InvokableTestBase(testMode)
{
    private const string Namespace = "TUnit.TestProject.Bugs._7442";

    [Test]
    [Arguments("EmptyClassSourceRequiredArgument", "EmptyClassSourceRequiredArgument")]
    [Arguments("EmptyClassSourceMethodInferredGeneric*", "EmptyClassSourceMethodInferredGeneric")]
    [Arguments("EmptyClassSourceGenericClosedOverArray*", "EmptyClassSourceGenericClosedOverArray")]
    public async Task Empty_Class_Source_Fails_With_Missing_Constructor_Value(string classFilter, string className)
    {
        await RunTestsWithFilter(
            $"/*/{Namespace}/{classFilter}/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Passed.ShouldBe(0),
                result => result.ResultSummary.Counters.Failed.ShouldBe(1),
                result =>
                {
                    var errorMessage = result.Results.Single().Output?.ErrorInfo?.Message;
                    errorMessage.ShouldNotBeNull();
                    errorMessage.ShouldContain($"{className} needs at least 1 constructor value(s), but the class data row has 0");
                    errorMessage.ShouldNotContain("IndexOutOfRange");
                }
            ]);
    }

    [Test]
    [Arguments("EmptyClassSourceOptionalArgument")]
    [Arguments("ExplicitNullClassArgument")]
    public async Task Optional_Defaults_And_Explicit_Nulls_Still_Construct(string className)
    {
        await RunTestsWithFilter(
            $"/*/{Namespace}/{className}/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Passed.ShouldBe(1),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0)
            ]);
    }

    [Test]
    [Arguments("Empty")]
    [Arguments("EmptyWithToken")]
    public async Task Empty_Method_Source_Fails_With_Missing_Method_Value(string methodName)
    {
        await RunTestsWithFilter(
            $"/*/{Namespace}/EmptyMethodSourceRequiredArgument/{methodName}",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Failed.ShouldBe(1),
                result => AssertMissingMethodValue(result.Results.Single().Output?.ErrorInfo?.Message)
            ]);
    }

    [Test]
    public async Task Empty_Deferred_Method_Source_Fails_With_Missing_Method_Value()
    {
        // The deferred placeholder is a container whose result aggregates its one fallback case: both fail.
        await RunTestsWithFilter(
            $"/*/{Namespace}/EmptyMethodSourceRequiredArgument/Deferred",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Failed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(2),
                result => result.ResultSummary.Counters.Passed.ShouldBe(0),
                result => result.ResultSummary.Counters.Failed.ShouldBe(2),
                result => result.Results.Select(x => x.Output?.ErrorInfo?.Message)
                    .Count(message => message?.Contains("deferred test case(s) failed") != true)
                    .ShouldBe(1),
                result => AssertMissingMethodValue(result.Results
                    .Select(x => x.Output?.ErrorInfo?.Message)
                    .Single(message => message?.Contains("deferred test case(s) failed") != true))
            ]);
    }

    [Test]
    [Arguments("Optional", 1)]
    [Arguments("DeferredOptional", 2)]
    public async Task Empty_Method_Source_Keeps_Optional_Default(string methodName, int expectedTotal)
    {
        await RunTestsWithFilter(
            $"/*/{Namespace}/EmptyMethodSourceRequiredArgument/{methodName}",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(expectedTotal),
                result => result.ResultSummary.Counters.Passed.ShouldBe(expectedTotal),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0)
            ]);
    }

    [Test]
    public async Task Empty_Method_Source_Injects_Only_CancellationToken()
    {
        // The token is not a data value: the engine supplies it, so the fallback row binds it instead of failing.
        await RunTestsWithFilter(
            $"/*/{Namespace}/EmptyMethodSourceRequiredArgument/OnlyToken",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Passed.ShouldBe(1),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0)
            ]);
    }

    private void AssertMissingMethodValue(string? errorMessage)
    {
        errorMessage.ShouldNotBeNull();
        // Source-generated invokers check the argument count; reflection names the parameter left without a value.
        errorMessage.ShouldContain(testMode == TestMode.Reflection
            ? "Expected a value for required parameter 'value'"
            : "Expected exactly 1 argument, but got 0");
    }
}
