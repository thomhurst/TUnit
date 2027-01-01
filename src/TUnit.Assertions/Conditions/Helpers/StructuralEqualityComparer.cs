using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace TUnit.Assertions.Conditions.Helpers;

/// <summary>
/// An equality comparer that performs structural equivalency comparison for complex objects.
/// For primitive types, strings, dates, enums, and IEquatable types, uses standard equality.
/// For complex objects, performs deep comparison of properties and fields.
/// </summary>
/// <typeparam name="T">The type of objects to compare</typeparam>
[RequiresUnreferencedCode("Structural equality comparison uses reflection to access object members and is not compatible with AOT")]
public sealed class StructuralEqualityComparer<T> : IEqualityComparer<T>
{
    /// <summary>
    /// Singleton instance of the structural equality comparer.
    /// </summary>
    public static readonly StructuralEqualityComparer<T> Instance = new();

    private StructuralEqualityComparer()
    {
    }

    public bool Equals(T? x, T? y)
    {
        if (x == null && y == null)
        {
            return true;
        }

        if (x == null || y == null)
        {
            return false;
        }

        var type = typeof(T);

        if (TypeHelper.IsPrimitiveOrWellKnownType(type))
        {
            return EqualityComparer<T>.Default.Equals(x, y);
        }

        return CompareStructurally(x, y, new HashSet<object>(ReferenceEqualityComparer<object>.Instance));
    }

    public int GetHashCode(T obj)
    {
        if (obj == null)
        {
            return 0;
        }

        return EqualityComparer<T>.Default.GetHashCode(obj);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "GetType() is acceptable for runtime structural comparison")]
    private bool CompareStructurally(object? x, object? y, HashSet<object> visited)
    {
        // The same instance (or both null) is equal to itself. Reading its members twice could
        // disagree when a getter is not stable between reads.
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        if (x == null || y == null)
        {
            return false;
        }

        var xType = x.GetType();
        var yType = y.GetType();

        if (TypeHelper.IsPrimitiveOrWellKnownType(xType))
        {
            return Equals(x, y);
        }

        if (visited.Contains(x))
        {
            return true;
        }

        visited.Add(x);

        if (x is IEnumerable xEnumerable && y is IEnumerable yEnumerable
            && x is not string && y is not string)
        {
            var xList = xEnumerable.Cast<object?>().ToList();
            var yList = yEnumerable.Cast<object?>().ToList();

            if (xList.Count != yList.Count)
            {
                return false;
            }

            for (int i = 0; i < xList.Count; i++)
            {
                if (!CompareStructurally(xList[i], yList[i], visited))
                {
                    return false;
                }
            }

            return true;
        }

        var members = ReflectionHelper.GetMembersToCompare(xType);

        // When there are no public members to compare structurally (e.g., types with only
        // private state), fall back to Equals(). This respects IEquatable<T> implementations
        // and avoids false positives from empty member lists.
        if (members.Length == 0)
        {
            return Equals(x, y);
        }

        // A member resolved on x's runtime type cannot always be read from y: when the two sides
        // have different runtime types, x's winning declaration (a hiding field, say) may not exist
        // on y at all. A member declared on a type y derives from is read from y directly, as it
        // always has been, so a base-typed x still compares its own declaration even where y's
        // type hides it. Any other member is resolved by name on y's own runtime type - through
        // the cached lookup, since this runs once per node pair - and a name y's type does not
        // expose is a mismatch, not a crash. Only x's members are compared: a y with extra public
        // members still matches, as it always has.
        var differingTypes = xType != yType;

        // That by-name lookup must not turn into a match between unrelated shapes, such as a list
        // and an object that happens to have Count and Capacity, or an object with a Length and a
        // string. When y is a value-compared type, or only one side is a collection, and y could
        // not have been read through x's own members, the two are not equivalent. The last
        // condition keeps every pair that x's members can read from y (a derived y with extra
        // members, say) on its previous path.
        if (differingTypes
            && (TypeHelper.IsPrimitiveOrWellKnownType(yType) || IsCollection(x) != IsCollection(y))
            && !AllDeclaredOn(members, yType))
        {
            return false;
        }

        foreach (var member in members)
        {
            var yMember = member;
            if (differingTypes && !IsDeclaredOn(member, yType))
            {
                var resolved = ReflectionHelper.GetMemberInfo(yType, member.Name);
                if (resolved == null)
                {
                    return false;
                }

                yMember = resolved;
            }

            var xValue = ReflectionHelper.GetMemberValue(x, member);
            var yValue = ReflectionHelper.GetMemberValue(y, yMember);

            if (!CompareStructurally(xValue, yValue, visited))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsCollection(object value) => value is IEnumerable and not string;

    private static bool AllDeclaredOn(MemberInfo[] members, Type type)
    {
        foreach (var member in members)
        {
            if (!IsDeclaredOn(member, type))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDeclaredOn(MemberInfo member, Type type)
        => member.DeclaringType is { } declaringType && declaringType.IsAssignableFrom(type);
}
