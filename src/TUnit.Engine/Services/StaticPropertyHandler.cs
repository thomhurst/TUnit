using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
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
        private StaticPropertyMetadata? _property;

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
                _property = property;
                var previous = TestSessionContext.StaticInitializationContext.Value;
                TestSessionContext.StaticInitializationContext.Value = _context;
                try
                {
                    var value = await property.InitializerAsync().ConfigureAwait(false);
                    if (value is not null)
                    {
                        _tracker.TrackStaticLeaseObject(value);
                        _trackedObjects.Add(value);
                        var existingOwners = _context.EventsIfCreated?.DataRowScopes?.GetOwners();
                        await handler._propertyInjector.Value.InjectPropertiesAsync(value, handler._sessionObjectBag,
                            methodMetadata: null, _context.Events).ConfigureAwait(false);
                        // A getter can return a fresh object on every read. Lease and initialize
                        // the same instances, keeping parent-first release order.
                        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph();
                        ExceptionDispatchInfo? discoveryError = null;
                        try
                        {
                            new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(value, cancellationToken, graph);
                        }
                        catch (Exception ex)
                        {
                            // Lease children discovered before a getter failed so session cleanup
                            // can release them without reading the fixture again.
                            discoveryError = ExceptionDispatchInfo.Capture(ex);
                        }
                        // A scope must claim the captured instances, including after a getter
                        // failed. Replaying a getter could transfer ownership of another object.
                        foreach (var level in graph.Levels)
                        {
                            foreach (var obj in level.Value)
                            {
                                foreach (var owner in ExternalObjectOwnership.FindOwners(obj))
                                    owner.CaptureOwnershipFor(obj, [], retainPartialGraphOnError: discoveryError != null, captured: graph);
                                if (ReferenceEquals(obj, value)) continue;
                                _tracker.TrackStaticLeaseObject(obj);
                                _trackedObjects.Add(obj);
                            }
                        }
                        // A setter can expose only a child of the resolved service.
                        // Check the scopes created by injection, not unrelated factory roots.
                        if (discoveryError != null && _context.EventsIfCreated?.DataRowScopes is { } scopes)
                        {
                            foreach (var owner in scopes.GetOwners())
                                if (existingOwners?.Contains(owner) != true)
                                    owner.CaptureInjectedOwnershipAfterFailure(graph, cancellationToken);
                        }
                        discoveryError?.Throw();
                        // Only a successful traversal can safely refresh other roots in the scope.
                        _context.EventsIfCreated?.DataRowScopes?.CaptureOwnership(captured: graph);
                        _initialization = InitializeGraphAsync(value, graph.Levels, cancellationToken);
                        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
                        _initialization = null;
                        StaticPropertyRegistry.StoreInitializedValue(property.DeclaringType, property.PropertyName, value);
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
                StaticPropertyRegistry.RemoveInitializedValue(_property!.DeclaringType, _property.PropertyName);
                _property = null;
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
