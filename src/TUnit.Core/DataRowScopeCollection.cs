using System.Runtime.CompilerServices;
using TUnit.Core.Discovery;
using TUnit.Core.Tracking;

namespace TUnit.Core;

/// <summary>
/// Owns a row's scopes. Object lookup releases each scope at its first resolved object's graph
/// depth; completion releases scopes left by failed factories or untracked values.
/// </summary>
internal sealed class DataRowScopeCollection
{
    private readonly object _lock = new();
    private readonly List<ScopeOwner> _owners = [];
    private readonly Dictionary<object, List<ScopeOwner>> _objects = new(Helpers.ReferenceEqualityComparer<object>.Instance);
    private HashSet<ScopeOwner>? _deferredPropertyCleanup;
    private List<PropertyCleanup>? _pendingPropertyCleanup;
    private int _preparingRoots;
    private TaskCompletionSource<bool>? _rootsPrepared;
    private List<(ScopeOwner Parent, ScopeOwner Dependency)>? _propertyCleanupEdges;
    private readonly record struct PropertyCleanup(object Instance, object[] Children, ScopeOwner[] Parents, ScopeOwner[] Dependencies, bool IsReceiver);

    internal ScopeOwner Register(object? scope)
    {
        var owner = new ScopeOwner(scope);
        lock (_lock)
            _owners.Add(owner);
        return owner;
    }

    // Releasing a failed assignment's cleanup reference need not dispose the value:
    // an ordinary argument may still hold it. Keep dependencies until row completion.
    internal void RegisterPropertyCleanup(IAsyncDisposable? cleanup, object instance, HashSet<object> children, bool isReceiver = false)
    {
        var owner = cleanup == null ? null : new ScopeOwner(cleanup);
        lock (_lock)
        {
            // Snapshot direct edges in child-first registration order. A later
            // cleanup lease must not turn a back-edge into a second disposal path.
            _objects.TryGetValue(instance, out var existing);
            ScopeOwner[] parents = owner == null ? existing?.ToArray() ?? [] : [owner];
            var dependencies = new HashSet<ScopeOwner>();
            if (owner != null)
            {
                _owners.Add(owner);
                if (existing == null) _objects.Add(instance, [owner]);
                else
                {
                    dependencies.UnionWith(existing);
                    existing.Add(owner);
                }
            }
            foreach (var child in children)
                if (_objects.TryGetValue(child, out var owners)) dependencies.UnionWith(owners);
            if (children.Count > 0 || dependencies.Count > 0)
                (_pendingPropertyCleanup ??= []).Add(new(instance, children.ToArray(), parents, dependencies.ToArray(), isReceiver));
        }
    }

    // Failed registration tracks its arguments after the setter throws. Resolve
    // ownership here, once the row's scopes have captured their initializer graphs.
    private HashSet<ScopeOwner> ResolvePropertyScopes(List<PropertyCleanup> assignments)
    {
        var pending = new HashSet<ScopeOwner>();
        foreach (var assignment in assignments)
        {
            var parents = new HashSet<ScopeOwner>(assignment.Parents);
            AddCapturedOwners(assignment.Instance, parents);
            // A receiver can itself be rejected later in the row. Its cleanup lease
            // then postdates the snapshot but must still precede the value it kept.
            if (assignment.IsReceiver && _objects.TryGetValue(assignment.Instance, out var current)) parents.UnionWith(current);
            if (parents.Count == 0 && (!assignment.IsReceiver || assignment.Instance is not IDisposable and not IAsyncDisposable)) continue;
            var dependencies = new HashSet<ScopeOwner>(assignment.Dependencies);
            foreach (var child in assignment.Children)
                AddCapturedOwners(child, dependencies);
            dependencies.ExceptWith(parents);
            foreach (var dependency in dependencies)
                if ((_deferredPropertyCleanup ??= []).Add(dependency))
                    pending.Add(dependency);

            // Different roots of a shared scope can supply different edges. Moving the
            // scope on each registration can undo an earlier consumer's ordering.
            foreach (var parent in parents)
                foreach (var dependency in dependencies)
                    (_propertyCleanupEdges ??= []).Add((parent, dependency));
        }
        assignments.Clear();
        return pending;

        void AddCapturedOwners(object value, HashSet<ScopeOwner> owners)
        {
            // Descendants are not release keys. Only use owners already in this row.
            foreach (var owner in ExternalObjectOwnership.FindOwners(value))
                if (_owners.Contains(owner)) owners.Add(owner);
        }
    }

