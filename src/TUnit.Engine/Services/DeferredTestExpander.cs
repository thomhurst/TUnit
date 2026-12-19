using System.Diagnostics.CodeAnalysis;
using TUnit.Core;
using TUnit.Core.Enums;
using TUnit.Engine.Building;

namespace TUnit.Engine.Services;

/// <summary>
/// Expands a deferred-enumeration placeholder (see <see cref="DeferredEnumerationExecutableTest"/>) into
/// its real test cases at the start of execution. The data source is only deferred for <em>discovery</em>
/// (so the IDE shows one node instead of thousands); at run time the rows are enumerated normally and the
/// resulting tests are scheduled through the standard pipeline, so they get correct hooks and lifecycle
/// counting. The children are reported nested under the placeholder via their <c>ParentTestId</c>.
/// </summary>
internal sealed class DeferredTestExpander
{
    private readonly TestBuilderPipeline _testBuilderPipeline;

    public DeferredTestExpander(TestBuilderPipeline testBuilderPipeline)
    {
        _testBuilderPipeline = testBuilderPipeline;
    }

    /// <summary>
    /// Builds the real test cases for a deferred placeholder. The session registers the children
    /// after resolving dependencies between expanded rows.
    /// </summary>
    [RequiresUnreferencedCode("Building tests in reflection mode uses generic type resolution which requires unreferenced code")]
    public async Task<IReadOnlyList<AbstractExecutableTest>> ExpandAsync(
        AbstractExecutableTest placeholder,
        CancellationToken cancellationToken)
    {
        // IgnoreDeferral re-runs the normal class x method x repeat expansion that discovery skipped.
        // Filter is null: these cases were selected by the placeholder matching the run filter, so the
        // children must not be re-filtered (they have different ids than the placeholder, like dynamic tests).
        // IsForExecution: false matches the runtime-built-test precedent (TestRegistry / BuildTestsAsync);
        // in the build path it only gates a pre-filter optimisation that is a no-op when Filter is null.
        var buildingContext = new TestBuildingContext(IsForExecution: false, Filter: null, IgnoreDeferral: true);

        var built = await _testBuilderPipeline
            .BuildTestsFromMetadataAsync([placeholder.Metadata], buildingContext, cancellationToken)
            .ConfigureAwait(false);

        var children = built as IReadOnlyList<AbstractExecutableTest> ?? built.ToList();

        foreach (var child in children)
        {
            child.Context.ParentTestId = placeholder.TestId;
            child.Context.Relationship = TestRelationship.Generated;
        }

        return children;
    }
}
