using System.Collections.Immutable;
using System.ComponentModel;

namespace TUnit.Mocks;

/// <summary>
/// Per-closed-type cache of a generic method's type-argument array, so a generic-method dispatch does
/// not allocate a fresh array on every call. Generated code references
/// <c>TypeArguments.Of&lt;T&gt;.Value</c> for the common 1–4 type-argument cases; higher arities fall
/// back to a per-call <see cref="ImmutableArray{T}"/> literal. Each <c>Value</c> is shared and
/// immutable. In builds of this library for .NET 9 or later (the net10.0 and later package assets)
/// the type parameters allow ref structs, so a generic method whose type parameter has
/// <c>allows ref struct</c> can be dispatched too. Public for generated code access. Not intended
/// for direct use.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TypeArguments
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class Of<T>
#if NET9_0_OR_GREATER
        where T : allows ref struct
#endif
    {
        public static readonly ImmutableArray<Type> Value = ImmutableArray.Create(typeof(T));
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class Of<T1, T2>
#if NET9_0_OR_GREATER
        where T1 : allows ref struct
        where T2 : allows ref struct
#endif
    {
        public static readonly ImmutableArray<Type> Value = ImmutableArray.Create(typeof(T1), typeof(T2));
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class Of<T1, T2, T3>
#if NET9_0_OR_GREATER
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
#endif
    {
        public static readonly ImmutableArray<Type> Value = ImmutableArray.Create(typeof(T1), typeof(T2), typeof(T3));
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class Of<T1, T2, T3, T4>
#if NET9_0_OR_GREATER
        where T1 : allows ref struct
        where T2 : allows ref struct
        where T3 : allows ref struct
        where T4 : allows ref struct
#endif
    {
        public static readonly ImmutableArray<Type> Value = ImmutableArray.Create(typeof(T1), typeof(T2), typeof(T3), typeof(T4));
    }
}
