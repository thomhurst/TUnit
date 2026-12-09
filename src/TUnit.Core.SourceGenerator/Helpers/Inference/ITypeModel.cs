using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace TUnit.Inference;

// Linked into the engine, the analyzers and every generator variant. Keep it independent of Roslyn
// and reflection: the generator and analyzers adapt ITypeSymbol, the engine adapts System.Type.
// The shared inference algorithms see types only through this interface.
internal interface ITypeModel<TType> where TType : class
{
    IEqualityComparer<TType> Comparer { get; }

    bool IsTypeParameter(TType type);

    bool TryGetArray(TType type, [NotNullWhen(true)] out TType? element, out int rank);

    /// <summary>The T of a <c>Nullable&lt;T&gt;</c>; false for every other type.</summary>
    bool TryGetNullableUnderlying(TType type, [NotNullWhen(true)] out TType? underlying);

    /// <summary>
    /// The open definition and type arguments of a constructed generic type. The arguments include
    /// those of containing types first, in the order reflection reports them (Outer&lt;T&gt;.Inner&lt;U&gt; gives T, U).
    /// </summary>
    bool TryGetConstructed(TType type, [NotNullWhen(true)] out TType? definition, out IReadOnlyList<TType> typeArguments);

    /// <summary>Whether <paramref name="definition"/> is a value or reference tuple definition (ValueTuple`N, Tuple`N).</summary>
    bool IsTupleDefinition(TType definition);

    /// <summary>Whether <paramref name="definition"/> is TUnit.Core's <c>TestDataRow&lt;T&gt;</c>, which the row reader unwraps.</summary>
    bool IsTestDataRowDefinition(TType definition);

    /// <summary>Whether <paramref name="definition"/> is <c>System.Func&lt;TResult&gt;</c>, which the row reader invokes.</summary>
    bool IsFuncDefinition(TType definition);

    /// <summary>Whether values of <paramref name="type"/> are references, so that an array of them is an <c>object[]</c>.</summary>
    bool IsReferenceType(TType type);

    /// <summary>Base classes and every implemented interface of <paramref name="type"/>, excluding itself.</summary>
    IEnumerable<TType> GetSupertypes(TType type);

    /// <summary>
    /// Whether a value of <paramref name="from"/> converts to <paramref name="to"/> without an explicit cast:
    /// identity, implicit numeric, implicit nullable, reference and boxing conversions.
    /// </summary>
    bool HasImplicitConversion(TType from, TType to);
}
