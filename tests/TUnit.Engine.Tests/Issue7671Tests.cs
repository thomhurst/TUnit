using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// Collecting the filter attributes of a generic constraint failure must not construct unrelated
/// data-source attributes, whose throwing constructor would replace the constraint error (#7671).
/// </summary>
public class Issue7671Tests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    [Arguments("InvalidPublicCategoryClass", "Category=Issue7671Public")]
    [Arguments("InvalidPublicCategoryClass", "Issue7671Scope=Public")]
    [Arguments("*InvalidPrivateCategoryClass", "Category=Issue7671Private")]
    [Arguments("*InvalidPrivateCategoryClass", "Issue7671Scope=Private")]
    [Arguments("*InvalidOverrideClass", "Category=Issue7671Inherited")]
    public Task Matching_Filter_Keeps_Constraint_Failure(string className, string filter) =>
        RunTestsWithFilter($"/*/TUnit.TestProject.Bugs._7671/{className}*/Run[{filter}]",
        [
            result => result.ResultSummary.Counters.Total.ShouldBe(1),
            result => result.ResultSummary.Counters.Failed.ShouldBe(1),
            result => (result.Results.Single().Output?.ErrorInfo?.Message ?? string.Empty).ShouldContain("does not satisfy the 'struct' constraint"),
            result => (result.Results.Single().Output?.ErrorInfo?.Message ?? string.Empty).ShouldNotContain("source constructor invoked")
        ]);

    [Test]
    [Arguments("InvalidPublicCategoryClass")]
    [Arguments("*InvalidPrivateCategoryClass")]
    [Arguments("*InvalidOverrideClass")]
    public async Task Unmatched_Filter_Excludes_Constraint_Failure(string className)
    {
        await RunTestsWithFilter($"/*/TUnit.TestProject.Bugs._7671/{className}*/Run[Category=Issue7671Other]",
            [result => result.ResultSummary.Counters.Total.ShouldBe(0)]);
        await RunTestsWithFilter($"/*/TUnit.TestProject.Bugs._7671/{className}*/Run[Issue7671Scope=Other]",
            [result => result.ResultSummary.Counters.Total.ShouldBe(0)]);
    }
}
