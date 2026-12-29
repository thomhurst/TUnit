using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using TUnit.Core;
using TUnit.Core.Discovery;
using TUnit.Core.Helpers;
using TUnit.Core.Interfaces;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Core.Logging;
using TUnit.Core.PropertyInjection.Initialization;
using TUnit.Core.StaticProperties;
using TUnit.Core.Tracking;
using TUnit.Engine.Logging;
using TUnit.Engine.Services.TestExecution;
using InjectionEdge = TUnit.Core.Discovery.ObjectGraphDiscoverer.StaticPropertyGraph.InjectionEdge;

namespace TUnit.Engine.Services;

/// <summary>
/// Owns the static properties with a data source. Each has one entry, which resolves the value once and, from the
/// start of execution, initializes it once. Tests and other fixtures only borrow it through <see cref="GetValueAsync"/>.
/// </summary>
internal sealed class StaticPropertyHandler
{
    private readonly TUnitFrameworkLogger _logger;
    private readonly ObjectTracker _objectTracker;
    private readonly TrackableObjectGraphProvider _trackableObjectGraphProvider;
    private readonly Lazy<PropertyInjector> _propertyInjector;
    private readonly ConcurrentDictionary<string, object?> _sessionObjectBag = new();
    private readonly TestBuilderContext _staticPropertyContext;
    private readonly DispatchedFixtureCleanup _fixtureCleanup;
    private readonly TestSessionContext _sessionContext;
    // Finished requests of the current phase.
    private readonly ConcurrentDictionary<(Type DeclaringType, string Name), object?> _values = new();
    private readonly ConcurrentQueue<StaticPropertyMetadata> _borrowed = new();
    // Failures at the start of execution that no test has seen yet.
    private readonly ConcurrentDictionary<StaticPropertyMetadata, Exception> _unreported = new();
    // Metadata of the borrowers. A hand-written source can register a base property for a derived type only.
    private readonly ConcurrentDictionary<StaticPropertyMetadata, PropertyInjectionMetadata> _supplied = new();
    private object[] _trackedValues = [];
    // Until tests execute, values are resolved but IAsyncInitializer is not called, as for other fixtures.
    private volatile bool _executing;
    private CancellationToken _executionToken;
    private bool _initialized;
    private Exception? _initializationError;
    private static readonly ConcurrentDictionary<(Type DeclaringType, string Name), StaticPropertyMetadata> s_properties = new();
    private static readonly ConditionalWeakTable<StaticPropertyMetadata, SharedInitialization> s_sharedInitializations = new();

    private sealed class SharedInitialization
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly HashSet<StaticPropertyHandler> _owners = [];
        // Set when the property is assigned, before the value is injected.
        private object? _value;
        public object? Value => Volatile.Read(ref _value);
        private SortedList<int, HashSet<object>>? _uninitializedLevels;
        private TestBuilderContext? _context;
        private List<object> _trackedObjects = new();
        private Dictionary<object, Func<ValueTask>?>? _discoveryReleases;
        private Task? _initialization;
        // A task in a row that had not finished when the wait for it ended. Its result still needs to be released.
        private Task? _pendingSource;
        private bool _waitCancelled;
        private Exception? _error;
        private ObjectTracker? _tracker;
        private StaticPropertyMetadata? _publishedProperty;
        private ConcurrentDictionary<object[], byte>? _releasing;

        // A cancelled predecessor can retire its last lease between a getter and
        // the report of its value. Protect only this registration's pending releases.
        private ObjectTracker.ScopeSnapshotHold? HoldPendingReleases()
        {
            if (_releasing is not { IsEmpty: false }) return null;
            var hold = new ObjectTracker.ScopeSnapshotHold();
            foreach (var graph in _releasing)
                foreach (var item in graph.Key) hold.Protect(item);
            return hold;
        }

