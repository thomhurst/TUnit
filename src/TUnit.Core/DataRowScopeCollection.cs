using System.Runtime.CompilerServices;
using TUnit.Core.Discovery;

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

    internal ScopeOwner Register(object? scope)
    {
        var owner = new ScopeOwner(scope);
        lock (_lock)
            _owners.Add(owner);
        return owner;
    }

    // A failed or replaced injection can leave a parent reachable only for cleanup.
    // Release its reference before any dependency scope, whether an alias releases
    // that scope during normal tracking or completion drains the remaining scopes.
    internal void RegisterPropertyCleanup(IAsyncDisposable? cleanup, object instance, HashSet<object> children, bool isReceiver = false)
    {
        var owner = cleanup == null ? null : new ScopeOwner(cleanup) { CleanupTarget = instance };
        lock (_lock)
        {
            // Reuse a DI parent's existing row scopes. Never acquire a second disposal
            // reference or bring a foreign row's scope into this cleanup.
            _objects.TryGetValue(instance, out var existing);
            if (owner == null && existing == null && (!isReceiver || instance is not IDisposable and not IAsyncDisposable)) return;
            ScopeOwner[] parents = owner == null ? existing?.Where(scope => scope.ReleasesDirectly(instance)).ToArray() ?? [] : [owner];
            var dependencies = new HashSet<ScopeOwner>();
            if (owner != null) AddOwners(instance);
            foreach (var child in children) AddOwners(child);

            if (owner != null) _owners.Add(owner);
            dependencies.ExceptWith(parents);
            MoveBeforeDependencies(_owners);
            if (isReceiver)
            {
                // The tracker or an existing scope owns the receiver. Keep its assigned
                // graph alive until ordered completion without taking another reference.
                if (dependencies.Count != 0) (_deferredPropertyCleanup ??= []).UnionWith(dependencies);
                return;
            }
            foreach (var registered in _objects.Values) MoveBeforeDependencies(registered);
            if (existing == null) _objects.Add(instance, [owner!]);

            // A shared child's release list can already include another parent.
            // That parent is a sibling, not a dependency of this assignment.
            void AddOwners(object value)
            {
                if (!_objects.TryGetValue(value, out var owners)) return;
                foreach (var scope in owners)
                    if (scope.ReleasesDirectly(value)) dependencies.Add(scope);
            }

            void MoveBeforeDependencies(List<ScopeOwner> registered)
            {
                var before = registered.FindIndex(dependencies.Contains);
                if (before < 0) return;
                foreach (var parent in parents)
                {
                    var current = registered.IndexOf(parent);
                    if (current >= 0 && current < before) continue;
                    if (current >= 0) registered.RemoveAt(current);
                    registered.Insert(before++, parent);
                }
            }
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
        KeyValuePair<object, ScopeOwner[]>[] objects;
        lock (scopes._lock)
        {
            owners = scopes._owners.ToArray();
            deferred = scopes._deferredPropertyCleanup?.ToArray();
            objects = scopes._objects.Select(pair =>
                new KeyValuePair<object, ScopeOwner[]>(pair.Key, pair.Value.ToArray())).ToArray();
        }
        // Owners already registered these roots in the source; copying lookup entries must not
        // re-enter the tracker while holding the destination collection lock.
        lock (_lock)
        {
            _owners.AddRange(owners);
            if (deferred != null) (_deferredPropertyCleanup ??= []).UnionWith(deferred);
            foreach (var pair in objects)
            {
                if (!_objects.TryGetValue(pair.Key, out var registered))
                    _objects.Add(pair.Key, registered = []);
                foreach (var owner in pair.Value)
                    if (!registered.Contains(owner)) registered.Add(owner);
            }
        }
    }

    internal ValueTask<List<Exception>?> ReleaseAsync(object instance, List<Exception>? exceptions = null)
    {
        ScopeOwner[] owners;
        lock (_lock)
        {
            if (!_objects.TryGetValue(instance, out var registered) || _deferredPropertyCleanup != null && registered.Exists(_deferredPropertyCleanup.Contains))
                return new ValueTask<List<Exception>?>(exceptions);
            owners = registered.ToArray();
        }
        // A failed assignment can put a parent on a dependency's release list.
        // If either scope has other roots, releasing an alias would close them
        // early. Let direct releases or ordered row completion drain this chain.
        if (owners.Length > 1 && Array.Exists(owners, static owner => owner.HasMultipleRoots))
        {
            foreach (var owner in owners)
                if (!owner.ReleasesDirectly(instance)) return new ValueTask<List<Exception>?>(exceptions);
        }
        return DisposeAsync(owners, exceptions);
    }

    internal ValueTask<List<Exception>?> CompleteAsync(List<Exception>? exceptions = null)
    {
        ScopeOwner[] owners;
        lock (_lock)
            owners = _owners.ToArray();
        return DisposeAsync(owners, exceptions);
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
        internal object? CleanupTarget { get; init; }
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

        internal bool HasMultipleRoots
        {
            get { lock (_ownershipLock) return _roots.Count > 1; }
        }

        internal bool ReleasesDirectly(object instance)
        {
            if (CleanupTarget != null) return ReferenceEquals(instance, CleanupTarget);
            lock (_ownershipLock) return !OwnsCreatedObjects || _roots.Contains(instance);
        }

        // Remember previously exposed identities weakly: the container owns their lifetime.
        // A changed graph must not make this handle retain otherwise unreachable dependencies.
        internal void CaptureOwnership(IEnumerable<object?> injectedRoots)
        {
            object[] roots;
            lock (_ownershipLock) roots = _roots.ToArray();
            CaptureOwnership(roots, injectedRoots);
        }

        // A foreign row consumes only this graph; other roots may already be disposed.
        internal void CaptureOwnershipFor(object root, IEnumerable<object?> injectedRoots, bool retainPartialGraphOnError = false)
            => CaptureOwnership([root], injectedRoots, retainPartialGraphOnError);

        private void CaptureOwnership(object[] roots, IEnumerable<object?> injectedRoots, bool retainPartialGraphOnError = false)
        {
            if (!OwnsCreatedObjects || roots.Length == 0) return;
            // Discover outside the ownership lock: user getters can enter tracker code.
            // Publish after discovery (or best-effort failed-factory traversal), preserving concurrent exclusions.
            var injected = new HashSet<object>(Helpers.ReferenceEqualityComparer<object>.Instance);
            lock (_ownershipLock)
                CollectInjectedIdentities(injected);
            var owned = ObjectGraphDiscoverer.DiscoverOwnedObjects(roots, injectedRoots, injected, retainPartialGraphOnError);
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

        internal async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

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
