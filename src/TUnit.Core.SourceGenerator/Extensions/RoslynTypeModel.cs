using System.Collections.Generic;
using System.Linq;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using TUnit.Inference;

namespace TUnit.Analyzers.Extensions;

/// <summary>
/// Adapts Roslyn symbols for the shared inference algorithms (<see cref="GenericTypeUnifier"/>). Shared by the
/// generator and the analyzers (linked into the analyzer project); the engine's <c>ReflectionTypeModel</c> is the
/// run-time counterpart and must classify conversions the same way, so user-defined conversions are excluded.
/// </summary>
internal sealed class RoslynTypeModel(Compilation compilation) : ITypeModel<ITypeSymbol>
{
    public Compilation Compilation { get; } = compilation;

    public IEqualityComparer<ITypeSymbol> Comparer => SymbolEqualityComparer.Default;

    public bool IsTypeParameter(ITypeSymbol type) => type is ITypeParameterSymbol;

    public bool TryGetArray(ITypeSymbol type, [NotNullWhen(true)] out ITypeSymbol? element, out int rank)
    {
        if (type is IArrayTypeSymbol array)
        {
            element = array.ElementType;
            rank = array.Rank;
            return true;
        }

        element = null;
        rank = 0;
        return false;
    }

    public bool TryGetNullableUnderlying(ITypeSymbol type, [NotNullWhen(true)] out ITypeSymbol? underlying)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var argument] })
        {
            underlying = argument;
            return true;
        }

        underlying = null;
        return false;
    }

    public bool TryGetConstructed(ITypeSymbol type, [NotNullWhen(true)] out ITypeSymbol? definition, out IReadOnlyList<ITypeSymbol> typeArguments)
    {
        // IsGenericType is also true for a non-generic type nested in a generic one (Outer<int>.Inner).
        if (type is INamedTypeSymbol { IsGenericType: true } named)
        {
            var arguments = new List<ITypeSymbol>();
            AddTypeArguments(named, arguments);
            definition = named.OriginalDefinition;
            typeArguments = arguments;
            return true;
        }

        definition = null;
        typeArguments = [];
        return false;
    }

    public bool IsTupleDefinition(ITypeSymbol definition)
        => definition is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } named
           && named.Name is "ValueTuple" or "Tuple" && named.Arity > 0;

    public IEnumerable<ITypeSymbol> GetSupertypes(ITypeSymbol type)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            yield return baseType;
        }

        foreach (var @interface in type.AllInterfaces)
        {
            yield return @interface;
        }
    }

    public bool HasImplicitConversion(ITypeSymbol from, ITypeSymbol to)
    {
        if (SymbolEqualityComparer.Default.Equals(from, to))
        {
            return true;
        }

        // Tuple conversions are element-wise C# conversions; the run-time Type.IsAssignableFrom has no counterpart.
        if (from.IsTupleType && to.IsTupleType)
        {
            return false;
        }

        // The CLR also assigns arrays whose elements reduce to one type (int[] to uint[], an int-backed enum array),
        // which reflection's IsAssignableFrom reports.
        if (from is IArrayTypeSymbol fromArray && to is IArrayTypeSymbol toArray && fromArray.Rank == toArray.Rank
            && ReduceArrayElement(fromArray.ElementType) is { } reduced
            && SymbolEqualityComparer.Default.Equals(reduced, ReduceArrayElement(toArray.ElementType)))
        {
            return true;
        }

        var conversion = Compilation.ClassifyCommonConversion(from, to);
        return conversion is { Exists: true, IsImplicit: true, IsUserDefined: false };
    }

    /// <summary>
    /// Whether a value declared as <paramref name="from"/> may reach a parameter of <paramref name="to"/> through the
    /// run-time binder. Mirrors <c>CastHelper.MayCast</c>, which reflection mode and generated factories use, on
    /// symbols; a declared object, ValueType or interface may hold any run-time type, so it is accepted.
    /// </summary>
    public bool MayConvertAtRunTime(ITypeSymbol from, ITypeSymbol to)
    {
        if (HasImplicitConversion(from, to) || to.SpecialType == SpecialType.System_Object || to is ITypeParameterSymbol)
        {
            return true;
        }

        if (TryGetNullableUnderlying(to, out var underlyingTo))
        {
            return MayConvertAtRunTime(TryGetNullableUnderlying(from, out var underlyingFrom) ? underlyingFrom : from, underlyingTo);
        }

        if (from.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType || from.TypeKind is TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Dynamic)
        {
            return true;
        }

        var fromConvertible = IsConvertible(from);
        if (fromConvertible && (IsPrimitiveOrDecimal(to) || to.TypeKind == TypeKind.Enum))
        {
            return true;
        }

        if (to.TypeKind == TypeKind.Enum && from.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        // A single-element enumerable binds its first element.
        if (from.SpecialType != SpecialType.System_String && from is not IArrayTypeSymbol && IsEnumerable(from) && !IsEnumerable(to))
        {
            return true;
        }

        // A string parses into parsable targets; otherwise it may still reach a conversion operator below.
        if (from.SpecialType == SpecialType.System_String && IsParsableFromString(to))
        {
            return true;
        }

        if (to is IArrayTypeSymbol targetArray)
        {
            if (from is IArrayTypeSymbol sourceArray ? MayConvertAtRunTime(sourceArray.ElementType, targetArray.ElementType) : fromConvertible)
            {
                return true;
            }
        }

        // A value or reference tuple is rebuilt element by element for a tuple parameter of the same arity, as the
        // binder reconstructs it and CastHelper.MayCast checks it.
        if (GetTupleElementTypes(from) is { } fromElements && GetTupleElementTypes(to) is { } toElements)
        {
            return fromElements.Count == toElements.Count
                   && fromElements.Zip(toElements, MayConvertAtRunTime).All(static fits => fits);
        }

        var conversion = Compilation.ClassifyCommonConversion(from, to);
        return (conversion.Exists && (conversion.IsReference || conversion.IsUserDefined))
               || (fromConvertible && IsConvertible(to));
    }

    // A ValueTuple's or System.Tuple's type arguments (direct ones; TRest nesting compares structurally).
    private static IReadOnlyList<ITypeSymbol>? GetTupleElementTypes(ITypeSymbol type)
        => type is INamedTypeSymbol { IsGenericType: true, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } named
           && named.Name is "ValueTuple" or "Tuple"
            ? named.TypeArguments
            : null;

    private bool IsParsableFromString(ITypeSymbol type)
    {
        if (IsPrimitiveOrDecimal(type) || type.TypeKind == TypeKind.Enum || type.SpecialType == SpecialType.System_DateTime)
        {
            return true;
        }

        var name = type.ToDisplayString();
        if (name is "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid" or "System.Globalization.CultureInfo" or "System.Uri" or "System.Version")
        {
            return true;
        }

        // IParsable<TSelf> types parse; [TypeConverter] types convert outside Native AOT.
        return type.AllInterfaces.Any(i => i is { Name: "IParsable", TypeArguments: [var self] } && SymbolEqualityComparer.Default.Equals(self, type))
               || type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute");
    }

    private bool IsEnumerable(ITypeSymbol type)
        => type.SpecialType == SpecialType.System_Collections_IEnumerable
           || type.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable);

    private static bool IsConvertible(ITypeSymbol type)
        => type.TypeKind == TypeKind.Enum
           || type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_String or SpecialType.System_DateTime;

    private static bool IsPrimitiveOrDecimal(ITypeSymbol type)
        => type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double
               or SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

    // The element type the CLR compares when assigning arrays: enums reduce to their underlying type and unsigned
    // integers to the signed type of the same size. Null for types that only match themselves.
    private ITypeSymbol? ReduceArrayElement(ITypeSymbol element)
    {
        if (element is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
        {
            element = underlying;
        }

        var reduced = element.SpecialType switch
        {
            SpecialType.System_Byte or SpecialType.System_SByte => SpecialType.System_SByte,
            SpecialType.System_UInt16 or SpecialType.System_Int16 => SpecialType.System_Int16,
            SpecialType.System_UInt32 or SpecialType.System_Int32 => SpecialType.System_Int32,
            SpecialType.System_UInt64 or SpecialType.System_Int64 => SpecialType.System_Int64,
            SpecialType.System_UIntPtr or SpecialType.System_IntPtr => SpecialType.System_IntPtr,
            _ => SpecialType.None
        };
        return reduced == SpecialType.None ? null : Compilation.GetSpecialType(reduced);
    }

    // Containing types' arguments first, matching Type.GetGenericArguments for nested generic types.
    private static void AddTypeArguments(INamedTypeSymbol type, List<ITypeSymbol> arguments)
    {
        if (type.ContainingType is { } containingType)
        {
            AddTypeArguments(containingType, arguments);
        }

        arguments.AddRange(type.TypeArguments);
    }
}
