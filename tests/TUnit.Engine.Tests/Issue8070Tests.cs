using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// https://github.com/thomhurst/TUnit/issues/8070: a typed data source whose row type is
/// List&lt;int&gt; infers Check&lt;int&gt; through the parameter's IEnumerable&lt;U&gt; interface,
/// in both modes, instead of Check&lt;List&lt;int&gt;&gt; failing invocation.
/// </summary>
public class Issue8070Tests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    [Arguments("TypedGeneratorSourceInfersThroughEnumerableParameter", new[] { "Check<int>()" })]
    [Arguments("TypedGeneratorSourceStillBindsWholeToBareTypeParameter", new[] { "Run<List<int>>()" })]
    [Arguments("TypedGeneratorSourceInfersThroughNestedTypeArgument", new[] { "Run<int>()" })]
    [Arguments("TypedGeneratorSourceMultiColumnBindsFirstColumnWhole", new[] { "Run<(int, int)>((1, 2), 3)" })]
    public async Task Typed_Generator_Source_Infers_Through_Parameter_Shape(string classFilter, string[] expectedTestNames)
    {
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject.Bugs._8070/{classFilter}/*",
            [
                result => result.ResultSummary.Outcome.ShouldBe("Completed"),
                result => result.ResultSummary.Counters.Total.ShouldBe(expectedTestNames.Length),
                result => result.ResultSummary.Counters.Passed.ShouldBe(expectedTestNames.Length),
                result => result.ResultSummary.Counters.Failed.ShouldBe(0),
                result => result.Results.Select(x => x.TestName).OrderBy(x => x, StringComparer.Ordinal)
                    .ShouldBe(expectedTestNames.OrderBy(x => x, StringComparer.Ordinal))
            ]);
    }
}
