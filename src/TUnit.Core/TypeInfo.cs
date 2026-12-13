namespace TUnit.Core;

/// <summary>
/// Represents type information that can be encoded in source-generated code.
/// Used to bridge compile-time type knowledge and runtime type resolution,
/// particularly for generic type parameters.
/// </summary>
public abstract record TypeInfo;

/// <summary>
/// Represents a concrete type that can be referenced via typeof() at compile-time.
/// This is the most common case - used for all non-generic and closed generic types.
/// </summary>
/// <param name="Type">The actual Type object. Never null.</param>
public sealed record ConcreteType(Type Type) : TypeInfo
{
    public override string ToString() => Type.Name;
}

/// <summary>
/// Represents a generic type parameter (e.g., T, TKey, TValue) that cannot be
/// a concrete Type at source generation time. These are resolved at runtime
/// when the actual type arguments are known.
/// </summary>
/// <param name="Position">
/// The 0-based position of the generic parameter.
/// For MyClass&lt;T, U&gt;, T has position 0, U has position 1.
/// </param>
/// <param name="IsMethodParameter">
/// True if this is a method generic parameter (e.g., void Method&lt;T&gt;()),
/// false if it's a type generic parameter (e.g., class Foo&lt;T&gt;).
/// </param>
/// <param name="Name">
/// The name of the generic parameter (e.g., "T", "TKey").
/// Used for debugging and error messages. Optional.
/// </param>
public sealed record GenericParameter(
    int Position,
    bool IsMethodParameter,
    string? Name = null
) : TypeInfo
{
    public override string ToString() => Name ?? $"T{Position}";
}

/// <summary>
/// Represents a constructed generic type where some type arguments may be
/// generic parameters (e.g., List&lt;T&gt;, Dictionary&lt;string, T&gt;).
/// </summary>
/// <param name="GenericDefinition">
/// The generic type definition (e.g., typeof(List&lt;&gt;), typeof(Dictionary&lt;,&gt;)).
/// Must be a generic type definition (Type.IsGenericTypeDefinition == true).
/// </param>
/// <param name="TypeArguments">
/// The type arguments. Can be a mix of ConcreteType and GenericParameter instances.
/// For List&lt;T&gt;, this would be [new GenericParameter(0, false, "T")].
/// For Dictionary&lt;string, T&gt;, this would be [new ConcreteType(typeof(string)), new GenericParameter(0, false, "T")].
/// </param>
public sealed record ConstructedGeneric(
    Type GenericDefinition,
    TypeInfo[] TypeArguments
) : TypeInfo
{
    public override string ToString()
    {
        var name = GenericDefinition.Name;
        var backtickIndex = name.IndexOf('`');
        if (backtickIndex > 0)
        {
            name = name.Substring(0, backtickIndex);
        }
        return $"{name}<{string.Join(", ", TypeArguments.Select(t => t.ToString()))}>";
    }
}

/// <summary>
/// Represents an array whose element type can contain generic parameters (e.g., T[], T[,], T[][], or the
/// T[] in List&lt;T[]&gt;). Arrays of concrete element types are described by <see cref="ConcreteType"/>.
/// </summary>
/// <param name="ElementType">The recursive element type shape.</param>
/// <param name="Rank">The array rank.</param>
public sealed record ArrayType(TypeInfo ElementType, int Rank = 1) : TypeInfo
{
    private readonly bool _isRankOneMultiDimensional;

    /// <summary>
    /// Whether this is a single-dimensional, zero-based array (T[]), which the runtime calls an SZ array.
    /// True by default for rank one. Set it to false only for a rank-one multidimensional array (T[*]),
    /// which C# cannot declare but metadata can. Always false for a rank greater than one.
    /// </summary>
    public bool IsVector
    {
        get => Rank == 1 && !_isRankOneMultiDimensional;
        init => _isRankOneMultiDimensional = !value && Rank == 1;
    }

    public override string ToString()
        => $"{ElementType}[{(Rank == 1 ? (IsVector ? string.Empty : "*") : new string(',', Rank - 1))}]";
}

/// <summary>
/// Describes a runtime <see cref="Type"/> as the source generator describes the corresponding type symbol, so
/// reflection and generated metadata agree: concrete (closed) types become <see cref="ConcreteType"/>, while types
/// that contain generic parameters keep their structure as <see cref="GenericParameter"/>,
/// <see cref="ArrayType"/> and <see cref="ConstructedGeneric"/>. Closes no generic types, so it is safe under Native AOT.
/// </summary>
internal static class TypeInfoDescriber
{
    public static TypeInfo Describe(Type type) => Describe(type, substitutions: null);

    /// <summary>
    /// Describes <paramref name="type"/>, replacing each generic type parameter with the description at its
    /// position in <paramref name="substitutions"/> when given. Method generic parameters are not substituted.
    /// </summary>
    public static TypeInfo Describe(Type type, TypeInfo[]? substitutions)
    {
        if (!type.ContainsGenericParameters)
        {
            return new ConcreteType(type);
        }

        if (type.IsGenericParameter)
        {
            var isMethodParameter = type.DeclaringMethod is not null;
            return substitutions is not null && !isMethodParameter
                ? substitutions[type.GenericParameterPosition]
                : new GenericParameter(type.GenericParameterPosition, isMethodParameter, type.Name);
        }

        if (type.IsArray)
        {
            var rank = type.GetArrayRank();
            var element = Describe(type.GetElementType()!, substitutions);
            return rank == 1 && !IsVector(type) ? new ArrayType(element) { IsVector = false } : new ArrayType(element, rank);
        }

        if (type.IsGenericType)
        {
            var arguments = type.GetGenericArguments();
            var described = new TypeInfo[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                described[i] = Describe(arguments[i], substitutions);
            }
            return new ConstructedGeneric(type.GetGenericTypeDefinition(), described);
        }

        // By-ref and pointer types over generic parameters have no structural description.
        return new ConcreteType(type);
    }

    /// <summary>Whether an array type is a single-dimensional, zero-based array (T[] rather than T[*]).</summary>
    public static bool IsVector(Type arrayType)
#if NET
        => arrayType.IsSZArray;
#else
        => arrayType.IsArray && arrayType.Name.EndsWith("[]", StringComparison.Ordinal);
#endif
}
