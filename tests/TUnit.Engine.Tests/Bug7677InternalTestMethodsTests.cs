using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// End-to-end regression tests for https://github.com/thomhurst/TUnit/issues/7677.
/// Internal and protected internal [Test] methods, declared or inherited through [InheritsTests], must be
/// discovered in every mode, and overridden or hidden base tests must not be discovered a second time.
/// </summary>
public class Bug7677InternalTestMethodsTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    [Arguments("DeclaredInternalTests", 3)]
    [Arguments("DeclaredInternalGenericTests*", 6)]
    [Arguments("InheritedInternalTests", 5)]
    [Arguments("InheritedInternalGenericTests*", 5)]
    public async Task Internal_Test_Methods_Are_Discovered(string className, int expectedCount)
    {
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject.Bugs._7677/{className}/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(expectedCount),
                result => result.ResultSummary.Counters.Passed.ShouldBe(expectedCount),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0)
            ]);
    }

    [Test]
    public async Task Inherited_Internal_Tests_Are_Each_Discovered_Once()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.Bugs._7677/InheritedInternalTests/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.Results.Select(x => x.TestName).OrderBy(x => x, StringComparer.Ordinal)
                    .ShouldBe(
                    [
                        "HiddenInternalTest",
                        "InheritedInternalTest",
                        "InheritedProtectedInternalTest",
                        "InheritedPublicTest",
                        "OverriddenInternalTest"
                    ])
            ]);
    }

    [Test]
    public async Task Internal_Class_With_Internal_Test_Method_Is_Discovered()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject/InternalClassWithInternalProperty/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Passed.ShouldBe(1)
            ]);
    }
}
