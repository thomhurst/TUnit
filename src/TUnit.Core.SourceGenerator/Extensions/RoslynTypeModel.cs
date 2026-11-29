using System.Collections.Generic;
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

        var conversion = Compilation.ClassifyCommonConversion(from, to);
        return conversion is { Exists: true, IsImplicit: true, IsUserDefined: false };
    }

    public bool MayConvertAtRunTime(ITypeSymbol from, ITypeSymbol to)
    {
        if (HasImplicitConversion(from, to) || to.SpecialType == SpecialType.System_Object)
        {
            return true;
        }

        if (TryGetNullableUnderlying(to, out var underlyingTo))
        {
            return MayConvertAtRunTime(TryGetNullableUnderlying(from, out var underlyingFrom) ? underlyingFrom : from, underlyingTo);
        }

        if (from.SpecialType == SpecialType.System_String || (IsScalar(from) && IsScalar(to)))
        {
            return true;
        }

        // Explicit reference conversions (a declared object or interface value whose run-time type may fit) and
        // user-defined operators; tuple conversions have no run-time counterpart.
        if (from.IsTupleType && to.IsTupleType)
        {
            return false;
        }

        // A declared object, ValueType or interface value may hold any run-time type, including one that unboxes to
        // the parameter type.
        if (from.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType || from.TypeKind == TypeKind.Interface)
        {
            return true;
        }

        var conversion = Compilation.ClassifyCommonConversion(from, to);
        return conversion.Exists && (conversion.IsReference || conversion.IsUserDefined);
    }

    private static bool IsScalar(ITypeSymbol type)
        => type.TypeKind == TypeKind.Enum
           || type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_String
               or SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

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
