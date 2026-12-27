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

    private object? Set(object instance, object? value, TestContextEvents? events)
    {
        var box = _values.GetValue(instance, static _ => new());
        lock (box)
        {
            setter(instance, value);
            // Aliased arguments can resolve two transients before either setter
            // runs. Only recover a previous assignment made by this same row.
            var previous = events != null && box.Row?.TryGetTarget(out var row) == true && ReferenceEquals(row, events) ? box.Value : null;
            box.Row = events == null ? null : new(events);
            Volatile.Write(ref box.Value, value);
            return ReferenceEquals(previous, value) ? null : previous;
        }
    }

    internal object? Get(object instance) => _values.TryGetValue(instance, out var box) ? Volatile.Read(ref box.Value) : null;

    internal static void Assign(Action<object, object?> setter, object instance, object? value, TestContextEvents events)
    {
        if (setter.Target is not PropertyAssignment slot)
        {
            setter(instance, value);
            return;
        }

        object? previous;
        try
        {
            previous = slot.Set(instance, value, events);
        }
        catch when (value != null)
        {
            RetainForCleanup(instance, value, events);
            throw;
        }
        if (previous != null) RetainForCleanup(instance, previous, events);
    }

    private static void RetainForCleanup(object instance, object value, TestContextEvents events)
    {
        var failed = FailedAssignments.GetValue(instance, static _ => new());
        lock (failed)
        {
            failed.RemoveAll(reference => !reference.TryGetTarget(out var existing) || ReferenceEquals(existing, value));
            failed.Add(new(value));
        }

        // The retired getter no longer exposes this graph to normal tracking.
        // Keep the original setup error even if a nested getter also fails.
        var graph = new ObjectGraphDiscoverer().DiscoverTrackableObjectGraph(value, default, retainPartialGraphOnError: true);
        var seen = new HashSet<object>(Helpers.ReferenceEqualityComparer<object>.Instance);
        for (var i = 0; i < graph.Count; i++)
        foreach (var item in graph.Values[i])
        {
            if (!seen.Add(item)) continue;
            foreach (var owner in ExternalObjectOwnership.FindOwners(item))
                owner.CaptureOwnershipFor(item, [], retainPartialGraphOnError: true);
        }

        // A shallow alias can precede its parent. Register each identity only at its
        // deepest occurrence so the parent can order cleanup before that dependency.
        for (var level = graph.Count - 1; level >= 0; level--)
        foreach (var item in graph.Values[level])
        {
            if (!seen.Remove(item) || item is not IDisposable and not IAsyncDisposable) continue;
            if (ObjectTracker.IsExternallyOwned(item))
                events.DataRowScopes?.RegisterPropertyCleanup(null, item, graph, level);
            else
                events.GetOrCreateDataRowScopes().RegisterPropertyCleanup(ObjectTracker.RetainForRowCleanup(item), item, graph, level);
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
