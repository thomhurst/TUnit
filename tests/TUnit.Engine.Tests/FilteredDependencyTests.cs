using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// Regression test for GitHub issue #3637: Filtered dependent test should also run dependency
/// https://github.com/thomhurst/TUnit/issues/3637
/// </summary>
public class FilteredDependencyTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    public async Task FilteringDependentTest_ShouldAlsoRunDependency()
    {
        // When filtering to run only DependentTest, BaseTest should also be executed as a dependency
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.Bugs._3627/FilteredDependencyTests/DependentTest",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(2, "Both BaseTest and DependentTest should run"),
                result => result.ResultSummary.Counters.Passed.ShouldBe(2),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(0),
                result =>
                {
                    // Verify both tests ran
                    var baseTest = result.Results.FirstOrDefault(x => x.TestName!.Contains("BaseTest"));
                    var dependentTest = result.Results.FirstOrDefault(x => x.TestName!.Contains("DependentTest"));

                    baseTest.ShouldNotBeNull("BaseTest should have been executed as a dependency");
                    dependentTest.ShouldNotBeNull("DependentTest should have been executed");
                },
                result =>
                {
                    // Verify execution order (BaseTest before DependentTest)
                    var baseTestStart = DateTime.Parse(
                        result.Results.First(x => x.TestName!.Contains("BaseTest")).StartTime!);
                    var dependentTestStart = DateTime.Parse(
                        result.Results.First(x => x.TestName!.Contains("DependentTest")).StartTime!);

                    dependentTestStart.ShouldBeGreaterThanOrEqualTo(baseTestStart,
                        "DependentTest should run after BaseTest");
                }
            ]);
    }

    // #7969: reflection discovery builds only the classes the filter names, so it must still build a class the
    // filtered class depends on.
    [Test]
    public async Task FilteringDependentClass_ShouldAlsoRunDependencyInOtherClass()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject/DependsOnTestsWithClass/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(2, "DependsOnTestsOtherClass.Test1 should run as a dependency"),
                result => result.ResultSummary.Counters.Passed.ShouldBe(2),
                result => result.Results.ShouldContain(x => x.TestName!.Contains("Test1")),
                result => result.Results.ShouldContain(x => x.TestName!.Contains("Test2")),
            ]);
    }

    // #7969: a dynamic test's [DependsOn] can exist only at run time, so filtered discovery must keep the class it
    // names even though no declared attribute shows the dependency.
    [Test]
    public async Task FilteringDynamicTestClass_ShouldAlsoRunRuntimeDependency()
    {
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.Bugs._7969/RuntimeDependencyDynamicTests/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(2, "RuntimeDependencySetup.Setup should run as a dependency"),
                result => result.ResultSummary.Counters.Passed.ShouldBe(2),
                result => result.Results.ShouldContain(x => x.TestName!.Contains("Setup")),
            ]);
    }

    // #7969: filter paths name a class nested in a generic class without the arity, "GenericOuter+Inner", so
    // filtered discovery must not drop it.
    [Test]
    public async Task FilteringClassNestedInGenericClass_ShouldRunIt()
    {
        Skip.When(testMode == TestMode.AOT, "Source generation does not discover classes nested in a generic class yet: #7972.");

        await RunTestsWithFilter(
            "/*/TUnit.TestProject.Bugs._7969/GenericOuter+Inner/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(1),
                result => result.ResultSummary.Counters.Passed.ShouldBe(1),
            ]);
    }
}
