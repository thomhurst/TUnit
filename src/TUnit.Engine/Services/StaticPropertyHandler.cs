using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using TUnit.Core;
using TUnit.Core.Discovery;
using TUnit.Core.Helpers;
using TUnit.Core.StaticProperties;
using TUnit.Core.Tracking;
using TUnit.Engine.Logging;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Services;

/// <summary>
/// Service responsible for initializing static properties registered via source generation
/// </summary>
internal sealed class StaticPropertyHandler
{
    private readonly TUnitFrameworkLogger _logger;
    private readonly ObjectTracker _objectTracker;
    private readonly TrackableObjectGraphProvider _trackableObjectGraphProvider;
    private readonly Lazy<PropertyInjector> _propertyInjector;
    private readonly ConcurrentDictionary<string, object?> _sessionObjectBag = new();
    private readonly TestBuilderContext _staticPropertyContext;
    private bool _initialized;
    private Exception? _initializationError;
    private static readonly ConditionalWeakTable<StaticPropertyMetadata, SharedInitialization> s_sharedInitializations = new();

    private sealed class SharedInitialization
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private int _owners;
        private TestBuilderContext? _context;
        private readonly List<object> _trackedObjects = new();
        private Task? _initialization;
        private Exception? _error;
        private ObjectTracker? _tracker;
        private StaticPropertyMetadata? _publishedProperty;

