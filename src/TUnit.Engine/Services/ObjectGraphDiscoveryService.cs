using TUnit.Core;
using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;

namespace TUnit.Engine.Services;

/// <summary>
/// Service for discovering and organizing object graphs in TUnit.Engine.
/// Delegates to <see cref="ObjectGraphDiscoverer"/> in TUnit.Core for the actual discovery logic.
/// </summary>
internal sealed class ObjectGraphDiscoveryService
{
    private readonly IObjectGraphDiscoverer _discoverer;

    /// <summary>
    /// Creates a new instance with the default discoverer.
    /// </summary>
    public ObjectGraphDiscoveryService() : this(new ObjectGraphDiscoverer())
    {
    }

    /// <summary>
    /// Creates a new instance with a custom discoverer (for testing).
    /// </summary>
    public ObjectGraphDiscoveryService(IObjectGraphDiscoverer discoverer)
    {
        _discoverer = discoverer;
    }

    /// <summary>
    /// Discovers all objects from test context arguments and properties, organized by depth level.
    /// </summary>
    public ObjectGraph DiscoverObjectGraph(TestContext testContext, CancellationToken cancellationToken = default)
    {
        return _discoverer.DiscoverObjectGraph(testContext, cancellationToken);
    }

    /// <summary>
    /// Discovers nested objects from a single root object, organized by depth.
    /// </summary>
    public ObjectGraph DiscoverNestedObjectGraph(object rootObject, CancellationToken cancellationToken = default)
    {
        return _discoverer.DiscoverNestedObjectGraph(rootObject, cancellationToken);
    }

    /// <summary>
    /// Discovers nested objects from a single root as tracking a test does: an object reached at several
    /// depths is listed at each of them, so starting the deepest first starts it before all that hold it.
    /// </summary>
    public SortedList<int, HashSet<object>> DiscoverTrackableObjectGraph(object rootObject)
    {
        if (_discoverer is ObjectGraphDiscoverer discoverer)
        {
            return discoverer.DiscoverTrackableObjectGraph(rootObject, CancellationToken.None);
        }

        var graph = _discoverer.DiscoverNestedObjectGraph(rootObject);
        var levels = new SortedList<int, HashSet<object>>();
        foreach (var depth in graph.GetDepthsDescending())
        {
            levels[depth] = new HashSet<object>(graph.GetObjectsAtDepth(depth), Core.Helpers.ReferenceEqualityComparer<object>.Instance);
        }

        return levels;
    }

    public async ValueTask VisitTestInstanceGraphAsync(object instance, TestContext context,
        ITestInstancePropertyExecutor? executor, Func<ObjectGraph, CancellationToken, Task> visit, CancellationToken cancellationToken)
    {
        if (_discoverer is ObjectGraphDiscoverer discoverer)
        {
            await discoverer.VisitTestInstanceGraphAsync(instance, context, executor, visit, cancellationToken).ConfigureAwait(false);
            return;
        }

        await visit(_discoverer.DiscoverNestedObjectGraph(instance, cancellationToken), cancellationToken).ConfigureAwait(false);
    }
}