        // The gate marks the entry as busy. Callers only wait for it through InitializationChain.
        public async ValueTask<object?> AcquireAsync(StaticPropertyHandler handler, StaticPropertyMetadata property, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // A failed acquisition cannot share the fixture. Leave its teardown with
                // the originating session, which also owns its tracker and services.
                if (_error is { } error)
                    throw new InvalidOperationException("Shared static property initialization failed", error);

                var first = _owners.Count == 0;
                // Subscribe before initialization so provider disposal also releases partial failures.
                if (_owners.Add(handler))
                    TestSessionContext.RegisterStaticOnDispose(handler._staticPropertyContext, (_, _) => ReleaseAsync(handler));
                if (!first && (_uninitializedLevels == null || !handler._executing)) return _value;

                _context ??= new TestBuilderContext { TestMetadata = handler._staticPropertyContext.TestMetadata };
                _tracker ??= handler._objectTracker;
                var previous = TestSessionContext.StaticInitializationContext.Value;
                TestSessionContext.StaticInitializationContext.Value = _context;
                HashSet<object>? discoveryLeases = null;
                ObjectGraphDiscoverer.StaticPropertyGraph? discoveryGraph = null;
                // As for an instance property, the source's enumerator stays open until the value is prepared.
                PropertyInjector.PropertyData data = default;
                try
                {
                    var value = first ? await ResolveAsync(handler, property, row => data = row, cancellationToken).ConfigureAwait(false) : null;
                    if (value is not null)
                    {
                        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph { Boxes = new() };
                        HashSet<object>? trackerRoots = null;
                        var injections = new Dictionary<object, List<(object Value, InjectionEdge Kind)>>(ReferenceEqualityComparer<object>.Instance);
                        void Record(object target, object? item, InjectionEdge kind)
                        {
                            if (item == null) return;
                            lock (injections)
                            {
                                if (!injections.TryGetValue(target, out var edges)) injections.Add(target, edges = []);
                                edges.Add((item, kind));
                            }
                            if (kind != InjectionEdge.Assigned) RetainExistingLease(item);
                        }
                        // A cancelled session can finish while another property is still
                        // resolving. Retain an existing lease before returning to user code.
                        void RetainExistingLease(object item)
                        {
                            if (ReferenceEquals(item, value) || ObjectGraphDiscoverer.IsSimpleValue(item.GetType())) return;
                            lock (injections)
                            {
                                if (discoveryLeases?.Contains(item) != true && _tracker.TrackStaticLeaseObject(item, onlyIfTracked: true))
                                    (discoveryLeases ??= new(ReferenceEqualityComparer<object>.Instance)).Add(item);
                            }
                        }
                        Dictionary<object, Dictionary<string, (Type PropertyType, Func<object, object?> Getter)>>? unread = null;
                        _context.Events.StaticPropertyResolved = (target, item, unsharedClassInstance) =>
                        {
                            Record(target, item, InjectionEdge.Resolved);
                            // Unshared class data and tracker-owned DI results need cleanup even
                            // when discovery fails before the setter can publish the instance.
                            if (ReferenceEquals(item, value) || (!unsharedClassInstance && _context.Events.DataRowScopes?.IsTrackerOwnedResult(item) != true)
                                || ObjectGraphDiscoverer.IsSimpleValue(item.GetType())) return;
                            lock (injections)
                            {
                                // A non-disposable parent can still materialize disposable
                                // children before its own discovery initializer fails.
                                (trackerRoots ??= new(ReferenceEqualityComparer<object>.Instance)).Add(item);
                                if (unsharedClassInstance && item is not IDisposable and not IAsyncDisposable) return;
                                if ((discoveryLeases ??= new(ReferenceEqualityComparer<object>.Instance)).Add(item))
                                    _tracker.TrackStaticLeaseObject(item);
                            }
                        };
                        // A setter can store its argument and then throw. Keep its getter
                        // available for alias checks without assuming assignment succeeded.
                        _context.Events.StaticPropertyAssigning = (target, item, name, propertyType, getter) =>
                        {
                            if (item == null) return;
                            // Conversion can produce a different dependency from the source value.
                            RetainExistingLease(item);
                            if (getter == null) return;
                            // Retain the injected box even if only its child owns a resource.
                            if (item.GetType().IsValueType) graph.Boxes.Remember(target, name, item);
                            lock (injections)
                            {
                                unread ??= new(ReferenceEqualityComparer<object>.Instance);
                                if (!unread.TryGetValue(target, out var pending)) unread.Add(target, pending = []);
                                pending[name] = (propertyType, Core.PropertyInjection.PropertyAssignment.ForOwnership(getter, item));
                            }
                        };
                        _context.Events.StaticPropertyAssigned = (target, item) => Record(target, item, InjectionEdge.Assigned);
                        if (_releasing is { IsEmpty: false }) _context.Events.HoldStaticRead = HoldPendingReleases;
                        _context.Events.StaticPropertyReading = (target, property) =>
                        {
                            lock (injections)
                                if (unread != null && unread.TryGetValue(target, out var pending)) pending.Remove(property);
                        };
                        _context.Events.StaticPropertyRead = (target, item) => Record(target, item, InjectionEdge.Read);
                        _context.Events.StaticInjectionFailed = target =>
                        {
                            // Even the first getter can throw before producing an edge.
                            lock (injections)
                            {
                                if (!graph.DeferredInitializers.Add(target) || unread == null ||
                                    !unread.TryGetValue(target, out var pending) || pending.Count == 0) return;
                                unread.Remove(target);
                                // Do not call user getters from the failure callback. The ownership
                                // walk may need to distinguish a retained alias from a discarded value.
                                graph.PendingAssignments ??= new(ReferenceEqualityComparer<object>.Instance);
                                var checks = graph.PendingAssignments[target] = new(pending.Count);
                                foreach (var (propertyType, getter) in pending.Values)
                                    checks.Add((propertyType, new Lazy<object?>(() => getter(target))));
                            }
                        };
                        var injected = false;
                        _context.Events.StaticDiscovery = async (target, token) =>
                        {
                            // Raised after the target is injected.
                            if (ReferenceEquals(target, value)) injected = true;
                            if (target is not IAsyncDiscoveryInitializer && !ObjectGraphDiscoverer.MayHaveNestedObjects(target.GetType())) return;
                            // Discovery runs before assignment. Keep the actual edges for scope
                            // ownership even if a later getter returns a different child.
                            using var predecessors = HoldPendingReleases();
                            using var scan = new ObjectTracker.ScopeSnapshotHold();
                            scan.Protect(target);
                            var captured = new ObjectGraphDiscoverer.StaticPropertyGraph { Hold = scan, Boxes = graph.Boxes };
                            try
                            {
                                new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(target, token, captured);
                            }
                            finally
                            {
                                // A failed read must not be retried during ownership recovery.
                                lock (injections)
                                {
                                    (discoveryGraph ??= new()).IncludeScopeOwnership(captured);
                                    // An owning scope cannot publish its graph until injection completes.
                                    // Protect its children even if another tracker first leases one during
                                    // the discovery initializer. For tracker-owned sources, follow
                                    // ordinary edges only, leaving injected aliases with their own sources.
                                    var scoped = ObjectTracker.IsExternallyOwned(target);
                                    HashSet<object>? owned = null;
                                    foreach (var child in scan.Candidates)
                                    {
                                        if (ReferenceEquals(child, value) || discoveryLeases?.Contains(child) == true) continue;
                                        // Keep existing leases alive now. An untracked borrowed object
                                        // only needs a lease if its own discovery initializer starts.
                                        var requireTracked = !scoped;
                                        if (requireTracked && trackerRoots?.Contains(target) == true)
                                        {
                                            owned ??= ObjectGraphDiscoverer.DiscoverOwnedObjects([target], [], captured: captured);
                                            requireTracked = !owned.Contains(child);
                                        }
                                        if (_tracker.TrackStaticLeaseObject(child, onlyIfTracked: requireTracked))
                                            (discoveryLeases ??= new(ReferenceEqualityComparer<object>.Instance)).Add(child);
                                    }
                                }
                            }
                            scan.Dispose();
                            predecessors?.Dispose();
                            await InitializeGraphAsync(target, captured.GetInitializationLevels(target), token, child =>
                            {
                                lock (injections)
                                {
                                    if (ReferenceEquals(child, value)) return;
                                    if ((discoveryLeases ??= new(ReferenceEqualityComparer<object>.Instance)).Add(child))
                                        _tracker.TrackStaticLeaseObject(child);
                                }
                            }).ConfigureAwait(false);
                        };
                        try
                        {
                            await handler._propertyInjector.Value.EnsureInitializedAsync(value, handler._sessionObjectBag, _context.Events).ConfigureAwait(false);
                            // A value that was already prepared raises no event. Visit its properties to record its dependencies.
                            if (!injected)
                                await handler._propertyInjector.Value.InjectPropertiesAsync(value, handler._sessionObjectBag,
                                    methodMetadata: null, _context.Events).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (injections.ContainsKey(value) || discoveryGraph != null || _context.EventsIfCreated?.DataRowScopes != null)
                        {
                            // A later failure must not bypass cleanup of successful assignments.
                            graph.RecordFailure(ex);
                        }
                        finally
                        {
                            _context.Events.StaticPropertyResolved = null;
                            _context.Events.StaticPropertyAssigning = null;
                            _context.Events.StaticPropertyAssigned = null;
                            _context.Events.HoldStaticRead = null;
                            _context.Events.StaticPropertyReading = null;
                            _context.Events.StaticPropertyRead = null;
                            _context.Events.StaticInjectionFailed = null;
                            _context.Events.StaticDiscovery = null;
                        }
                        // A getter can return a fresh object on every read. Lease and initialize
                        // the same instances, keeping parent-first release order.
                        ObjectGraphDiscoverer.StaticPropertyGraph? scopeSnapshot = null;
                        var localScopes = _context.EventsIfCreated?.DataRowScopes;
                        // A service can also belong to a scope from another session.
                        using var hold = HoldPendingReleases() ?? new ObjectTracker.ScopeSnapshotHold();
                        graph.Hold = hold;
                        if (graph.Failure == null && localScopes != null)
                        {
                            // Capture a scoped fixture at its position among the roots, but
                            // keep earlier service identities separate from its live graph.
                            if (cancellationToken.IsCancellationRequested)
                                graph.RecordFailure(new OperationCanceledException(cancellationToken));
                            scopeSnapshot = new() { Hold = hold, Boxes = graph.Boxes };
                            scopeSnapshot.Children.Add(value, []);
                            foreach (var owner in localScopes.GetOwners())
                            foreach (var root in owner.GetStaticRoots())
                            {
                                var capture = ReferenceEquals(root, value) ? graph : scopeSnapshot;
                                capture.CaptureHiddenRoot(root);
                                if (capture.Failure != null) graph.RecordFailure(capture.Failure.SourceException);
                            }
                            scopeSnapshot.Children.Remove(value);
                        }
                        // A scoped fixture is also an ownership root. On interruption finish only
                        // its unread getters for cleanup, just as for a nested scoped service.
                        if ((graph.Failure != null || cancellationToken.CanBeCanceled) && !graph.Children.ContainsKey(value) && !graph.DeferredInitializers.Contains(value)
                            && ExternalObjectOwnership.IsOwned(value))
                            graph.Pending.Add(value, new());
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
                        // Only the fixture walk determines initialization. Earlier service
                        // identities still participate in ownership, without extra leases.
                        var initializationLevels = graph.Failure == null
                            ? graph.GetInitializationLevels(value)
                            : graph.RecoverAssignments(value, injections);
                        if (scopeSnapshot != null) graph.IncludeScopeOwnership(scopeSnapshot);
                        if (discoveryGraph != null) graph.IncludeScopeOwnership(discoveryGraph);
                        // Publish all roots together before refreshing individual objects. An
                        // injection on a sibling root can exclude an entire subtree from ownership.
                        if (_context.EventsIfCreated?.DataRowScopes is { } scopes)
                        {
                            foreach (var owner in scopes.GetOwners())
                                owner.CaptureStaticOwnership(graph);
                        }
                        // A failed or discarded assignment can leave the service outside the
                        // fixture walk. Its existing owners still need the discovery identities.
                        if (discoveryGraph != null)
                        {
                            foreach (var service in discoveryGraph.Children.Keys)
                                foreach (var owner in ExternalObjectOwnership.FindOwners(service))
                                    owner.CaptureOwnershipFor(service, [], retainPartialGraphOnError: true, captured: graph);
                        }
                        foreach (var level in graph.Levels)
                        {
                            foreach (var obj in level.Value)
                            {
                                foreach (var owner in ExternalObjectOwnership.FindOwners(obj))
                                {
                                    graph.CaptureHiddenRoot(obj);
                                    owner.CaptureOwnershipFor(obj, [], retainPartialGraphOnError: true, captured: graph);
                                }
                                // An interned string or other scalar cannot keep a session's scopes alive.
                                if (ReferenceEquals(obj, value) || ObjectGraphDiscoverer.IsSimpleValue(obj.GetType())) continue;
                                if (discoveryLeases?.Remove(obj) != true) _tracker.TrackStaticLeaseObject(obj);
                                _trackedObjects.Add(obj);
                            }
                        }
                        if (discoveryLeases != null)
                        {
                            _trackedObjects.AddRange(discoveryLeases);
                            var combined = graph.OrderDiscoveryLeases(value, _trackedObjects);
                            if (localScopes != null && discoveryLeases.Count > 0)
                            {
                                _discoveryReleases = new(ReferenceEqualityComparer<object>.Instance);
                                foreach (var item in discoveryLeases)
                                    _discoveryReleases.Add(item, localScopes.RetainDiscoveryScopes(combined.GetDependencies(item)));
                            }
                            discoveryLeases.Clear();
                        }
                        else if (!ReferenceEquals(initializationLevels, graph.Levels))
                        {
                            // At the cutoff a parent can have a deeper alias than its
                            // child. Release all of its leases before the child's last one.
                            var ranks = new Dictionary<object, int>(ReferenceEqualityComparer<object>.Instance);
                            foreach (var level in initializationLevels)
                                foreach (var obj in level.Value) ranks[obj] = level.Key;
                            _trackedObjects.Sort((left, right) => ranks[left].CompareTo(ranks[right]));
                        }
                        // A getter must not synchronously wait for a protected child's final release.
                        // Signal before awaiting initialization, with using for exceptional exits.
                        hold.Dispose();
                        graph.Failure?.Throw();
                        _uninitializedLevels = initializationLevels;
                    }

                    var enumeration = data;
                    data = default;
                    await enumeration.DisposeAsync().ConfigureAwait(false);

                    if (handler._executing && _uninitializedLevels is { } levels)
                    {
                        _uninitializedLevels = null;
                        _initialization = InitializeGraphAsync(_value!, levels, cancellationToken);
                        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
                        _initialization = null;
                        StaticPropertyRegistry.StoreInitializedValue(property.DeclaringType, property.PropertyName, _value!);
                        _publishedProperty = property;
                    }

                    return _value;
                }
                catch (Exception ex)
                {
                    _waitCancelled = ex is OperationCanceledException && cancellationToken.IsCancellationRequested;
                    _error = ex;
                    throw;
                }
                finally
                {
                    // Only still open after a failure, which is already recorded.
                    try { await data.DisposeAsync().ConfigureAwait(false); }
                    catch { }
                    if (discoveryLeases is { Count: > 0 }) _trackedObjects.AddRange(discoveryLeases);
                    TestSessionContext.StaticInitializationContext.Value = previous;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "The property type is preserved by the injection plan.")]
        private async Task<object?> ResolveAsync(StaticPropertyHandler handler, StaticPropertyMetadata property,
            Action<PropertyInjector.PropertyData> opened, CancellationToken cancellationToken)
        {
            // Generated initializers cover the properties that no injection plan contains.
            var context = PropertyInjector.CreateStaticContext(property.DeclaringType, property.PropertyName, handler._sessionObjectBag, _context!.Events)
                ?? (handler._supplied.TryGetValue(property, out var supplied)
                    ? PropertyInitializationContext.ForCaching(supplied, handler._sessionObjectBag, null, _context.Events, null)
                    : null);
            object? source;
            if (context == null)
            {
                source = await property.InitializerAsync().ConfigureAwait(false);
            }
            else
            {
                var data = await handler._propertyInjector.Value.ReadPropertyDataAsync(context, cancellationToken).ConfigureAwait(false);
                opened(data);
                source = data.Value;
            }
            // A row can hold a task for the value.
            if (source is Task task && context?.PropertyType.IsInstanceOfType(task) == false)
            {
                // Cancellation ends only the wait. The release then waits for the task and its result.
                _pendingSource = task;
                await task.WaitAsync(cancellationToken).ConfigureAwait(false);
                _pendingSource = null;
                source = MethodDataSourceAttribute.GetTaskResult(task);
            }
            if (source == null) return null;
            Track(source);
            if (context == null) return _value = source;

            var value = CastHelper.CastIfNeeded(context.PropertyType, source);
            if (value == null) return null;
            if (!ReferenceEquals(value, source)) Track(value);
            // Setters that an older generator emitted unbox the instance of a struct. Do not run its constructor.
            context.PropertySetter(property.DeclaringType.IsValueType ? CreateDefault(property.DeclaringType) : null!, value);
            Volatile.Write(ref _value, value);
            return value;

            void Track(object item)
            {
                _tracker!.TrackStaticLeaseObject(item);
                _trackedObjects.Add(item);
            }
        }

        [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "No constructor runs.")]
        private static object CreateDefault(Type type)
#if NET
            => RuntimeHelpers.GetUninitializedObject(type);
#else
            => System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
#endif

