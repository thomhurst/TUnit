namespace TUnit.Core.Helpers;

/// <summary>
/// Describes constructor rows the way the argument binders read them, for the shared constructor selection
/// (<c>ConstructorRowInference</c>): which value type a row value binds as, and what a trailing collection collects.
/// </summary>
internal static class ConstructorSelector
{
    /// <summary>The type a row value binds as: a retained tuple's payload type, a Type value as Type.</summary>
    internal static Type DescribeValue(object value)
        => value is Type ? typeof(Type) : value is TupleArgument tuple ? tuple.TupleType : value.GetType();

    internal static bool IsVector(Type type)
        => type.IsArray && type.GetArrayRank() == 1 && type.Name.EndsWith("[]", StringComparison.Ordinal);

    /// <summary>
    /// The element type of a trailing array, or of a params collection an array of its element type is assignable to
    /// (IEnumerable&lt;T&gt;, IList&lt;T&gt;, IReadOnlyList&lt;T&gt;...). The argument binders pack loose values only into those;
    /// other collections (List&lt;T&gt;) take a whole value only.
    /// </summary>
    internal static Type? GetTrailingElementType(Type collectionType)
    {
        if (collectionType.IsArray)
        {
            return collectionType.GetElementType();
        }

        if (!collectionType.IsInterface || !collectionType.IsGenericType || collectionType.GetGenericArguments() is not [var element])
        {
            return null;
        }

        var definition = collectionType.GetGenericTypeDefinition();
        return definition == typeof(IEnumerable<>) || definition == typeof(ICollection<>) || definition == typeof(IList<>)
               || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IReadOnlyList<>)
            ? element
            : null;
    }
}
