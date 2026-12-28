using System.Runtime.CompilerServices;

namespace TUnit.Core.PropertyInjection;

// A derived class can retire a virtual getter while keeping the annotated base
// setter. Each affected slot tracks its assignments without rooting the fixtures.
internal sealed class PropertyAssignment(Action<object, object?> setter)
{
    private readonly ConditionalWeakTable<object, StrongBox<object?>> _values = new();

    internal void Set(object instance, object? value)
    {
        setter(instance, value);
        _values.GetValue(instance, static _ => new()).Value = value;
    }

    internal object? Get(object instance) => _values.TryGetValue(instance, out var box) ? box.Value : null;

    // A throwing setter may already have exposed its argument through an alias.
    // Only the ownership walk can use that attempt in place of a retired getter.
    internal static Func<object, object?> ForOwnership(Func<object, object?> getter, object value)
        => getter.Target is PropertyAssignment ? _ => value : getter;
}
