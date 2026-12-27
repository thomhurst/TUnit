using System.Runtime.CompilerServices;
using TUnit.Core.Tracking;

namespace TUnit.Core.PropertyInjection;

// A derived class can retire a virtual getter while keeping the annotated base
// setter. Each affected slot tracks its assignments without rooting the fixtures.
internal sealed class PropertyAssignment(Action<object, object?> setter)
{
    private readonly ConditionalWeakTable<object, StrongBox<object?>> _values = new();
    private static readonly ConditionalWeakTable<object, List<WeakReference<object>>> FailedAssignments = new();

    internal void Set(object instance, object? value)
    {
        var box = _values.GetValue(instance, static _ => new());
        lock (box)
        {
            setter(instance, value);
            Volatile.Write(ref box.Value, value);
        }
    }

    internal object? Get(object instance) => _values.TryGetValue(instance, out var box) ? Volatile.Read(ref box.Value) : null;

    internal static void Assign(Action<object, object?> setter, object instance, object? value, TestContextEvents events)
    {
        try
        {
            setter(instance, value);
        }
        catch when (setter.Target is PropertyAssignment && value is IDisposable or IAsyncDisposable)
        {
            RetainFailedAssignment(instance, value, events);
            throw;
        }
    }

    private static void RetainFailedAssignment(object instance, object value, TestContextEvents events)
    {
        // The retired getter cannot expose this dependency to normal tracking.
        // The row (or static session) still releases its reference on failure.
        if (!ObjectTracker.IsExternallyOwned(value))
            events.GetOrCreateDataRowScopes().Register(ObjectTracker.RetainForRowCleanup(value));

        var failed = FailedAssignments.GetValue(instance, static _ => new());
        lock (failed)
        {
            failed.RemoveAll(reference => !reference.TryGetTarget(out var existing) || ReferenceEquals(existing, value));
            failed.Add(new(value));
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
