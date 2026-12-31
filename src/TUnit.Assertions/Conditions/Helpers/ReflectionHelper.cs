using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace TUnit.Assertions.Conditions.Helpers;

/// <summary>
/// Helper methods for reflection-based member access.
/// Consolidates reflection logic to ensure consistent behavior and reduce code duplication.
/// </summary>
internal static class ReflectionHelper
{
    // Cached per-type member lists. Reflection traversal (especially in StructuralDiffHelper,
    // which calls this once per recursion level and again for closest-match scoring) showed up
    // as a hot path; caching turns the second-and-subsequent calls into a dictionary lookup.
    // Stored as MemberInfo[] so callers can foreach without boxing the enumerator.
    private static readonly ConcurrentDictionary<Type, MemberInfo[]> _membersCache = new();

    // Cached per-type element types. Resolving one walks the interface list, and the
    // equivalency walk asks for it once per collection it meets.
    private static readonly ConcurrentDictionary<Type, Type?> _elementTypeCache = new();

    /// <summary>
    /// Gets all public instance properties and fields to compare for structural equivalency.
    /// Filters out indexed properties (like indexers) that require parameters.
    /// Result is cached per <see cref="Type"/>. Returned as an array so <c>foreach</c>
    /// uses the language's array iteration pattern with no enumerator allocation.
    /// </summary>
    /// <param name="type">The type to get members from.</param>
    /// <returns>An array of PropertyInfo and FieldInfo members. Do not mutate.</returns>
    public static MemberInfo[] GetMembersToCompare(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type)
        => _membersCache.GetOrAdd(type, BuildMembersToCompare);

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Caller annotates the type with PublicProperties | PublicFields; the cache delegate forwards the same access requirements")]
    private static MemberInfo[] BuildMembersToCompare(Type type)
    {
        var members = new List<MemberInfo>();

        // Filter out indexed properties (properties with parameters like this[int index])
        // and members whose type is a ref struct (IsByRefLike). Ref structs cannot be boxed,
        // so PropertyInfo.GetValue / FieldInfo.GetValue throws NotSupportedException on them.
        // Common offender: ReadOnlyMemory<T>.Span returns ReadOnlySpan<T>.
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (var prop in properties)
        {
            if (prop.GetIndexParameters().Length == 0
                && prop.CanRead
                && prop.GetMethod?.IsPublic == true
                && !IsByRefLike(prop.PropertyType))
            {
                members.Add(prop);
            }
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!IsByRefLike(field.FieldType))
            {
                members.Add(field);
            }
        }

        return members.ToArray();
    }

    private static bool IsByRefLike(Type type)
    {
#if NET5_0_OR_GREATER
        return type.IsByRefLike;
#else
        if (!type.IsValueType)
        {
            return false;
        }

        foreach (var attr in type.GetCustomAttributesData())
        {
            if (attr.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute")
            {
                return true;
            }
        }

        return false;
#endif
    }

    /// <summary>
    /// Gets the declared element type of an enumerable type, or null when it has none that is
    /// unambiguous: a non-generic enumerable, or one that implements <see cref="IEnumerable{T}"/>
    /// more than once. <see cref="IEnumerable{T}"/> itself resolves to its own argument. Result is
    /// cached per <see cref="Type"/>.
    /// </summary>
    /// <param name="type">The enumerable type to inspect.</param>
    /// <returns>The element type, or null when there is no single declared one.</returns>
    public static Type? GetEnumerableElementType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)]
        Type type)
    {
        // Read and fill the cache by hand rather than through GetOrAdd: a delegate cannot carry
        // the caller's DynamicallyAccessedMembers requirement through to GetInterfaces. Two
        // threads racing on a cold entry compute the same answer, so the duplicate work is
        // harmless.
        if (_elementTypeCache.TryGetValue(type, out var cached))
        {
            return cached;
        }

        var elementType = ResolveEnumerableElementType(type);
        _elementTypeCache[type] = elementType;
        return elementType;
    }

    private static Type? ResolveEnumerableElementType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)]
        Type type)
    {
        // A nullable struct collection, such as ImmutableArray<T>?, enumerates as its underlying
        // type once boxed, so it has that type's element type.
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        // GetInterfaces does not list the type itself, so IEnumerable<T> spelled out as the
        // declared type of a member finds nothing below. Seed it here; nothing in the loop can
        // contradict it, because a type cannot implement IEnumerable<T> twice through itself.
        Type? elementType = type.IsInterface
                            && type.IsGenericType
                            && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type.GetGenericArguments()[0]
            : null;

        foreach (var implemented in type.GetInterfaces())
        {
            if (!implemented.IsGenericType || implemented.GetGenericTypeDefinition() != typeof(IEnumerable<>))
            {
                continue;
            }

            if (elementType != null)
            {
                return null;
            }

            elementType = implemented.GetGenericArguments()[0];
        }

        return elementType;
    }

    /// <summary>
    /// Gets the value of a member (property or field) from an object.
    /// </summary>
    /// <param name="obj">The object to get the value from.</param>
    /// <param name="member">The member (PropertyInfo or FieldInfo) to read.</param>
    /// <returns>The value of the member.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the member is not a PropertyInfo or FieldInfo.</exception>
    public static object? GetMemberValue(object obj, MemberInfo member)
    {
        return member switch
        {
            PropertyInfo prop => prop.GetValue(obj),
            FieldInfo field => field.GetValue(obj),
            _ => throw new InvalidOperationException($"Unknown member type: {member.GetType()}")
        };
    }

    /// <summary>
    /// Gets a member (property or field) by name from a type.
    /// </summary>
    /// <param name="type">The type to search.</param>
    /// <param name="name">The member name to find.</param>
    /// <returns>The MemberInfo if found; null otherwise.</returns>
    public static MemberInfo? GetMemberInfo(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        string name)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (property != null)
        {
            return property;
        }

        return type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
    }
}