        private async ValueTask ReleaseAsync(StaticPropertyHandler handler)
        {
            Task? initialization;
            Task? pendingSource;
            Exception? error;
            TestBuilderContext context;
            ObjectTracker tracker;
            List<object> trackedObjects;
            object[]? releasing = null;
            Dictionary<object, Func<ValueTask>?>? discoveryReleases;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _owners.Remove(handler);
                if (_owners.Count != 0) return;
                initialization = _initialization;
                pendingSource = _pendingSource;
                error = _error;
                context = _context!;
                tracker = _tracker!;
                trackedObjects = _trackedObjects;
                discoveryReleases = _discoveryReleases;
                if (_publishedProperty is { } property)
                    StaticPropertyRegistry.RemoveInitializedValue(property.DeclaringType, property.PropertyName);
                _publishedProperty = null;
                _value = null;
                _uninitializedLevels = null;
                _initialization = null;
                _pendingSource = null;
                _discoveryReleases = null;
                _context = null;
                _error = null;
                _tracker = null;
                // The task can finish between cancellation of the wait and this callback.
                var defer = (initialization ?? pendingSource) is { } unfinished && (_waitCancelled || !unfinished.IsCompleted);
                _waitCancelled = false;
                if (!defer)
                {
                    await ReleaseResourcesAsync(deferred: false).ConfigureAwait(false);
                    return;
                }

                // Cancellation ends the wait, not the initializer. Hand off this graph
                // alone so later callbacks and a fresh acquisition can proceed.
                releasing = trackedObjects.ToArray();
                (_releasing ??= new()).TryAdd(releasing, 0);
                _trackedObjects = [];
            }
            finally
            {
                _gate.Release();
            }

