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

    // Name lookup over the same member list, so resolving a name costs a dictionary probe
    // instead of a Type.GetProperty binder call on every member of every node in the walk.
    private static readonly ConcurrentDictionary<Type, Dictionary<string, MemberInfo>> _memberLookupCache = new();

    /// <summary>
    /// Gets all public instance properties and fields to compare for structural equivalency.
    /// Filters out indexed properties (like indexers) that require parameters, and keeps only
    /// the most derived declaration of a name when a derived type hides a base one.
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
        // Indexed properties (like this[int index]) are not name-addressable members, so they
        // are dropped before name resolution: every indexer is called "Item" and they would
        // otherwise all collide with one another.
        var candidates = new List<MemberInfo>();

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length == 0)
            {
                candidates.Add(prop);
            }
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            candidates.Add(field);
        }

        // Resolve name collisions before filtering, so that what we keep is the declaration C#
        // itself would bind for a reference of this type.
        ResolveHiddenMembers(candidates);

        var members = new List<MemberInfo>(candidates.Count);
        foreach (var member in candidates)
        {
            // Skip members whose type is a ref struct (IsByRefLike). Ref structs cannot be
            // boxed, so PropertyInfo.GetValue / FieldInfo.GetValue throws NotSupportedException
            // on them. Common offender: ReadOnlyMemory<T>.Span returns ReadOnlySpan<T>.
            if (member is PropertyInfo prop)
            {
                if (prop.CanRead
                    && prop.GetMethod?.IsPublic == true
                    && !IsByRefLike(prop.PropertyType))
                {
                    members.Add(prop);
                }
            }
            else if (member is FieldInfo field)
            {
                if (!IsByRefLike(field.FieldType))
                {
                    members.Add(field);
                }
            }
        }

        return members.ToArray();
    }

    /// <summary>
    /// Removes declarations hidden by a more derived declaration of the same name, in place.
    /// </summary>
    /// <remarks>
    /// A derived type can hide a base member with <c>new</c>, and a covariant property override
    /// makes the runtime report both the derived and the base declaration as well. Reflection
    /// returns every declaration in the hierarchy, but a structural comparison is keyed by member
    /// name: comparing both would visit the same name twice and report it twice, with different
    /// values, in one failure message. C# binds the most derived declaration for a reference of
    /// the type being walked, and the walk starts from <c>GetType()</c>, so the most derived
    /// declaration is the one kept and the hidden base declaration is dropped.
    /// </remarks>
    private static void ResolveHiddenMembers(List<MemberInfo> members)
    {
        if (members.Count < 2)
        {
            return;
        }

        // Nearly every type declares each member name once; the dictionary is built once per
        // type and cached with the result, and no list rewriting happens in that common case.
        var winners = new Dictionary<string, int>(members.Count, StringComparer.Ordinal);
        List<int>? hidden = null;

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];

            if (!winners.TryGetValue(member.Name, out var winner))
            {
                winners.Add(member.Name, i);
                continue;
            }

            hidden ??= [];

            if (Hides(member, members[winner]))
            {
                hidden.Add(winner);
                winners[member.Name] = i;
            }
            else
            {
                hidden.Add(i);
            }
        }

        if (hidden is null)
        {
            return;
        }

        hidden.Sort();
        for (var i = hidden.Count - 1; i >= 0; i--)
        {
            members.RemoveAt(hidden[i]);
        }
    }

    /// <summary>
    /// Returns true when <paramref name="candidate"/> is declared by a more derived type than
    /// <paramref name="incumbent"/>, and therefore hides it.
    /// </summary>
    private static bool Hides(MemberInfo candidate, MemberInfo incumbent)
    {
        var candidateDeclaringType = candidate.DeclaringType;
        var incumbentDeclaringType = incumbent.DeclaringType;

        if (candidateDeclaringType is null
            || incumbentDeclaringType is null
            || candidateDeclaringType == incumbentDeclaringType)
        {
            // Two declarations of one name on a single type cannot be written in C#. If a
            // language or an emitter produces them anyway, keep the first and stay deterministic.
            return false;
        }

        return incumbentDeclaringType.IsAssignableFrom(candidateDeclaringType);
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
    /// Gets the member (property or field) a structural comparison uses for a name on a type.
    /// A name <see cref="GetMembersToCompare"/> keeps resolves to the same declaration, so a name hidden
    /// by a more derived declaration resolves to the derived one rather than being ambiguous.
    /// </summary>
    /// <param name="type">The type to search.</param>
    /// <param name="name">The member name to find.</param>
    /// <returns>The MemberInfo if found; null otherwise.</returns>
    public static MemberInfo? GetMemberInfo(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        string name)
    {
        if (_memberLookupCache.GetOrAdd(type, BuildMemberLookup).TryGetValue(name, out var member))
        {
            return member;
        }

        // Not a member GetMembersToCompare would compare, but still one the type exposes by
        // name, such as a public property with a non-public getter. Resolve it the way a plain
        // by-name lookup does, so such a member is read rather than treated as missing.
        try
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property != null)
            {
                // A set-only property has nothing to read, and must not fall through to a
                // field it hides.
                return property.CanRead ? property : null;
            }

            return type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        }
        catch (AmbiguousMatchException)
        {
            // Only reachable when the most derived declaration of the name is not comparable
            // (it is not in the lookup) and hides a base one. Returning a hidden base declaration
            // would compare a value C# cannot bind through this type, so the name has no member.
            return null;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Caller annotates the type with PublicProperties | PublicFields; the cache delegate forwards the same access requirements")]
    private static Dictionary<string, MemberInfo> BuildMemberLookup(Type type)
    {
        var members = GetMembersToCompare(type);
        var lookup = new Dictionary<string, MemberInfo>(members.Length, StringComparer.Ordinal);

        foreach (var member in members)
        {
            // Hidden declarations are already resolved, so each name appears once; the indexer
            // keeps this total even if a future filter change reintroduces a collision.
            lookup[member.Name] = member;
        }

        return lookup;
    }
}