        public async ValueTask AcquireAsync(StaticPropertyHandler handler, StaticPropertyMetadata property, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var first = _owners++ == 0;
                // Subscribe before initialization so provider disposal also releases partial failures.
                TestSessionContext.RegisterStaticOnDispose(handler._staticPropertyContext, (_, _) => ReleaseAsync());
                if (!first)
                {
                    if (_error is { } error)
                    {
                        throw new InvalidOperationException("Shared static property initialization failed", error);
                    }
                    return;
                }

                _context = new TestBuilderContext { TestMetadata = handler._staticPropertyContext.TestMetadata };
                _tracker = handler._objectTracker;
                var previous = TestSessionContext.StaticInitializationContext.Value;
                TestSessionContext.StaticInitializationContext.Value = _context;
                try
                {
                    var value = await property.InitializerAsync().ConfigureAwait(false);
                    if (value is not null)
                    {
                        _tracker.TrackStaticLeaseObject(value);
                        _trackedObjects.Add(value);
                        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph();
                        var assigned = new HashSet<object>(ReferenceEqualityComparer<object>.Instance);
                        var retained = new HashSet<object>(ReferenceEqualityComparer<object>.Instance);
                        _context.Events.StaticPropertyAssigned = (target, item) =>
                        {
                            if (ReferenceEquals(target, value) && item != null)
                                lock (assigned) assigned.Add(item);
                        };
                        _context.Events.StaticPropertyRead = (target, item) =>
                        {
                            if (ReferenceEquals(target, value) && item != null)
                                lock (retained) retained.Add(item);
                        };
                        try
                        {
                            await handler._propertyInjector.Value.InjectPropertiesAsync(value, handler._sessionObjectBag,
                                methodMetadata: null, _context.Events).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (assigned.Count != 0)
                        {
                            // A later failure must not bypass cleanup of successful assignments.
                            graph.RecordFailure(ex);
                        }
                        finally
                        {
                            _context.Events.StaticPropertyAssigned = null;
                            _context.Events.StaticPropertyRead = null;
                        }
                        // A getter can return a fresh object on every read. Lease and initialize
                        // the same instances, keeping parent-first release order.
                        ObjectGraphDiscoverer.StaticPropertyGraph? scopeSnapshot = null;
                        if (_context.EventsIfCreated?.DataRowScopes is { } localScopes)
                        {
                            // A fixture getter can replace a service's child while returning
                            // the original. Snapshot the scope before the first fixture read.
                            // A back-reference can claim the root but must not walk it yet.
                            if (cancellationToken.IsCancellationRequested)
                                graph.RecordFailure(new OperationCanceledException(cancellationToken));
                            graph.Children.Add(value, []);
                            // Publishing early would claim descendants of injected aliases
                            // that are only visible once the fixture has been traversed.
                            foreach (var owner in localScopes.GetOwners())
                                owner.CaptureStaticOwnership(graph, publish: false);
                            graph.Children.Remove(value);
                            if (graph.Failure == null && graph.Children.Count != 0)
                            {
                                scopeSnapshot = graph;
                                graph = new();
                            }
                        }
                        try
                        {
                            if (graph.Failure == null)
                                new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(value, cancellationToken, graph);
                        }
                        catch (Exception ex)
                        {
                            // Lease children discovered before a getter failed so session cleanup
                            // can release them without reading the fixture again.
                            graph.RecordFailure(ex);
                        }
                        if (graph.Failure != null)
                        {
                            // A scope failure or cancellation can interrupt discovery before
                            // the fixture's injected properties are recorded. Only assignments
                            // require extra leases. Prepopulated values still exclude aliases.
                            graph.RecoveredInjections = (value, retained);
                            if (!graph.Children.ContainsKey(value)) graph.Children.Add(value, []);
                            graph.Levels[0] = new(ReferenceEqualityComparer<object>.Instance) { value };
                            if (graph.Levels.TryGetValue(1, out var children)) children.UnionWith(assigned);
                            else graph.Levels[1] = assigned;
                        }
                        // Only the fixture walk determines initialization. Earlier service
                        // identities still participate in ownership, without extra leases.
                        var initializationLevels = graph.GetInitializationLevels(value);
                        if (scopeSnapshot != null) graph.IncludeScopeOwnership(scopeSnapshot);
                        foreach (var level in graph.Levels)
                        {
                            foreach (var obj in level.Value)
                            {
                                foreach (var owner in ExternalObjectOwnership.FindOwners(obj))
                                {
                                    graph.CaptureHiddenRoot(obj);
                                    owner.CaptureOwnershipFor(obj, [], retainPartialGraphOnError: true, captured: graph);
                                }
                                if (ReferenceEquals(obj, value)) continue;
                                _tracker.TrackStaticLeaseObject(obj);
                                _trackedObjects.Add(obj);
                            }
                        }
                        if (!ReferenceEquals(initializationLevels, graph.Levels))
                        {
                            // At the cutoff a parent can have a deeper alias than its
                            // child. Release all of its leases before the child's last one.
                            var ranks = new Dictionary<object, int>(ReferenceEqualityComparer<object>.Instance);
                            foreach (var level in initializationLevels)
                                foreach (var obj in level.Value) ranks[obj] = level.Key;
                            _trackedObjects.Sort((left, right) => ranks[left].CompareTo(ranks[right]));
                        }
                        // Complete back-references and injected exclusions from the same
                        // snapshot. On failure even the root can need a disposal owner.
                        if (_context.EventsIfCreated?.DataRowScopes is { } scopes
                            && (graph.Failure == null || _trackedObjects.Exists(static item => item is IDisposable or IAsyncDisposable)))
                        {
                            foreach (var owner in scopes.GetOwners())
                                owner.CaptureStaticOwnership(graph);
                        }
                        graph.Failure?.Throw();
                        _initialization = InitializeGraphAsync(value, initializationLevels, cancellationToken);
                        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
                        _initialization = null;
                        StaticPropertyRegistry.StoreInitializedValue(property.DeclaringType, property.PropertyName, value);
                        _publishedProperty = property;
                    }
                }
                catch (Exception ex)
                {
                    _error = ex;
                    throw;
                }
                finally
                {
                    TestSessionContext.StaticInitializationContext.Value = previous;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async ValueTask ReleaseAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (--_owners != 0) return;
                if (_initialization is { } pending)
                {
                    // Cancellation ends acquisition's wait. Keep every lease and its scope
                    // alive until the initializers that were already started have settled.
                    try { await pending.ConfigureAwait(false); }
                    catch when (_error != null) { /* Acquisition already reported the failure. */ }
                    _initialization = null;
                }
                var context = _context!;
                var tracker = _tracker!;
                if (_publishedProperty is { } property)
                    StaticPropertyRegistry.RemoveInitializedValue(property.DeclaringType, property.PropertyName);
                _publishedProperty = null;
                _context = null;
                _error = null;
                _tracker = null;
                var errors = new List<Exception>();
                // A fixture (including a nested fixture) can also belong to another static
                // property. Keep this graph's scopes until every fixture's final lease ends.
                var remaining = _trackedObjects.Count;
                async ValueTask ReleaseScopesAsync()
                {
                    if (Interlocked.Decrement(ref remaining) != 0) return;
                    var scopeErrors = new List<Exception>();
                    await TestOnDisposeRaiser.RaiseForSessionAsync(context, scopeErrors).ConfigureAwait(false);
                    if (scopeErrors.Count > 0) throw new AggregateException("Errors occurred while disposing static scopes", scopeErrors);
                }
                foreach (var obj in _trackedObjects)
                {
                    try { await tracker.ReleaseStaticLeaseObjectAsync(obj, ReleaseScopesAsync).ConfigureAwait(false); }
                    catch (Exception ex) { errors.Add(ex); }
                }
                if (_trackedObjects.Count == 0)
                {
                    await TestOnDisposeRaiser.RaiseForSessionAsync(context, errors).ConfigureAwait(false);
                }
                _trackedObjects.Clear();
                if (errors.Count > 0) throw new AggregateException("Errors occurred while disposing shared static property", errors);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    public StaticPropertyHandler(TUnitFrameworkLogger logger,
        ObjectTracker objectTracker,
        TrackableObjectGraphProvider trackableObjectGraphProvider,
        Lazy<PropertyInjector> propertyInjector,
        TestSessionContext sessionContext)
    {
        _staticPropertyContext = sessionContext.StaticPropertyContext;
        _logger = logger;
        _objectTracker = objectTracker;
        _trackableObjectGraphProvider = trackableObjectGraphProvider;
        _propertyInjector = propertyInjector;
    }

    /// <summary>
    /// Initialize all registered static properties before tests run
    /// </summary>
    public Task InitializeStaticPropertiesAsync(CancellationToken cancellationToken)
        => InitializeStaticPropertiesAsync(StaticPropertyRegistry.GetRegisteredProperties(), cancellationToken);

    internal async Task InitializeStaticPropertiesAsync(IEnumerable<StaticPropertyMetadata> properties, CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            if (_initializationError is { } error) throw new InvalidOperationException("Static property initialization previously failed", error);
            return;
        }
        _initialized = true;

        foreach (var property in properties)
        {
            try
            {
                await s_sharedInitializations.GetValue(property, static _ => new())
                    .AcquireAsync(this, property, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _initializationError = new InvalidOperationException($"Failed to initialize static property {property.DeclaringType.Name}.{property.PropertyName}", ex);
                throw _initializationError;
            }
        }
    }

    /// <summary>Release subscriptions when initialization fails before normal session cleanup.</summary>
    public async ValueTask ReleaseSessionCallbacksAfterFailedInitializationAsync()
    {
        var exceptions = new List<Exception>();
        await TestOnDisposeRaiser.RaiseForSessionAsync(_staticPropertyContext, exceptions).ConfigureAwait(false);
        foreach (var exception in exceptions)
        {
            await _logger.LogErrorAsync($"Error during static property cleanup after failed initialization: {exception}").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Track all initialized static properties
    /// This should be called once all static properties are initialized and before tests begin
    /// </summary>
    public void TrackStaticProperties()
    {
        _objectTracker.TrackStaticProperties();
    }

    /// <summary>
    /// Dispose all tracked static properties at session end.
    /// Goes through the ObjectTracker (decrementing the +1 reference TrackStaticProperties took)
    /// rather than disposing directly, so the tracking entry is removed and the session-end
    /// sweep in TestSessionCoordinator does not dispose the same object a second time.
    /// </summary>
    public Task DisposeStaticPropertiesAsync(List<Exception> cleanupExceptions)
        => DisposeStaticPropertiesAsync(cleanupExceptions, _trackableObjectGraphProvider.GetStaticPropertyTrackableObjects());

    internal async Task DisposeStaticPropertiesAsync(List<Exception> cleanupExceptions, IEnumerable<object> staticProperties)
    {
        foreach (var staticProperty in staticProperties)
        {
            try
            {
                await _objectTracker.UntrackObjectAsync(staticProperty).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                cleanupExceptions.Add(e);
            }
        }

        // Fixtures may use injected services during Dispose/DisposeAsync. Release their scopes
        // only after every fixture has been untracked, even when a fixture disposal failed.
        await TestOnDisposeRaiser.RaiseForSessionAsync(_staticPropertyContext, cleanupExceptions).ConfigureAwait(false);

        if (cleanupExceptions.Count > 0)
        {
            throw new AggregateException("Errors occurred while disposing static properties", cleanupExceptions);
        }
    }

    /// <summary>
    /// Initializes nested objects depth-first (deepest first) before the parent object.
    /// This ensures that containers/resources are fully initialized before the parent
    /// object (like a WebApplicationFactory) tries to use them.
    /// </summary>
    private static async Task InitializeGraphAsync(object root, SortedList<int, HashSet<object>> graph, CancellationToken cancellationToken)
    {
        // The lease records aliases at each depth. Initialize each object once at its
        // deepest occurrence, leaving the root until last.
        var initialized = new HashSet<object>(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance) { root };
        for (var index = graph.Count - 1; index > 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var objectsAtDepth = graph.Values[index];

            // Pre-allocate task list without LINQ Select
            var tasks = new List<Task>();
            foreach (var obj in objectsAtDepth)
            {
                if (initialized.Add(obj))
                    tasks.Add(InitializeLeasedObjectAsync(obj));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await InitializeLeasedObjectAsync(root);

        async Task InitializeLeasedObjectAsync(object obj)
        {
            if (TestContext.Current is { } context)
                await ObjectInitializer.InitializeOwnedFixtureAsync(obj, context, cancellationToken).ConfigureAwait(false);
            else
                await ObjectInitializer.InitializeAsync(obj, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
