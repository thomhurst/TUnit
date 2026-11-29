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

    /// <summary>Base classes and every implemented interface of <paramref name="type"/>, excluding itself.</summary>
    IEnumerable<TType> GetSupertypes(TType type);

    /// <summary>
    /// Whether a value of <paramref name="from"/> converts to <paramref name="to"/> without an explicit cast:
    /// identity, implicit numeric, implicit nullable, reference and boxing conversions.
    /// </summary>
    bool HasImplicitConversion(TType from, TType to);

    /// <summary>
    /// Whether a value whose type is <paramref name="from"/> may reach a parameter of <paramref name="to"/> through
    /// the run-time argument conversions (CastHelper): implicit conversions, conversions between scalars (numbers,
    /// enums, bool, char, decimal, string parsing), Nullable wrapping and user-defined operators. The generator
    /// only knows declared types, so it also accepts conversions a more specific run-time type could satisfy.
    /// </summary>
    bool MayConvertAtRunTime(TType from, TType to);
}
