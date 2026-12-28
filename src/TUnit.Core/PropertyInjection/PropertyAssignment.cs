using System.Runtime.CompilerServices;
using TUnit.Core.Discovery;
using TUnit.Core.Tracking;

namespace TUnit.Core.PropertyInjection;

// A derived class can retire a virtual getter while keeping the annotated base
// setter. Each affected slot tracks its assignments without rooting the fixtures.
internal sealed class PropertyAssignment(Action<object, object?> setter)
{
    private sealed class Slot
    {
        internal object? Value;
        internal WeakReference<TestContextEvents>? Row;
    }

    private readonly ConditionalWeakTable<object, Slot> _values = new();
    private static readonly ConditionalWeakTable<object, List<WeakReference<object>>> FailedAssignments = new();

    internal void Set(object instance, object? value) => Set(instance, value, null);

    private (object? Assigned, object? Previous) Set(object instance, object? value, TestContextEvents? events, bool skipIfSetByAnotherRow = false)
    {
        var box = _values.GetValue(instance, static _ => new());
        lock (box)
        {
            // A different row may have published a value during asynchronous resolution.
            // Repeat the injector's null check while holding the slot lock.
            var sameRow = events != null && box.Row?.TryGetTarget(out var row) == true && ReferenceEquals(row, events);
            if (skipIfSetByAnotherRow && !sameRow && box.Value != null) return (box.Value, null);

            setter(instance, value);
            var previous = sameRow ? box.Value : null;
            box.Row = events == null ? null : new(events);
            Volatile.Write(ref box.Value, value);
            return (value, ReferenceEquals(previous, value) ? null : previous);
        }
    }

    internal object? Get(object instance) => _values.TryGetValue(instance, out var box) ? Volatile.Read(ref box.Value) : null;

    internal static object? Assign(Action<object, object?> setter, object instance, object? value, TestContextEvents events, bool skipIfSetByAnotherRow = false)
    {
        if (setter.Target is not PropertyAssignment slot)
        {
            setter(instance, value);
            return value;
        }

        object? assigned, previous;
        try
        {
            (assigned, previous) = slot.Set(instance, value, events, skipIfSetByAnotherRow);
        }
        catch when (value != null)
        {
            RetainForCleanup(instance, value, events);
            throw;
        }
        if (previous != null) RetainForCleanup(instance, previous, events);
        if (value != null && !ReferenceEquals(assigned, value)) RetainGraph(value, events);
        return assigned;
    }

    private static void RetainForCleanup(object instance, object value, TestContextEvents events)
    {
        var failed = FailedAssignments.GetValue(instance, static _ => new());
        lock (failed)
        {
            failed.RemoveAll(reference => !reference.TryGetTarget(out var existing) || ReferenceEquals(existing, value));
            failed.Add(new(value));
        }
        RetainGraph(value, events, instance);
    }

    private static void RetainGraph(object value, TestContextEvents events, object? receiver = null)
    {
        // The retired getter no longer exposes this graph to normal tracking.
        // Keep the original setup error even if a nested getter also fails.
        var graph = ObjectGraphDiscoverer.DiscoverPropertyCleanup([value]);
        for (var i = graph.Count - 1; i >= 0; i--)
        {
            var item = graph[i].Value;
            foreach (var owner in ExternalObjectOwnership.FindOwners(item))
                owner.CaptureOwnershipFor(item, [], retainPartialGraphOnError: true);
        }

        // Register children first so the row can release each parent before its dependencies.
        foreach (var (item, dependencies) in graph)
        {
            if (ObjectTracker.IsExternallyOwned(item))
                events.DataRowScopes?.RegisterPropertyCleanup(null, item, dependencies);
            else if (item is IDisposable or IAsyncDisposable)
                events.GetOrCreateDataRowScopes().RegisterPropertyCleanup(ObjectTracker.RetainForRowCleanup(item), item, dependencies);
        }

        // A setter may have stored the value before throwing. Its receiver can be
        // untracked later than an argument alias of any dependency in this graph.
        if (receiver != null && events.DataRowScopes is { } scopes)
        {
            var affected = graph[graph.Count - 1].Dependencies;
            affected.Add(value);
            scopes.RegisterPropertyCleanup(null, receiver, affected, isReceiver: true);
        }
    }

    // A scope owning the parent must not claim an injected child via an alias.
    // Only the row cleanup reference needs to keep the child alive.
    internal static void IncludeFailedAssignments(object instance, HashSet<object> injected)
    {
        if (!FailedAssignments.TryGetValue(instance, out var failed)) return;
        lock (failed)
        {
            foreach (var reference in failed)
                if (reference.TryGetTarget(out var value)) injected.Add(value);
        }
    }

    // A throwing setter may already have exposed its argument through an alias.
    // Only the ownership walk can use that attempt in place of a retired getter.
    internal static Func<object, object?> ForOwnership(Func<object, object?> getter, object value)
        => getter.Target is PropertyAssignment ? _ => value : getter;
}
