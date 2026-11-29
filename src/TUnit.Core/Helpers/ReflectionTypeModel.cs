using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using TUnit.Inference;

namespace TUnit.Core.Helpers;

/// <summary>
/// Adapts <see cref="Type"/> for the shared inference algorithms (<see cref="GenericTypeUnifier"/>). The generator
/// and analyzers use <c>RoslynTypeModel</c>; both must classify conversions the same way, so user-defined
/// conversion operators are deliberately not implicit conversions here either.
/// </summary>
internal sealed class ReflectionTypeModel : ITypeModel<Type>
{
    internal static readonly ReflectionTypeModel Instance = new();

    private static readonly ConcurrentDictionary<Type, Type[]> InterfaceCache = new();

    private ReflectionTypeModel()
    {
    }

    public IEqualityComparer<Type> Comparer => EqualityComparer<Type>.Default;

    public bool IsTypeParameter(Type type) => type.IsGenericParameter;

    public bool TryGetArray(Type type, [NotNullWhen(true)] out Type? element, out int rank)
    {
        if (type.IsArray)
        {
            element = type.GetElementType()!;
            rank = type.GetArrayRank();
            return true;
        }

        element = null;
        rank = 0;
        return false;
    }

    public bool TryGetNullableUnderlying(Type type, [NotNullWhen(true)] out Type? underlying)
    {
        underlying = Nullable.GetUnderlyingType(type);
        return underlying is not null;
    }

    public bool TryGetConstructed(Type type, [NotNullWhen(true)] out Type? definition, out IReadOnlyList<Type> typeArguments)
    {
        // An open definition's own parameters are type parameters, not arguments: typeof(List<>) is not List<T>
        // closed over T as far as structural matching is concerned, but its arguments are its parameters, so it
        // still unifies with itself.
        if (type is { IsGenericType: true } && !type.IsGenericParameter)
        {
            definition = type.GetGenericTypeDefinition();
            typeArguments = type.GetGenericArguments();
            return true;
        }

        definition = null;
        typeArguments = [];
        return false;
    }

    public bool IsTupleDefinition(Type definition)
        => definition.Namespace == "System"
           && (definition.Name.StartsWith("ValueTuple`", StringComparison.Ordinal) || definition.Name.StartsWith("Tuple`", StringComparison.Ordinal));

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Interfaces of a test data value's runtime type are preserved with the value; inference only matches the ones that survive.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "As above.")]
    public IEnumerable<Type> GetSupertypes(Type type)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            yield return baseType;
        }

        foreach (var @interface in InterfaceCache.GetOrAdd(type, static t => t.GetInterfaces()))
        {
            yield return @interface;
        }
    }

    public bool HasImplicitConversion(Type from, Type to)
    {
        if (from == to)
        {
            return true;
        }

        // Nullable<T> accepts T and every type implicitly convertible to T.
        if (Nullable.GetUnderlyingType(to) is { } underlyingTo)
        {
            return HasImplicitConversion(Nullable.GetUnderlyingType(from) ?? from, underlyingTo);
        }

        if (IsImplicitNumeric(from, to))
        {
            return true;
        }

        // Reference and boxing conversions. Open generic parameters never convert.
        return !from.ContainsGenericParameters && !to.ContainsGenericParameters && to.IsAssignableFrom(from);
    }

    public bool MayConvertAtRunTime(Type from, Type to)
    {
        if (HasImplicitConversion(from, to) || to == typeof(object))
        {
            return true;
        }

        if (Nullable.GetUnderlyingType(to) is { } underlyingTo)
        {
            return MayConvertAtRunTime(Nullable.GetUnderlyingType(from) ?? from, underlyingTo);
        }

        // Strings parse into any type the binder knows a Parse method for; scalars convert through IConvertible.
        if (from == typeof(string) || (IsScalar(from) && IsScalar(to)))
        {
            return true;
        }

        // The binder's own operator discovery (disabled in Native AOT, as the binder's operator path is).
        return CastHelper.HasReflectionConversion(from, to);
    }

    private static bool IsScalar(Type type)
        => type.IsPrimitive || type.IsEnum || type == typeof(decimal) || type == typeof(string);

    // C# implicit numeric conversions (ECMA-334 §10.2.3).
    private static bool IsImplicitNumeric(Type from, Type to)
    {
        var target = Type.GetTypeCode(to);
        if (to == typeof(nint) || to == typeof(nuint))
        {
            target = TypeCode.Empty;
        }

        if (from == typeof(nint))
        {
            return target is TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
        }

        if (from == typeof(nuint))
        {
            return target is TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
        }

        if (from.IsEnum || to.IsEnum)
        {
            return false;
        }

        var source = Type.GetTypeCode(from);
        if (to == typeof(nint))
        {
            return source is TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.Char;
        }

        if (to == typeof(nuint))
        {
            return source is TypeCode.Byte or TypeCode.UInt16 or TypeCode.UInt32 or TypeCode.Char;
        }

        return source switch
        {
            TypeCode.SByte => target is TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
            TypeCode.Byte => target is TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
            TypeCode.Int16 => target is TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
            TypeCode.UInt16 or TypeCode.Char => target is TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal
                || (source == TypeCode.Char && target == TypeCode.UInt16),
            TypeCode.Int32 => target is TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
            TypeCode.UInt32 => target is TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
            TypeCode.Int64 or TypeCode.UInt64 => target is TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
            TypeCode.Single => target == TypeCode.Double,
            _ => false,
        };
    }
}
