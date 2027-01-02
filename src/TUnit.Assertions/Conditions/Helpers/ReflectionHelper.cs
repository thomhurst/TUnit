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
    /// the most derived comparable declaration of a name when a derived type hides a base one.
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

        // Resolve name collisions among the comparable members only. When the most derived
        // declaration of a name cannot be compared (set-only, a non-public getter, a ref struct),
        // the most derived one that can still is compared, so the name is not silently dropped.
        ResolveHiddenMembers(members);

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
    /// declaration passed in is the one kept and the hidden base declarations are dropped.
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
    /// by a more derived declaration resolves to the declaration that is compared rather than being
    /// ambiguous. Otherwise a public property with a non-public getter is still read by name;
    /// indexers, ref struct properties and set-only properties have no member.
    /// </summary>
    /// <param name="type">The type to search.</param>
    /// <param name="name">The member name to find.</param>
    /// <returns>The MemberInfo if found; null otherwise.</returns>
    public static MemberInfo? GetMemberInfo(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type,
        string name)
    {
        return _memberLookupCache.GetOrAdd(type, BuildMemberLookup).TryGetValue(name, out var member)
            ? member
            : null;
    }

    /// <summary>
    /// Gets the member of <paramref name="type"/> that a structural comparison reads for
    /// <paramref name="member"/>, a member of the other side, whose members are the ones compared.
    /// </summary>
    /// <remarks>
    /// When <paramref name="type"/> is or derives from the type that declares <paramref name="member"/>,
    /// that same declaration is read, even where <paramref name="type"/> hides it with a declaration of its
    /// own: the side whose members are compared is the template, so a base-typed template compares what
    /// the base declares. Only for an unrelated type is the member resolved by name with
    /// <see cref="GetMemberInfo"/>, which returns null when the type has no such member.
    /// </remarks>
    public static MemberInfo? GetCorrespondingMember(
        MemberInfo member,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
        Type type)
    {
        return IsDeclaredOn(member, type) ? member : GetMemberInfo(type, member.Name);
    }

    /// <summary>
    /// Returns true when <paramref name="member"/> can be read from an instance of <paramref name="type"/>:
    /// the type is, or derives from, the type that declares it.
    /// </summary>
    public static bool IsDeclaredOn(MemberInfo member, Type type)
        => member.DeclaringType is { } declaringType && declaringType.IsAssignableFrom(type);

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Caller annotates the type with PublicProperties | PublicFields; the cache delegate forwards the same access requirements")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Caller annotates the type with PublicProperties | PublicFields; the cache delegate forwards the same access requirements")]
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

        // A public property with a non-public getter is not one the type contributes to the
        // comparison, but the other side can still name it, and it is read through its getter
        // rather than treated as missing. Only names with no comparable declaration are added,
        // and only readable, non-indexed properties whose value can be boxed: an indexer needs
        // arguments and a ref struct cannot be boxed, so those names stay unresolved.
        List<MemberInfo>? readable = null;
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!lookup.ContainsKey(prop.Name)
                && prop.GetIndexParameters().Length == 0
                && prop.CanRead
                && !IsByRefLike(prop.PropertyType))
            {
                (readable ??= []).Add(prop);
            }
        }

        if (readable is not null)
        {
            ResolveHiddenMembers(readable);
            foreach (var member in readable)
            {
                lookup[member.Name] = member;
            }
        }

        return lookup;
    }
}