            handler._fixtureCleanup.Retain(handler.ReportDeferredReleaseAsync(ReleaseResourcesAsync(deferred: true)));

            async Task ReleaseResourcesAsync(bool deferred)
            {
                // The initializer may already have finished. A synchronous Dispose must
                // not prevent the session from reaching its remaining callbacks.
                if (deferred) await Task.Yield();
                var errors = new List<Exception>();
                if (initialization != null)
                {
                    try { await initialization.ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        if (!ReferenceEquals(ex, error) && ex is not OperationCanceledException) errors.Add(ex);
                    }
                }
                if (pendingSource != null)
                {
                    try
                    {
                        await pendingSource.ConfigureAwait(false);
                        if (MethodDataSourceAttribute.GetTaskResult(pendingSource) is { } result)
                        {
                            tracker.TrackStaticLeaseObject(result);
                            trackedObjects.Add(result);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!ReferenceEquals(ex, error) && ex is not OperationCanceledException) errors.Add(ex);
                    }
                }
                // A fixture (including a nested fixture) can also belong to another static
                // property. Keep this graph's scopes until every fixture's final lease ends.
                // A discovery-only lease has its own scope references. The extra count
                // keeps the session alive until this entire release pass has finished.
                List<Task>? pending = deferred ? [] : null;
                var remaining = trackedObjects.Count - (discoveryReleases?.Count ?? 0) + 1;
                var disposeScopes = OnFinalLease(DisposeScopesAsync);
                ValueTask ReleaseScopesAsync() => Interlocked.Decrement(ref remaining) == 0 ? disposeScopes() : default;

                async ValueTask DisposeScopesAsync()
                {
                    var scopeErrors = new List<Exception>();
                    await TestOnDisposeRaiser.RaiseForSessionAsync(context, scopeErrors).ConfigureAwait(false);
                    if (scopeErrors.Count > 0) throw new AggregateException("Errors occurred while disposing static scopes", scopeErrors);
                }
                foreach (var obj in trackedObjects)
                {
                    Func<ValueTask>? release = ReleaseScopesAsync;
                    if (discoveryReleases?.TryGetValue(obj, out var callback) == true)
                        release = callback == null ? null : OnFinalLease(callback);
                    try { await tracker.ReleaseStaticLeaseObjectAsync(obj, release).ConfigureAwait(false); }
                    catch (Exception ex) { errors.Add(ex); }
                }
                try { await ReleaseScopesAsync().ConfigureAwait(false); }
                catch (Exception ex) { errors.Add(ex); }
                if (releasing != null)
                {
                    _releasing!.TryRemove(releasing, out _);
                    releasing = null;
                }
                trackedObjects.Clear();
                if (pending != null)
                {
                    foreach (var task in pending)
                    {
                        try { await task.ConfigureAwait(false); }
                        catch (Exception ex) { errors.Add(ex); }
                    }
                }
                if (errors.Count > 0) throw new AggregateException("Errors occurred while disposing shared static property", errors);

                // A replacement session may release the last lease. Let it signal the
                // original session without running its callbacks or inheriting its errors.
                // Start each wait independently so unrelated scopes can still close.
                Func<ValueTask> OnFinalLease(Func<ValueTask> release)
                {
                    if (pending == null) return release;
                    var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pending.Add(ReleaseWhenReadyAsync());
                    return () =>
                    {
                        ready.SetResult(true);
                        return default;
                    };

                    async Task ReleaseWhenReadyAsync()
                    {
                        await ready.Task.ConfigureAwait(false);
                        await release().ConfigureAwait(false);
                    }
                }
            }
        }
    }

    public StaticPropertyHandler(TUnitFrameworkLogger logger,
        ObjectTracker objectTracker,
        TrackableObjectGraphProvider trackableObjectGraphProvider,
        Lazy<PropertyInjector> propertyInjector,
        TestSessionContext sessionContext, DispatchedFixtureCleanup? fixtureCleanup = null)
    {
        _sessionContext = sessionContext;
        _staticPropertyContext = sessionContext.StaticPropertyContext;
        _fixtureCleanup = fixtureCleanup ?? new();
        _logger = logger;
        _objectTracker = objectTracker;
        _trackableObjectGraphProvider = trackableObjectGraphProvider;
        _propertyInjector = propertyInjector;
    }

    /// <summary>
    /// Initialize all registered static properties, and those that a test already borrowed, before tests run
    /// </summary>
    public async Task InitializeStaticPropertiesAsync(CancellationToken cancellationToken)
    {
        if (!SourceRegistrar.IsEnabled && !_initialized) await ResolveUnregisteredPropertiesAsync(cancellationToken).ConfigureAwait(false);

        await InitializeStaticPropertiesAsync(StaticPropertyRegistry.GetRegisteredProperties()
            .Select(static p => GetProperty(p.DeclaringType, p.PropertyName, p.PropertyType)).Distinct(), cancellationToken).ConfigureAwait(false);
        await InitializeBorrowedPropertiesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task InitializeBorrowedPropertiesAsync(CancellationToken cancellationToken)
    {
        while (_borrowed.TryDequeue(out var property))
        {
            // The tests that borrowed the value report the failure. Others must still run.
            try { await GetValueAsync(property, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) { _unreported.TryAdd(property, ex); }
        }
    }

    // Without generated initializers, helper classes that no test injects still get their values.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is not used in AOT")]
    private async Task ResolveUnregisteredPropertiesAsync(CancellationToken cancellationToken)
    {
        foreach (var property in StaticPropertyReflectionInitializer.GetExportedStaticProperties((assembly, ex) =>
            _logger.LogWarning($"Failed to scan assembly {assembly.FullName} for static properties: {ex.Message}")))
        {
            try
            {
                await GetValueAsync(GetProperty(property.DeclaringType!, property.Name, property.PropertyType), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                await _logger.LogWarningAsync($"Failed to resolve static property {property.DeclaringType!.FullName}.{property.Name}: {ex}").ConfigureAwait(false);
            }
        }
    }

    // All sessions share the entry, because they share the property.
    private static StaticPropertyMetadata GetProperty(Type declaringType, string name, Type propertyType)
        => s_properties.GetOrAdd((declaringType, name), key =>
            StaticPropertyRegistry.GetRegisteredProperties().FirstOrDefault(p => p.DeclaringType == key.DeclaringType && p.PropertyName == key.Name)
            ?? new StaticPropertyMetadata
            {
                DeclaringType = key.DeclaringType, PropertyName = key.Name, PropertyType = propertyType,
                InitializerAsync = static () => Task.FromResult<object?>(null)
            });

    /// <summary>
    /// Gets the session's value of a static property for a test or fixture that uses it.
    /// </summary>
    public ValueTask<object?> GetValueAsync(Type declaringType, string name, Type propertyType, CancellationToken cancellationToken,
        PropertyInjectionMetadata? supplied = null)
    {
        if (_values.TryGetValue((declaringType, name), out var value)) return new(value);

        var property = GetProperty(declaringType, name, propertyType);
        if (supplied != null) _supplied.TryAdd(property, supplied);
        // A dependency of another static property is initialized with that property.
        if (!_executing && TestSessionContext.StaticInitializationContext.Value == null) _borrowed.Enqueue(property);
        if (!_executing) return GetValueAsync(property, cancellationToken);
        // The first test gets the original error. The entry wraps it for the others.
        if (!_unreported.IsEmpty && _unreported.TryRemove(property, out var error)) return new(Task.FromException<object?>(error));
        // The token of a test ends only its own wait. It must not cancel the session's fixture.
        return new(GetValueAsync(property, _executionToken).AsTask().WaitAsync(cancellationToken));
    }

    private async ValueTask<object?> GetValueAsync(StaticPropertyMetadata property, CancellationToken cancellationToken)
    {
        var shared = s_sharedInitializations.GetValue(property, static _ => new());
        if (!InitializationChain.TryEnter(shared, out var wait))
        {
            return shared.Value;
        }

        using (wait)
        {
            if (TestContext.Current != null)
            {
                // The value belongs to the session, not to the test that happens to need it first.
#if NET
                Activity.Current = null;
#endif
                AmbientContexts.SetTest(null);
                AmbientContexts.SetSession(_sessionContext);
            }

            var executing = _executing;
            var value = await shared.AcquireAsync(this, property, cancellationToken).ConfigureAwait(false);
            if (executing == _executing) _values.TryAdd((property.DeclaringType, property.PropertyName), value);
            return value;
        }
    }

    internal async Task InitializeStaticPropertiesAsync(IEnumerable<StaticPropertyMetadata> properties, CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            if (_initializationError is { } error) throw new InvalidOperationException("Static property initialization previously failed", error);
            return;
        }
        _initialized = true;
        _executionToken = cancellationToken;
        _executing = true;
        _values.Clear();

        foreach (var property in properties)
        {
            try
            {
                await GetValueAsync(property, cancellationToken).ConfigureAwait(false);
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
            await LogCleanupErrorAsync(exception).ConfigureAwait(false);
        }
    }

    private async Task ReportDeferredReleaseAsync(Task release)
    {
        try { await release.ConfigureAwait(false); }
        catch (Exception error)
        {
            try { await LogCleanupErrorAsync(error).ConfigureAwait(false); }
            catch (Exception logError)
            {
                // Preserve both failures for the cleanup observer if the session logger has closed.
                throw new AggregateException(error, logError);
            }
        }
    }

    private Task LogCleanupErrorAsync(Exception exception)
        => _logger.LogErrorAsync($"Error during static property cleanup after failed initialization: {exception}");

    /// <summary>
    /// Track all initialized static properties
    /// This should be called once all static properties are initialized and before tests begin
    /// </summary>
    public void TrackStaticProperties()
    {
        // Values that are first used later have only their session lease.
        _trackedValues = _trackableObjectGraphProvider.GetStaticPropertyTrackableObjects().ToArray();
        _objectTracker.TrackStaticProperties();
    }

    /// <summary>
    /// Dispose all tracked static properties at session end.
    /// Goes through the ObjectTracker (decrementing the +1 reference TrackStaticProperties took)
    /// rather than disposing directly, so the tracking entry is removed and the session-end
    /// sweep in TestSessionCoordinator does not dispose the same object a second time.
    /// </summary>
    public Task DisposeStaticPropertiesAsync(List<Exception> cleanupExceptions)
        => DisposeStaticPropertiesAsync(cleanupExceptions, _trackedValues);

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
    private static async Task InitializeGraphAsync(object root, SortedList<int, HashSet<object>> graph, CancellationToken cancellationToken, Action<object>? retainDiscovery = null)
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
            if (retainDiscovery != null)
            {
                if (obj is IAsyncDiscoveryInitializer and (IDisposable or IAsyncDisposable))
                    retainDiscovery(obj);
                await ObjectInitializer.InitializeForDiscoveryAsync(obj, cancellationToken).ConfigureAwait(false);
            }
            else if (TestContext.Current is { } context)
                await ObjectInitializer.InitializeOwnedFixtureAsync(obj, context, cancellationToken).ConfigureAwait(false);
            else
                await ObjectInitializer.InitializeAsync(obj, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