    // A scope resolving several objects is released at the first object's graph depth;
    // subsequent releases share the same once-only owner.
    internal void RegisterObject(ScopeOwner owner, object? instance)
    {
        if (instance is null)
        {
            return;
        }

        owner.RegisterObject(instance);
        lock (_lock)
        {
            if (!_objects.TryGetValue(instance, out var owners))
                _objects.Add(instance, owners = []);
            if (!owners.Contains(owner))
                owners.Add(owner);
        }
    }

    internal ScopeOwner[] GetOwners()
    {
        lock (_lock) return _owners.ToArray();
    }

    internal bool IsTrackerOwnedResult(object instance)
    {
        lock (_lock)
            return _objects.TryGetValue(instance, out var owners) && owners.Any(owner => !owner.OwnsCreatedObjects);
    }

    // A discarded service can still be leased by a different session. Delay only the
    // scopes that own or supplied that service or one of its captured dependencies.
    internal Func<ValueTask>? RetainDiscoveryScopes(HashSet<object> dependencies)
    {
        var retained = new HashSet<ScopeOwner>();
        lock (_lock)
        {
            foreach (var dependency in dependencies)
                if (_objects.TryGetValue(dependency, out var owners)) retained.UnionWith(owners);
        }
        foreach (var owner in GetOwners())
            if (dependencies.Any(owner.Owns)) retained.Add(owner);
        if (retained.Count == 0) return null;
        foreach (var owner in retained) owner.RetainDiscoveryReference();
        return async () =>
        {
            List<Exception>? errors = null;
            foreach (var owner in retained)
            {
                try { await owner.ReleaseReferenceAsync().ConfigureAwait(false); }
                catch (Exception ex) { (errors ??= []).Add(ex); }
            }
            if (errors != null) throw new AggregateException("Errors releasing discovery scopes", errors);
        };
    }

    internal void CaptureOwnership(IEnumerable<object?>? injectedRoots = null)
    {
        foreach (var owner in GetOwners()) owner.CaptureOwnership(injectedRoots ?? []);
    }

    internal DataRowScopeCollection Clone()
    {
        var clone = new DataRowScopeCollection();
        clone.AddRange(this);
        return clone;
    }

    internal void AddRange(DataRowScopeCollection scopes)
    {
        // Snapshot the source before locking the destination to avoid lock-order inversions.
        ScopeOwner[] owners;
        ScopeOwner[]? deferred;
        PropertyCleanup[]? pending;
        (ScopeOwner Parent, ScopeOwner Dependency)[]? edges;
        KeyValuePair<object, ScopeOwner[]>[] objects;
        lock (scopes._lock)
        {
            owners = scopes._owners.ToArray();
            deferred = scopes._deferredPropertyCleanup?.ToArray();
            pending = scopes._pendingPropertyCleanup?.ToArray();
            edges = scopes._propertyCleanupEdges?.ToArray();
            objects = scopes._objects.Select(pair =>
                new KeyValuePair<object, ScopeOwner[]>(pair.Key, pair.Value.ToArray())).ToArray();
        }
        // Owners already registered these roots in the source; copying lookup entries must not
        // re-enter the tracker while holding the destination collection lock.
        lock (_lock)
        {
            _owners.AddRange(owners);
            if (deferred != null) (_deferredPropertyCleanup ??= []).UnionWith(deferred);
            if (pending != null) (_pendingPropertyCleanup ??= []).AddRange(pending);
            if (edges != null) (_propertyCleanupEdges ??= []).AddRange(edges);
            foreach (var pair in objects)
            {
                if (!_objects.TryGetValue(pair.Key, out var registered))
                    _objects.Add(pair.Key, registered = []);
                foreach (var owner in pair.Value)
                    if (!registered.Contains(owner)) registered.Add(owner);
            }
        }
    }

