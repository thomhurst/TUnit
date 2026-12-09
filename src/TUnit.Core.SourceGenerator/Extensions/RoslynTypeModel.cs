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

    public bool IsTestDataRowDefinition(ITypeSymbol definition)
        => definition is INamedTypeSymbol { Name: "TestDataRow", Arity: 1, ContainingNamespace: { Name: "Core", ContainingNamespace: { Name: "TUnit", ContainingNamespace.IsGlobalNamespace: true } } };

    public bool IsFuncDefinition(ITypeSymbol definition)
        => definition is INamedTypeSymbol { Name: "Func", Arity: 1, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

    // A type parameter is not known to be a reference until it is substituted; the row reader decides at run time.
    public bool IsReferenceType(ITypeSymbol type) => type.IsReferenceType && type is not ITypeParameterSymbol;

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
