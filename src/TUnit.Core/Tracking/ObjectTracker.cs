using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using TUnit.Core.Helpers;

namespace TUnit.Core.Tracking;

/// <summary>
/// Pure reference counting object tracker for disposable objects.
/// Objects are disposed when their reference count reaches zero, regardless of sharing type.
/// Uses ReferenceEqualityComparer to track objects by identity, not value equality.
/// </summary>
/// <remarks>
/// The static <c>s_trackedObjects</c> dictionary is shared across all tests.
/// Each tracker owns its session references. Session cleanup releases only those references.
/// </remarks>
internal class ObjectTracker(TrackableObjectGraphProvider trackableObjectGraphProvider, Disposer disposer)
{
    // Use ReferenceEqualityComparer to prevent objects with custom Equals from sharing state
    private static readonly ConcurrentDictionary<object, Counter> s_trackedObjects =
        new(Helpers.ReferenceEqualityComparer<object>.Instance);

    // Each active context retains its own handles, including handles shared by cloned rows.
    // Removing one context cannot release another context's ownership.
    private readonly Dictionary<TestContext, DataRowScopeCollection.ScopeOwner[]> _externalOwners = [];

    private readonly Dictionary<object, int> _sessionReferences = new(Helpers.ReferenceEqualityComparer<object>.Instance);

    // Keeps session ownership and global counts atomic with retirement and shared-instance holds.
    private static readonly object s_sharedInstanceLock = new();

    // Collects errors from async disposal callbacks for post-session review
    private static readonly ConcurrentBag<Exception> s_asyncCallbackErrors = new();

    /// <summary>
    /// Gets any errors that occurred during async disposal callbacks.
    /// Check this at the end of a test session to surface hidden failures.
    /// </summary>
    public static IReadOnlyCollection<Exception> GetAsyncCallbackErrors() => s_asyncCallbackErrors.ToArray();