    // Even roots in the failed assignment can finish injection on another branch.
    // Refresh all deferred roots after setup, before releasing even an early alias.
    private ValueTask<bool> PrepareDeferredRootsAsync()
    {
        lock (_lock)
        {
            // A getter can re-enter cleanup. Let the outer call finish preparing
            // the row, while an independent release must still run afterwards.
            if (_preparingRoots == Environment.CurrentManagedThreadId) return new(false);
            if (_preparingRoots != 0)
                return new((_rootsPrepared ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task);
            _preparingRoots = Environment.CurrentManagedThreadId;
        }
        try
        {
            var captured = new Dictionary<object, List<object>>(Helpers.ReferenceEqualityComparer<object>.Instance);
            while (true)
            {
                HashSet<ScopeOwner> pending;
                lock (_lock)
                {
                    if (_pendingPropertyCleanup is not { Count: > 0 }) return new(true);
                    pending = ResolvePropertyScopes(_pendingPropertyCleanup);
                    if (pending.Count == 0) return new(true);
                }
                // A clone may already have completed a shared owner.
                var roots = pending.Where(owner => !owner.IsDisposed).SelectMany(owner => owner.GetRoots());
                foreach (var (value, children) in ObjectGraphDiscoverer.DiscoverPropertyCleanup(roots, captured))
                {
                    // A non-owning scope records a lookup but leaves disposal to the tracker.
                    bool retained;
                    lock (_lock) retained = _objects.TryGetValue(value, out var owners) && owners.Exists(static owner => owner.OwnsCreatedObjects);
                    var lease = !retained && value is IDisposable or IAsyncDisposable && !ObjectTracker.IsExternallyOwned(value)
                        ? ObjectTracker.RetainForRowCleanup(value) : null;
                    RegisterPropertyCleanup(lease, value, children);
                }
            }
        }
        finally
        {
            TaskCompletionSource<bool>? ready;
            lock (_lock)
            {
                _preparingRoots = 0;
                _pendingPropertyCleanup = null;
                ready = _rootsPrepared;
                _rootsPrepared = null;
            }
            ready?.TrySetResult(true);
        }
    }

    private async ValueTask<List<Exception>?> ReleaseAfterPreparationAsync(object? instance, List<Exception>? exceptions)
    {
        if (!await PrepareDeferredRootsAsync().ConfigureAwait(false)) return exceptions;
        return await (instance == null ? CompleteAsync(exceptions) : ReleaseAsync(instance, exceptions)).ConfigureAwait(false);
    }

    internal ValueTask<List<Exception>?> ReleaseAsync(object instance, List<Exception>? exceptions = null)
    {
        if (_pendingPropertyCleanup != null) return ReleaseAfterPreparationAsync(instance, exceptions);
        ScopeOwner[] owners;
        lock (_lock)
        {
            if (!_objects.TryGetValue(instance, out var registered) || _deferredPropertyCleanup != null && registered.Exists(_deferredPropertyCleanup.Contains))
                return new ValueTask<List<Exception>?>(exceptions);
            owners = registered.ToArray();
        }
        return DisposeAsync(owners, exceptions);
    }

    internal ValueTask<List<Exception>?> CompleteAsync(List<Exception>? exceptions = null)
    {
        if (_pendingPropertyCleanup != null) return ReleaseAfterPreparationAsync(null, exceptions);
        ScopeOwner[] owners;
        lock (_lock)
            owners = GetCompletionOrder();
        return DisposeAsync(owners, exceptions);
    }

    private ScopeOwner[] GetCompletionOrder()
    {
        var owners = _owners.ToArray();
        if (_propertyCleanupEdges == null) return owners;

        // A consumer reaches more scopes than its dependency unless they share
        // a cycle. Keep registration order for ties and leave unrelated scopes
        // in their original positions.
        var dependencies = _propertyCleanupEdges.ToLookup(edge => edge.Parent, edge => edge.Dependency);
        var affected = new HashSet<ScopeOwner>(_propertyCleanupEdges.Select(edge => edge.Dependency));
        affected.UnionWith(dependencies.Select(group => group.Key));
        var pending = new Stack<ScopeOwner>();
        var reached = new HashSet<ScopeOwner>();
        var ordered = owners.Where(affected.Contains).OrderByDescending(CountReachable).ToArray();
        var next = 0;
        for (var i = 0; i < owners.Length; i++)
            if (affected.Contains(owners[i])) owners[i] = ordered[next++];
        return owners;

        int CountReachable(ScopeOwner owner)
        {
            reached.Clear();
            reached.Add(owner);
            pending.Push(owner);
            while (pending.Count > 0)
                foreach (var dependency in dependencies[pending.Pop()])
                    if (reached.Add(dependency)) pending.Push(dependency);
            return reached.Count;
        }
    }

    private static async ValueTask<List<Exception>?> DisposeAsync(ScopeOwner[] owners, List<Exception>? exceptions)
    {
        foreach (var owner in owners)
        {
            try
            {
                await owner.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                (exceptions ??= []).Add(exception);
            }
        }

        return exceptions;
    }

    /// <summary>Shared by cloned rows; scope disposal is attempted once, including when it throws.</summary>
    internal sealed class ScopeOwner
    {
        private readonly object? _scope;
        internal bool OwnsCreatedObjects { get; set; }
        // Keep exclusions from wider graphs when a foreign row refreshes only an owned child.
        private readonly ConditionalWeakTable<object, object> _injectedObjects = new();
        private readonly List<WeakReference<object>> _injectedIdentities = [];
        private readonly object _ownershipLock = new();
        private readonly HashSet<object> _roots = new(Helpers.ReferenceEqualityComparer<object>.Instance);
        private readonly HashSet<object> _pinnedObjects = new(Helpers.ReferenceEqualityComparer<object>.Instance);
        private readonly ConditionalWeakTable<object, object> _ownedObjects = new();
        private static readonly object Membership = new();
        private int _disposed;
        private int _references = 1;
        internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        internal object[] GetRoots()
        {
            lock (_ownershipLock) return _roots.ToArray();
        }

        internal ScopeOwner(object? scope)
        {
            _scope = scope;
            OwnsCreatedObjects = scope is IDisposable or IAsyncDisposable;
            // The row always disposes its scope, even when resolved services stay tracker-owned.
            if (scope is IDisposable or IAsyncDisposable)
            {
                ExternalObjectOwnership.Register(scope, this);
                RetainWhileCounted(scope);
            }
        }

        internal void RegisterObject(object instance)
        {
            if (!OwnsCreatedObjects) return;
            bool added;
            lock (_ownershipLock) added = _roots.Add(instance);
            if (added)
            {
                ExternalObjectOwnership.Register(instance, this);
                RetainWhileCounted(instance);
            }
        }

        internal bool Owns(object instance)
        {
            lock (_ownershipLock)
                return ReferenceEquals(instance, _scope) || _roots.Contains(instance) || _ownedObjects.TryGetValue(instance, out _);
        }

        // Remember previously exposed identities weakly: the container owns their lifetime.
        // A changed graph must not make this handle retain otherwise unreachable dependencies.
        internal void CaptureOwnership(IEnumerable<object?> injectedRoots)
        {
            object[] roots;
            lock (_ownershipLock) roots = _roots.ToArray();
            CaptureOwnership(roots, injectedRoots);
        }

        internal object[] GetStaticRoots()
        {
            if (!OwnsCreatedObjects) return [];
            lock (_ownershipLock) return _roots.ToArray();
        }

        internal void CaptureStaticOwnership(ObjectGraphDiscoverer.StaticPropertyGraph captured)
        {
            var roots = GetStaticRoots();
            foreach (var root in roots) captured.CaptureHiddenRoot(root);
            CaptureOwnership(roots, [], retainPartialGraphOnError: true, captured);
        }

        // A foreign row consumes only this graph; other roots may already be disposed.
        internal void CaptureOwnershipFor(object root, IEnumerable<object?> injectedRoots, bool retainPartialGraphOnError = false, ObjectGraphDiscoverer.StaticPropertyGraph? captured = null)
            => CaptureOwnership([root], injectedRoots, retainPartialGraphOnError, captured);

        private void CaptureOwnership(object[] roots, IEnumerable<object?> injectedRoots, bool retainPartialGraphOnError = false, ObjectGraphDiscoverer.StaticPropertyGraph? captured = null)
        {
            if (!OwnsCreatedObjects || roots.Length == 0) return;
            // Discover outside the ownership lock: user getters can enter tracker code.
            // Publish after discovery (or best-effort failed-factory traversal), preserving concurrent exclusions.
            var injected = new HashSet<object>(Helpers.ReferenceEqualityComparer<object>.Instance);
            lock (_ownershipLock)
                CollectInjectedIdentities(injected);
            var owned = ObjectGraphDiscoverer.DiscoverOwnedObjects(roots, injectedRoots, injected, retainPartialGraphOnError, captured);
            lock (_ownershipLock)
            {
                CollectInjectedIdentities(injected);
                foreach (var instance in injected)
                {
                    if (!_injectedObjects.TryGetValue(instance, out _))
                    {
                        _injectedObjects.Add(instance, Membership);
                        _injectedIdentities.Add(new WeakReference<object>(instance));
                    }
                    // Explicit scope and resolved roots always remain container-owned.
                    if (ReferenceEquals(instance, _scope) || _roots.Contains(instance)) continue;
                    if (_ownedObjects.Remove(instance))
                        ExternalObjectOwnership.Unregister(instance, this);
                }
                owned.ExceptWith(injected);
                foreach (var instance in owned)
                {
                    if (_ownedObjects.TryGetValue(instance, out _)) continue;
                    _ownedObjects.Add(instance, Membership);
                    ExternalObjectOwnership.Register(instance, this);
                }
            }
            // Lock order is tracker counter -> ownership -> registry OwnerSet. Never enter
            // a tracker counter while holding the ownership lock: callbacks can re-enter it.
            foreach (var instance in owned) RetainWhileCounted(instance);
        }

        // Called under the ownership lock. Compact dead identities without retaining their targets.
        private void CollectInjectedIdentities(HashSet<object> injected)
        {
            for (var i = _injectedIdentities.Count - 1; i >= 0; i--)
            {
                if (_injectedIdentities[i].TryGetTarget(out var instance)) injected.Add(instance);
                else _injectedIdentities.RemoveAt(i);
            }
        }

        // An unrelated source may already hold this service in another session. Its existing
        // reference keeps the owner handle alive even after this row/session has completed.
        // The generic count callback releases that handle with the last reference, not forever.
        internal void RetainWhileCounted(object instance)
            => Tracking.ObjectTracker.UpdateExternalOwnerPin(instance, this, release: false);

        internal void RemoveCountedPin(object instance)
        {
            lock (_ownershipLock) _pinnedObjects.Remove(instance);
        }

        // Called under the tracker counter lock, so a retired counter cannot remove
        // a pin being reused by a concurrent consumer of a replacement counter.
        internal void RetainWhileCountedCore(object instance)
        {
            if (instance is not IDisposable and not IAsyncDisposable) return;
            lock (_ownershipLock)
            {
                if (!_pinnedObjects.Add(instance)) return;
            }
            // Registration may invoke the callback immediately. Never hold the ownership lock
            // while entering the counter, whose callbacks also run during tracker cleanup.
            Tracking.ObjectTracker.OnDisposed(instance, () =>
            {
                Tracking.ObjectTracker.UpdateExternalOwnerPin(instance, this, release: true);
            });
        }

        internal void RetainDiscoveryReference() => Interlocked.Increment(ref _references);

        internal ValueTask DisposeAsync()
            => Interlocked.Exchange(ref _disposed, 1) == 0 ? ReleaseReferenceAsync() : default;

        internal async ValueTask ReleaseReferenceAsync()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;

            if (_scope is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (_scope is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
