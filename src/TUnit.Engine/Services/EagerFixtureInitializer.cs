using TUnit.Core;
using TUnit.Core.Interfaces;

namespace TUnit.Engine.Services;

/// <summary>
/// Starts to initialize the shared fixtures whose data source sets <c>Eager</c>, in the background,
/// before the tests that use them run.
/// </summary>
/// <remarks>
/// It takes the instances from the registered tests, rather than resolving them again, so it initializes
/// exactly what those tests will receive and nothing that only an excluded or skipped test uses. The tests
/// then wait for the same cached task and report its failure.
/// </remarks>
internal sealed class EagerFixtureInitializer(
    ObjectLifecycleService objectLifecycleService,
    ObjectGraphDiscoveryService objectGraphDiscoveryService,
    TestSessionContext session)
{
    private readonly HashSet<object> _started = new(Core.Helpers.ReferenceEqualityComparer<object>.Instance);
    private readonly List<Task> _initializations = [];

    /// <summary>
    /// Starts the eager fixtures of the given tests and returns without waiting for them. Call it after
    /// the tests are registered, from one thread at a time.
    /// </summary>
    public void Start(IEnumerable<AbstractExecutableTest> tests)
    {
        if (!SharedFixtureRegistry.HasEagerFixtures)
        {
            return;
        }

        List<object>? fixtures = null;
        foreach (var test in tests)
        {
            // Neither initializes its fixtures: the test is reported without running.
            if (!string.IsNullOrEmpty(test.Context.SkipReason) || test.Context.Execution.Result?.State == TestState.Failed)
            {
                continue;
            }

            if (test.Context.TrackedObjectsIfCreated is not { } trackedObjects)
            {
                continue;
            }

            foreach (var objectsAtDepth in trackedObjects.Values)
            {
                foreach (var obj in objectsAtDepth)
                {
                    if (SharedFixtureRegistry.IsEager(obj)
                        && test.Context.DisposalOnlyTrackedObjects?.Contains(obj) != true
                        && _started.Add(obj))
                    {
                        (fixtures ??= []).Add(obj);
                    }
                }
            }
        }

        if (fixtures is null)
        {
            return;
        }

        foreach (var fixture in fixtures)
        {
            StartFixture(fixture);
        }
    }

    /// <summary>
    /// Waits until nothing started here is running any more. After the run is cancelled, this does not
    /// wait for an initializer that cannot be cancelled. Never fails.
    /// </summary>
    public Task WaitAsync() => Task.WhenAll(_initializations);

    private void StartFixture(object fixture)
    {
        SortedList<int, HashSet<object>> levels;
        try
        {
            levels = objectGraphDiscoveryService.DiscoverTrackableObjectGraph(fixture);
        }
        catch (Exception)
        {
            // A property getter threw. The tests that use the fixture read it too, and report that.
            return;
        }

        // An object reached by paths of different lengths starts at the deepest, as when a test starts it,
        // so that it is ready before every object that holds it.
        var seen = new HashSet<object>(Core.Helpers.ReferenceEqualityComparer<object>.Instance);
        var depthList = new List<object[]>(levels.Count);
        for (var i = levels.Count - 1; i >= 0; i--)
        {
            var objects = levels.Values[i].Where(seen.Add).ToArray();
            if (objects.Length > 0)
            {
                depthList.Add(objects);
            }
        }

        var depths = depthList.ToArray();

        // The resources of these belong to a test attempt, so there is nothing to initialize without one.
        if (depths.Any(static objects => objects.Any(static obj => obj is ITestAttemptInitializer)))
        {
            return;
        }

        // Task.Run, because an initializer can block before its first await.
        var initialization = Task.Run(() => InitializeAsync(depths));
        _initializations.Add(initialization);

        // Before any test runs, so none of them can dispose an object that this is about to use.
        foreach (var objects in depths)
        {
            foreach (var obj in objects)
            {
                SharedFixtureRegistry.AddEagerInitialization(obj, initialization);
            }
        }
    }

    private async Task InitializeAsync(object[][] deepestFirst)
    {
        // The fixture belongs to the session, not to whichever test happens to be current here.
        TestContext.Current = null;
        TestSessionContext.Current = session;

        var cancellationToken = session.RunCancellationToken;

        try
        {
            foreach (var objects in deepestFirst)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.WhenAll(objects.Select(obj => objectLifecycleService.InitializeEagerlyAsync(obj, session, cancellationToken))).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The failure is cached with the fixture, and thrown to every test that needs it.
        }

        // Cancelling the run ends the wait above at once, while these are still stopping. Until they have,
        // nothing in the graph may be disposed: a fixture can hold resources that its dependencies use.
        foreach (var objects in deepestFirst)
        {
            foreach (var obj in objects)
            {
                await ObjectInitializer.WaitForCancellableInitializationAsync(obj).ConfigureAwait(false);
            }
        }
    }
}