    /// <summary>
    /// Releases this session's remaining references without retiring objects held by other sessions.
    /// </summary>
    public async ValueTask<List<Exception>?> DisposeAndClearStaticTrackingAsync()
    {
        List<Exception>? exceptions = null;
        object[] objects;
        lock (s_sharedInstanceLock)
        {
            objects = _sessionReferences.Keys.ToArray();
        }

        foreach (var obj in objects)
        {
            try
            {
                while (HasSessionReference(obj))
                {
                    await UntrackObjectAsync(obj).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                (exceptions ??= []).Add(ex);
            }
        }

        lock (s_sharedInstanceLock) _externalOwners.Clear();
        s_asyncCallbackErrors.Clear();

        return exceptions;
    }

    private bool HasSessionReference(object obj)
    {
        lock (s_sharedInstanceLock) return _sessionReferences.ContainsKey(obj);
    }

    internal async ValueTask DisposeUnleasedTrackedObjectAsync(object obj)
    {
        lock (s_sharedInstanceLock)
        {
            // Static leases can outlive this session. Retiring a counter and acquiring a
            // lease must be atomic so a sweep cannot remove a newly protected counter.
            if (s_staticLeaseObjects.TryGetValue(obj, out var leases) && leases.Count > 0) return;
            // Counted consumers pin their owner via RetainWhileCounted until zero;
            // contexts also retain their own row handles until untracking finishes.
            // Thus a live ownership entry is backed by a deterministic strong link,
            // including across sessions, rather than depending on GC timing.
            if (!s_trackedObjects.TryGetValue(obj, out var counter) || counter.CurrentCount > 0
                || !RemoveCounter(obj, counter) || ExternalObjectOwnership.IsOwned(obj)) return;
        }
        await disposer.DisposeAsync(obj).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets an existing counter for the object or creates a new one.
    /// Centralizes the GetOrAdd pattern to ensure consistent counter creation.
    /// </summary>
    private static Counter GetOrCreateCounter(object obj) =>
        s_trackedObjects.GetOrAdd(obj, static _ => new Counter());

    internal static bool IsShared(object obj) =>
        s_trackedObjects.TryGetValue(obj, out var counter) && counter.CurrentCount > 1;

    /// <summary>
    /// Counts total tracked objects across all depth levels without allocating a new collection.
    /// </summary>
    private static int CountTrackedObjects(SortedList<int, HashSet<object>>? trackedObjects)
    {
        if (trackedObjects is null || trackedObjects.Count == 0)
        {
            return 0;
        }

        // Indexed access: SortedList's enumerator is a class, so foreach would allocate.
        var values = trackedObjects.Values;
        var count = 0;
        for (var i = 0; i < values.Count; i++)
        {
            count += values[i].Count;
        }

        return count;
    }

    /// <summary>
    /// Takes a snapshot of currently tracked objects before new discovery mutates the dictionary.
    /// Uses ReferenceEqualityComparer to match object identity semantics.
    /// </summary>
    private static HashSet<object>? SnapshotTrackedObjects(SortedList<int, HashSet<object>>? trackedObjects)
    {
        if (CountTrackedObjects(trackedObjects) == 0)
        {
            return null;
        }

        var snapshot = new HashSet<object>(Helpers.ReferenceEqualityComparer<object>.Instance);
        foreach (var kvp in trackedObjects!)
        {
            foreach (var obj in kvp.Value)
            {
                snapshot.Add(obj);
            }
        }

        return snapshot;
    }

    public void TrackObjects(TestContext testContext)
    {
        var owners = RetainExternalOwners(testContext);
        var alreadyTrackedSnapshot = SnapshotTrackedObjects(testContext.TrackedObjectsIfCreated);

        SortedList<int, HashSet<object>> trackableDict;
        try
        {
            foreach (var owner in owners)
                owner.CaptureOwnership(testContext.TestDetails?.TestClassInjectedPropertyArguments.Values ?? []);
            HashSet<object>? refreshed = null;
            void RefreshOwner(object? instance)
            {
                if (instance is null) return;
                var registeredOwners = ExternalObjectOwnership.FindOwners(instance);
                if (registeredOwners.Count > 0
                    && (refreshed ??= new(Helpers.ReferenceEqualityComparer<object>.Instance)).Add(instance))
                {
                    foreach (var owner in registeredOwners)
                    {
                        if (!owners.Contains(owner))
                            owner.CaptureOwnershipFor(instance, testContext.TestDetails?.TestClassInjectedPropertyArguments.Values ?? []);
                    }
                }
            }

            // Include non-disposable roots: they may expose disposable initializer dependencies.
            foreach (var root in testContext.TestDetails?.TestClassArguments ?? []) RefreshOwner(root);
            foreach (var root in testContext.TestDetails?.TestMethodArguments ?? []) RefreshOwner(root);
            foreach (var root in testContext.TestDetails?.TestClassInjectedPropertyArguments.Values ?? []) RefreshOwner(root);

            trackableDict = trackableObjectGraphProvider.GetTrackableObjects(testContext);
            // Also cover shared services discovered through another root.
            foreach (var bucket in trackableDict.Values)
            {
                foreach (var instance in bucket) RefreshOwner(instance);
            }
        }
        catch
        {
            // Discovery adds objects to the test's tracked set as it goes, but references are only
            // counted below, once it has finished. Drop what this call added, so that completing the
            // test does not release references it never took (which could dispose a shared instance
            // that another test still holds).
            RemoveObjectsNotIn(testContext.TrackedObjectsIfCreated, alreadyTrackedSnapshot);

            // The test's root objects already exist, so track and count them; otherwise nothing
            // disposes them, not even the session-end sweep (#7213). Only nested discovery is dropped.
            TrackRootObjects(testContext, alreadyTrackedSnapshot);
            throw;
        }
        if (trackableDict.Count == 0 && alreadyTrackedSnapshot is null)
        {
            return;
        }

        // No lock needed: TrackedObjects is per-TestContext and TrackObjects
        // is called from a single thread per test.
        foreach (var kvp in trackableDict)
        {
            foreach (var obj in kvp.Value)
            {
                if (alreadyTrackedSnapshot?.Contains(obj) != true)
                {
                    TrackObject(obj);
                }
            }
        }
    }

    private void TrackRootObjects(TestContext testContext, HashSet<object>? alreadyTrackedSnapshot)
    {
        SortedList<int, HashSet<object>> tracked;
        try
        {
            tracked = trackableObjectGraphProvider.GetTrackableRootObjects(testContext);
        }
        catch
        {
            // Best effort: never let this fallback replace the discovery exception the caller rethrows.
            // Nothing has been counted yet, so dropping what it added keeps the references balanced.
            RemoveObjectsNotIn(testContext.TrackedObjectsIfCreated, alreadyTrackedSnapshot);
            return;
        }

        if (tracked.TryGetValue(0, out var roots))
        {
            foreach (var obj in roots)
            {
                if (alreadyTrackedSnapshot?.Contains(obj) != true)
                {
                    TrackObject(obj);
                }
            }
        }
    }

    private static void RemoveObjectsNotIn(SortedList<int, HashSet<object>>? trackedObjects, HashSet<object>? keep)
    {
        if (trackedObjects is null)
        {
            return;
        }

        for (var i = trackedObjects.Count - 1; i >= 0; i--)
        {
            var bucket = trackedObjects.Values[i];
            if (keep is null)
            {
                bucket.Clear();
            }
            else
            {
                bucket.RemoveWhere(obj => !keep.Contains(obj));
            }

            if (bucket.Count == 0)
            {
                trackedObjects.RemoveAt(i);
            }
        }
    }

    public ValueTask<List<Exception>?> UntrackObjects(TestContext testContext)
    {
        var trackedObjects = testContext.TrackedObjectsIfCreated;
        var heldSharedInstances = testContext.HeldSharedInstancesIfCreated;

        if (CountTrackedObjects(trackedObjects) == 0 && heldSharedInstances is not { Count: > 0 })
        {
            ReleaseExternalOwners(testContext);
            return new ValueTask<List<Exception>?>((List<Exception>?)null);
        }

        return UntrackObjectsAsync(testContext, trackedObjects, heldSharedInstances);
    }

    private async ValueTask<List<Exception>?> UntrackObjectsAsync(TestContext testContext, SortedList<int, HashSet<object>>? trackedObjects, HashSet<object>? heldSharedInstances)
    {
        try
        {
            // SortedList keeps keys in ascending order; iterate in ascending order (shallowest depth first).
            // This ensures disposal happens in reverse order of initialization (which goes deepest first).
            // Dependents (shallow) are disposed before their dependencies (deep).
            List<Exception>? cleanupExceptions = null;

            if (trackedObjects is not null)
            {
                var values = trackedObjects.Values;

                for (var i = 0; i < values.Count; i++)
                {
                    cleanupExceptions = await UntrackBucketAsync(testContext, values[i], cleanupExceptions).ConfigureAwait(false);
                }
            }

            // Released last: the test's own objects may depend on the shared instances it fetched.
            if (heldSharedInstances is { Count: > 0 })
            {
                cleanupExceptions = await UntrackBucketAsync(testContext, heldSharedInstances, cleanupExceptions, sessionReference: false).ConfigureAwait(false);
            }

            return cleanupExceptions;
        }
        finally
        {
            ReleaseExternalOwners(testContext);
        }
    }

    private async ValueTask<List<Exception>?> UntrackBucketAsync(TestContext? testContext, HashSet<object> bucket, List<Exception>? cleanupExceptions, bool sessionReference = true)
    {
        List<Task>? disposalTasks = null;

        foreach (var obj in bucket)
        {
            if (testContext?.InternalEventsIfCreated?.DataRowScopes is { } scopes)
            {
                cleanupExceptions = await scopes.ReleaseAsync(obj, cleanupExceptions).ConfigureAwait(false);
            }

            try
            {
                var task = UntrackObject(obj, testContext, sessionReference);

                if (!task.IsCompletedSuccessfully)
                {
                    disposalTasks ??= [];
                    disposalTasks.Add(task.AsTask());
                }
            }
            catch (Exception e)
            {
                (cleanupExceptions ??= []).Add(e);
            }
        }

        if (disposalTasks is { Count: > 0 })
        {
            var whenAllTask = Task.WhenAll(disposalTasks);
            try
            {
                await whenAllTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (whenAllTask.IsCanceled)
            {
                (cleanupExceptions ??= []).Add(exception);
            }
            catch
            {
                (cleanupExceptions ??= []).AddRange(whenAllTask.Exception!.InnerExceptions);
            }
        }

        return cleanupExceptions;
    }

    // Lease state and counters share one lock: zero-count callbacks can acquire a lease
    // reentrantly, so a separate lease lock would invert the counter/lease lock order.
    private static readonly ConditionalWeakTable<object, StaticLease> s_staticLeaseObjects = new();

    private sealed class StaticLease
    {
        public int Count;
        public int OwnershipScans;
        public TaskCompletionSource<bool>? OwnershipPublished;
        public List<Func<ValueTask>>? OnReleased;
    }

    private static int s_activeOwnershipScans;

    internal sealed class ScopeSnapshotHold : IDisposable
    {
        private readonly HashSet<object> _candidates = new(Helpers.ReferenceEqualityComparer<object>.Instance);
        private bool _released;

        internal IEnumerable<object> Candidates => _candidates;

        // A later getter can release a dependency from a previously visited scope.
        internal void Protect(object value)
        {
            if (Discovery.ObjectGraphDiscoverer.IsSimpleValue(value.GetType()) || !_candidates.Add(value)) return;
            lock (s_sharedInstanceLock)
            {
                if (_candidates.Count == 1) s_activeOwnershipScans++;
                s_staticLeaseObjects.GetValue(value, static _ => new()).OwnershipScans++;
            }
        }

        public void Dispose()
        {
            List<TaskCompletionSource<bool>>? waiting = null;
            lock (s_sharedInstanceLock)
            {
                if (_released || _candidates.Count == 0) return;
                _released = true;
                s_activeOwnershipScans--;
                foreach (var item in _candidates)
                {
                    if (!s_staticLeaseObjects.TryGetValue(item, out var lease)) continue;
                    if (--lease.OwnershipScans != 0 || lease.OwnershipPublished == null) continue;
                    (waiting ??= []).Add(lease.OwnershipPublished);
                    lease.OwnershipPublished = null;
                }
            }

            if (waiting == null) return;
            foreach (var signal in waiting) signal.SetResult(true);
        }
    }

    internal bool TrackStaticLeaseObject(object obj, bool onlyIfTracked = false)
    {
        lock (s_sharedInstanceLock)
        {
            // Non-disposable dependencies can still pin a static scope. For disposables,
            // a lease alone can outlast the counter while DisposeAsync is in progress.
            if (onlyIfTracked && (ShouldSkipTracking(obj)
                ? !s_staticLeaseObjects.TryGetValue(obj, out var lease) || lease.Count == 0
                : !s_trackedObjects.TryGetValue(obj, out var counter) || counter.CurrentCount == 0)) return false;
            s_staticLeaseObjects.GetValue(obj, static _ => new()).Count++;
            // The final static-property owner releases this lease, which may outlive this session.
            TrackObject(obj, sessionReference: false);
            return true;
        }
    }

    internal async ValueTask ReleaseStaticLeaseObjectAsync(object obj, Func<ValueTask>? onFinalRelease = null)
    {
        List<Exception>? errors = null;
        try
        {
            // Keep sweep protection while asynchronous fixture teardown is in progress.
            await UntrackObject(obj, testContext: null, sessionReference: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }

        List<Func<ValueTask>>? callbacks = null;
        while (true)
        {
            Task pending;
            lock (s_sharedInstanceLock)
            {
                if (!s_staticLeaseObjects.TryGetValue(obj, out var lease) || lease.Count <= 0)
                    throw new InvalidOperationException("Static lease release has no matching acquisition.");

                // A scope can outlive the last disposable reference, or have none.
                // Let an overlapping walk publish its own leases before closing it.
                if (lease.Count == 1 && lease.OwnershipScans != 0)
                    pending = (lease.OwnershipPublished ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                else
                {
                    if (onFinalRelease is not null) (lease.OnReleased ??= []).Add(onFinalRelease);
                    if (--lease.Count == 0)
                    {
                        callbacks = lease.OnReleased;
                        lease.OnReleased = null;
                    }
                    break;
                }
            }
            await pending.ConfigureAwait(false);
        }

        if (callbacks is not null)
        {
            foreach (var callback in callbacks)
            {
                try { await callback().ConfigureAwait(false); }
                catch (Exception ex) { (errors ??= []).Add(ex); }
            }
        }
        if (errors is { Count: > 0 }) throw new AggregateException("Errors occurred while releasing a static fixture", errors);
    }

    /// <summary>
    /// Track static property objects (session-level)
    /// </summary>
    public void TrackStaticProperties()
    {
        // Incrementing them by 1 if they're static ensures they don't get disposed until the end of the session
        var objects = trackableObjectGraphProvider.GetStaticPropertyTrackableObjects();

        foreach (var obj in objects)
        {
            TrackObject(obj);
        }
    }

    private DataRowScopeCollection.ScopeOwner[] RetainExternalOwners(TestContext context)
    {
        var scopes = context.InternalEventsIfCreated?.DataRowScopes;
        if (scopes is null) return [];
        var owners = scopes.GetOwners();
        if (owners.Length > 0)
        {
            lock (s_sharedInstanceLock)
                _externalOwners[context] = owners;
        }
        return owners;
    }

    private void ReleaseExternalOwners(TestContext context)
    {
        lock (s_sharedInstanceLock) _externalOwners.Remove(context);
    }

    /// <summary>
    /// Tracks a single object for a test context.
    /// For backward compatibility - adds to existing tracked objects for the context.
    /// </summary>
    /// <param name="obj">The object to track</param>
    private void TrackObject(object? obj, bool sessionReference = true)
    {
        if (obj == null || ShouldSkipTracking(obj))
        {
            return;
        }

        lock (s_sharedInstanceLock)
        {
            if (sessionReference)
            {
                _sessionReferences.TryGetValue(obj, out var count);
                _sessionReferences[obj] = count + 1;
            }
            GetOrCreateCounter(obj).Increment();
        }
        ExternalObjectOwnership.FindOwner(obj)?.RetainWhileCounted(obj);
    }

    internal static void UpdateExternalOwnerPin(object instance, DataRowScopeCollection.ScopeOwner owner, bool release)
    {
        lock (s_sharedInstanceLock)
        {
            if (release) owner.RemoveCountedPin(instance);
            // A zero-count callback can itself acquire a new reference. Re-arm its pin
            // if that happened, as well as serializing against other threads' retirement.
            if (!release || (s_trackedObjects.TryGetValue(instance, out var counter) && counter.CurrentCount > 0))
                owner.RetainWhileCountedCore(instance);
        }
    }

    /// <summary>
    /// Decrements a single object's reference count, disposing it (and removing it from the
    /// static tracking dictionary) when the count reaches zero. Used by owners that hold their
    /// own +1 reference (e.g. static properties) so disposal stays consistent with ref counting
    /// instead of bypassing it — a direct dispose would leave a stale entry that the session-end
    /// sweep would dispose a second time.
    /// </summary>
    public ValueTask UntrackObjectAsync(object? obj) => UntrackObject(obj, testContext: null);

    // Failed factories never produce a TestContext to own these references. Keep them
    // outside session accounting and release them with their row, through the same global counts.
    internal static IAsyncDisposable RetainForRowCleanup(object obj)
    {
        lock (s_sharedInstanceLock)
        {
            GetOrCreateCounter(obj).Increment();
        }
        return new RowCleanupReference(obj, GlobalContext.Current.Disposer);
    }

    private sealed class RowCleanupReference(object obj, Disposer disposer) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _released, 1) == 0
            ? UntrackObjectCore(obj, null, false, null, disposer)
            : default;
    }

    private ValueTask UntrackObject(object? obj, TestContext? testContext, bool sessionReference = true)
        => UntrackObjectCore(obj, testContext, sessionReference, _sessionReferences, disposer);

    private static async ValueTask UntrackObjectCore(object? obj, TestContext? testContext,
        bool sessionReference, Dictionary<object, int>? sessionReferences, Disposer disposer)
    {
        // Every disposable is counted, including externally owned objects. Ownership changes only
        // who disposes it, so each test always releases exactly the reference it took.
        if (obj is not IDisposable and not IAsyncDisposable)
        {
            return;
        }

        DataRowScopeCollection.ScopeOwner? externalOwner;
        var shouldDispose = false;

        while (true)
        {
            Task pending;
            lock (s_sharedInstanceLock)
            {
                if (sessionReference)
                {
                    if (!sessionReferences!.TryGetValue(obj, out var ownedCount)) return;
                    if (ownedCount == 1) sessionReferences!.Remove(obj);
                    else sessionReferences![obj] = ownedCount - 1;
                    sessionReference = false;
                }
                if (!s_trackedObjects.TryGetValue(obj, out var counter)) return;

                // Keep the last reference with its caller until the fixture has revealed its
                // injected aliases. This preserves parent-first teardown and error attribution.
                if (s_activeOwnershipScans != 0 && counter.CurrentCount == 1
                    && s_staticLeaseObjects.TryGetValue(obj, out var lease) && lease.OwnershipScans != 0)
                {
                    pending = (lease.OwnershipPublished ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                }
                else
                {
                    // A count callback may release the last strong owner handle during Decrement.
                    // Read it after any wait and keep it through the disposal decision.
                    externalOwner = ExternalObjectOwnership.FindOwner(obj);
                    int count;
                    try { count = counter.Decrement(); }
                    catch { s_trackedObjects.TryRemove(obj, out _); throw; }

                    if (count < 0)
                    {
                        throw new InvalidOperationException("Reference count for object went below zero. This indicates a bug in the reference counting logic.");
                    }

                    // A zero-count subscriber may synchronously acquire another reference.
                    // Retire only if the counter is still empty after callbacks complete.
                    if (count == 0 && counter.CurrentCount == 0)
                    {
                        shouldDispose = TestDataContainer.IsCached(obj)
                            ? TryRetireSharedInstance(obj, counter)
                            : RemoveCounter(obj, counter);
                    }
                    break;
                }
            }
            await pending.ConfigureAwait(false);
        }

        if (shouldDispose && externalOwner is null && !ExternalObjectOwnership.IsOwned(obj))
        {
            await ObjectInitializer.WaitBeforeDisposalAsync(obj).ConfigureAwait(false);

#if NET
            if (TryGetSharedDisposeScope(obj, out var sharedType))
            {
                await DisposeWithSpanAsync(obj, testContext, sharedType, disposer).ConfigureAwait(false);
                return;
            }
#endif
            await disposer.DisposeAsync(obj).ConfigureAwait(false);
        }
        GC.KeepAlive(externalOwner);
    }

#if NET
    /// <summary>
    /// Whether disposing <paramref name="obj"/> should get a span: it is a disposable shared
    /// data-source object (its scope registered in <see cref="TraceScopeRegistry"/>) and the
    /// lifecycle source has a listener. Mirrors the <c>initialize</c> spans emitted by the engine.
    /// </summary>
    private static bool TryGetSharedDisposeScope(object obj, out SharedType sharedType)
    {
        sharedType = SharedType.None;

        if (obj is not (IAsyncDisposable or IDisposable)
            || !TUnitActivitySource.LifecycleSource.HasListeners()
            || TraceScopeRegistry.GetSharedType(obj) is not { } registered
            || registered == SharedType.None)
        {
            return false;
        }

        sharedType = registered;
        return true;
    }

    /// <summary>
    /// Disposes a shared object inside a <c>dispose &lt;Type&gt;</c> span, parented by the same rules as
    /// its <c>initialize</c> span, so the timeline shows fixture teardown cost next to its setup cost.
    /// </summary>
    private static Task DisposeWithSpanAsync(object obj, TestContext? testContext, SharedType sharedType, Disposer disposer)
    {
        KeyValuePair<string, object?>[] tags = testContext is null
            ? [new(TUnitActivitySource.TagTraceScope, TUnitActivitySource.GetScopeTag(sharedType))]
            :
            [
                new(TUnitActivitySource.TagTestClass, testContext.ClassContext.ClassType.FullName),
                new(TUnitActivitySource.TagTraceScope, TUnitActivitySource.GetScopeTag(sharedType))
            ];

        return TUnitActivitySource.RunWithSpanAsync(
            TUnitActivitySource.LifecycleSource,
            $"dispose {TUnitActivitySource.GetReadableTypeName(obj.GetType())}",
            TUnitActivitySource.GetSharedObjectParentContext(testContext, sharedType),
            tags,
            () => disposer.DisposeAsync(obj).AsTask());
    }
#endif

    /// <summary>
    /// Removes <paramref name="counter"/> from the tracking dictionary (preventing a memory leak),
    /// but only while it is still the object's counter. Returns whether it was removed. The caller
    /// disposes the object only then, so two callers that both saw the count reach zero (a shared
    /// instance held again by a running test in between) cannot both dispose it.
    /// </summary>
    private static bool RemoveCounter(object obj, Counter counter) =>
        ((ICollection<KeyValuePair<object, Counter>>) s_trackedObjects).Remove(new KeyValuePair<object, Counter>(obj, counter));

    /// <summary>
    /// Stops tracking a cached shared instance whose count has reached zero and evicts it from
    /// <see cref="TestDataContainer"/>, so later requests create a new instance instead of
    /// receiving this one after it is disposed (#7204). Returns false when a running test took a
    /// reference (<see cref="TryHoldForRunningTest"/>) after the count reached zero, or when that
    /// test has already retired it.
    /// </summary>
    private static bool TryRetireSharedInstance(object obj, Counter counter)
    {
        lock (s_sharedInstanceLock)
        {
            // Fails if a running test took a reference after the count reached zero, or if that
            // test has since released it and retired the instance itself.
            if (counter.CurrentCount != 0 || !RemoveCounter(obj, counter))
            {
                return false;
            }

            TestDataContainer.Evict(obj);
            return true;
        }
    }

    /// <summary>
    /// Makes a running test hold a reference to a shared instance that it fetched itself (through
    /// <see cref="SharedDataSources"/>) rather than receiving it from a data source. The reference
    /// is released, and the instance disposed if no other test holds it, when the test's tracked
    /// objects are untracked at the end of the test.
    /// </summary>
    /// <returns>
    /// False only when the instance has already been retired (disposed or about to be), in which
    /// case the caller must fetch the instance again; the cache then creates a new one.
    /// True otherwise, including when no test is running or the test already holds the instance.
    /// </returns>
    internal static bool TryHoldForRunningTest(TestContext testContext, object instance)
    {
        if (ShouldSkipTracking(instance) || !testContext.HoldsSharedReferences)
        {
            return true;
        }

        var heldSharedInstances = testContext.HeldSharedInstances;

        // Code inside a test can fetch shared instances concurrently; the lock also lets
        // TestContext.StopHoldingSharedReferences wait for any add in progress.
        lock (heldSharedInstances)
        {
            // The tracked objects no longer change once the test runs, so they can be read here.
            if (!testContext.HoldsSharedReferences
                || heldSharedInstances.Contains(instance)
                || Contains(testContext.TrackedObjectsIfCreated, instance))
            {
                return true;
            }

            lock (s_sharedInstanceLock)
            {
                if (!TestDataContainer.IsCached(instance))
                {
                    return false;
                }

                GetOrCreateCounter(instance).Increment();
            }

            // Kept out of the tracked objects, so the engine does not initialize it.
            heldSharedInstances.Add(instance);
            return true;
        }
    }

    // Set while tests built at run time (dynamic tests, variants, deferred expansions) are built and
    // registered, so the shared instances they fetch cannot be retired before registration counts them.
    private static readonly AsyncLocal<RegistrationHolds?> s_registrationHolds = new();

    // Lets cache fetches skip the AsyncLocal read when no registration is in progress.
    private static int s_activeRegistrationHolds;

    /// <summary>
    /// Shared instances fetched while tests that run alongside other tests are built and registered.
    /// Each holds one reference until its registration scope is disposed.
    /// </summary>
    internal sealed class RegistrationHolds
    {
        internal readonly HashSet<object> Instances = new(Helpers.ReferenceEqualityComparer<object>.Instance);

        internal bool Released;
    }

    /// <summary>
    /// Starts holding every cached shared instance fetched in the current async flow, until
    /// the returned scope is disposed. Use around building and registering tests while
    /// other tests run: otherwise the last running holder of an instance can end between the new test
    /// receiving it and registration counting it, and the new test would run with a disposed
    /// instance (#7263). Call from an async method, so the holds do not flow back to its caller, and
    /// dispose the scope with await using.
    /// </summary>
    internal RegistrationScope BeginRegistrationScope()
    {
        var holds = new RegistrationHolds();
        Interlocked.Increment(ref s_activeRegistrationHolds);
        s_registrationHolds.Value = holds;
        return new RegistrationScope(this, holds);
    }

    internal readonly struct RegistrationScope(ObjectTracker tracker, RegistrationHolds holds) : IAsyncDisposable
    {
        internal HashSet<object> Instances => holds.Instances;

        public ValueTask DisposeAsync() => tracker.ReleaseRegistrationHoldsAsync(holds);

        // Keep await using configuration on the value type: the IAsyncDisposable extension boxes it.
        public ConfiguredRegistrationScope ConfigureAwait(bool continueOnCapturedContext) =>
            new(this, continueOnCapturedContext);
    }

    internal readonly struct ConfiguredRegistrationScope(RegistrationScope scope, bool continueOnCapturedContext)
    {
        public ConfiguredValueTaskAwaitable DisposeAsync() =>
            scope.DisposeAsync().ConfigureAwait(continueOnCapturedContext);
    }

    /// <summary>
    /// Releases the references taken since <see cref="BeginRegistrationScope"/>. Registration has
    /// counted the references its tests keep by now, so this disposes only instances that no test holds.
    /// Disposal errors are logged by the <see cref="Disposer"/> and not rethrown: no test owns them.
    /// </summary>
    private async ValueTask ReleaseRegistrationHoldsAsync(RegistrationHolds holds)
    {
        // The async flow keeps the holds until the method that began them returns; Released makes
        // later fetches in that flow skip them.
        lock (holds.Instances)
        {
            if (holds.Released)
            {
                return;
            }

            holds.Released = true;
        }

        Interlocked.Decrement(ref s_activeRegistrationHolds);

        // No longer changes: TryHoldForRegistration checks Released under the same lock.
        if (holds.Instances.Count > 0)
        {
            await UntrackBucketAsync(testContext: null, holds.Instances, cleanupExceptions: null, sessionReference: false).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Holds a cached shared instance that was just fetched, when tests are being registered in this
    /// async flow (<see cref="BeginRegistrationScope"/>).
    /// </summary>
    /// <returns>
    /// False only when the instance has already been retired, in which case the caller must fetch it
    /// again; the cache then creates a new one. True otherwise.
    /// </returns>
    internal static bool TryHoldForRegistration(object instance)
    {
        if (Volatile.Read(ref s_activeRegistrationHolds) == 0
            || s_registrationHolds.Value is not { } holds
            || ShouldSkipTracking(instance))
        {
            return true;
        }

        // Building can fetch shared instances concurrently.
        lock (holds.Instances)
        {
            if (holds.Released || holds.Instances.Contains(instance))
            {
                return true;
            }

            lock (s_sharedInstanceLock)
            {
                if (!TestDataContainer.IsCached(instance))
                {
                    return false;
                }

                GetOrCreateCounter(instance).Increment();
            }

            holds.Instances.Add(instance);
            return true;
        }
    }

    private static bool Contains(SortedList<int, HashSet<object>>? trackedObjects, object obj)
    {
        if (trackedObjects is null)
        {
            return false;
        }

        var values = trackedObjects.Values;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i].Contains(obj))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines if an object should be skipped from tracking.
    /// </summary>
    private static bool ShouldSkipTracking(object? obj)
    {
        return obj is not IDisposable and not IAsyncDisposable;
    }

    internal static bool IsExternallyOwned(object obj) => ExternalObjectOwnership.IsOwned(obj);

    /// <summary>
    /// Registers a callback to be invoked when the object is disposed (ref count reaches 0).
    /// If the object is already disposed (or was never tracked), the callback is invoked immediately.
    /// The callback is guaranteed to be invoked exactly once (idempotent).
    /// </summary>
    /// <param name="o">The object to monitor for disposal. If null or not disposable, the method returns without action.</param>
    /// <param name="action">The callback to invoke on disposal. Must not be null.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="action"/> is null.</exception>
    public static void OnDisposed(object? o, Action action)
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(action);
#else
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }
#endif

        RegisterDisposalCallback(o, action, static a => a());
    }

    /// <summary>
    /// Registers an async callback to be invoked when the object is disposed (ref count reaches 0).
    /// If the object is already disposed (or was never tracked), the callback is invoked immediately.
    /// The callback is guaranteed to be invoked exactly once (idempotent).
    /// </summary>
    /// <param name="o">The object to monitor for disposal. If null or not disposable, the method returns without action.</param>
    /// <param name="asyncAction">The async callback to invoke on disposal. Must not be null.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="asyncAction"/> is null.</exception>
    public static void OnDisposedAsync(object? o, Func<Task> asyncAction)
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(asyncAction);
#else
        if (asyncAction == null)
        {
            throw new ArgumentNullException(nameof(asyncAction));
        }
#endif

        // Wrap async action in fire-and-forget with exception collection
        RegisterDisposalCallback(o, asyncAction, static a => _ = SafeExecuteAsync(a));
    }

    /// <summary>
    /// Core implementation for registering disposal callbacks.
    /// Extracts common logic from OnDisposed and OnDisposedAsync (DRY principle).
    /// </summary>
    /// <typeparam name="TAction">The type of action (Action or Func&lt;Task&gt;).</typeparam>
    /// <param name="o">The object to monitor for disposal.</param>
    /// <param name="action">The callback action.</param>
    /// <param name="invoker">How to invoke the action (sync vs async wrapper).</param>
    private static void RegisterDisposalCallback<TAction>(
        object? o,
        TAction action,
        Action<TAction> invoker)
        where TAction : Delegate
    {
        if (o is not IDisposable and not IAsyncDisposable)
        {
            return;
        }

        // Only register callback if the object is actually being tracked.
        // If not tracked, invoke callback immediately (object is effectively "disposed").
        // This prevents creating spurious counters for untracked objects.
        if (!s_trackedObjects.TryGetValue(o, out var counter))
        {
            // Object not tracked - invoke callback immediately
            invoker(action);
            return;
        }

        // Use flag to ensure callback only fires once (idempotent)
        var invoked = 0;
        EventHandler<int>? handler = null;

        handler = (sender, count) =>
        {
            if (count == 0 && Interlocked.Exchange(ref invoked, 1) == 0)
            {
                // Remove handler to prevent memory leaks
                if (sender is Counter c && handler != null)
                {
                    c.OnCountChanged -= handler;
                }

                invoker(action);
            }
        };

        counter.OnCountChanged += handler;

        // Check if already disposed (count is 0) - invoke immediately if so
        // This prevents lost callbacks when registering after disposal
        // Idempotent check ensures this doesn't double-fire if event already triggered
        if (counter.CurrentCount == 0 && Interlocked.Exchange(ref invoked, 1) == 0)
        {
            counter.OnCountChanged -= handler;
            invoker(action);
        }
    }

    /// <summary>
    /// Executes an async action safely, catching and collecting exceptions
    /// for post-session review instead of silently swallowing them.
    /// </summary>
    private static async Task SafeExecuteAsync(Func<Task> asyncAction)
    {
        try
        {
            await asyncAction().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Collect error for post-session review instead of silently swallowing
            s_asyncCallbackErrors.Add(ex);

#if DEBUG
            System.Diagnostics.Debug.WriteLine($"[ObjectTracker] Exception in OnDisposedAsync callback: {ex.Message}");
#endif
        }
    }
}
