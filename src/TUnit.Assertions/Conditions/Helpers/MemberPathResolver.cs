using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace TUnit.Assertions.Conditions.Helpers;

/// <summary>
/// Resolves a member selector expression to the dotted member path used by structural
/// equivalency comparison, for example <c>x => x.Order.Customer.CreatedAt</c> to
/// "Order.Customer.CreatedAt".
/// </summary>
internal static class MemberPathResolver
{
    /// <summary>
    /// Resolves the dotted path of the property and field chain that the selector reads.
    /// Conversions the compiler inserts around the chain (boxing a value type, lifting to a
    /// nullable) are unwrapped, so they never reach the path.
    /// </summary>
    /// <param name="selector">The member selector, rooted at its own lambda parameter.</param>
    /// <param name="paramName">The name of the caller's parameter, for the thrown exception.</param>
    /// <exception cref="ArgumentException">
    /// The selector is not a chain of property or field accesses rooted at its parameter.
    /// </exception>
    [RequiresUnreferencedCode("Reads interface maps to validate a member selected through an interface cast.")]
    public static string Resolve<TValue, TMember>(Expression<Func<TValue, TMember>> selector, string paramName)
    {
        if (selector == null)
        {
            throw new ArgumentNullException(paramName);
        }

        var parts = new List<string>();

        // The outermost conversion, if any, is the one the compiler inserted to reach TMember.
        // A user-defined one is unwrapped here as well: it converts the value the selector has
        // already read, so it does not change which member was read.
        var body = UnwrapResultConversion(selector.Body);

        while (body is MemberExpression memberExpression)
        {
            if (IsNullableMember(memberExpression.Member))
            {
                // The comparison never sees Nullable<T> itself: a boxed one arrives as a plain T,
                // which it treats as a value and does not descend into. So no path it tests can
                // end in ".Value", and accepting one would silently ignore nothing. Reading
                // through .Value selects the member the nullable is held in, which is the path
                // the comparison does test, so take it as a transparent hop. HasValue is a
                // different question about that member, not a member of the compared graph, and
                // no path corresponds to it.
                if (memberExpression.Member.Name == "HasValue")
                {
                    throw new ArgumentException(
                        $"The member selector '{selector}' reads Nullable<T>.HasValue, which is not a member " +
                        "that equivalency comparison can exclude. Select the nullable member itself, " +
                        "for example x => x.Order.DeletedAt.",
                        paramName);
                }

                body = UnwrapChainConversion(memberExpression.Expression);
                continue;
            }

            // Null for a static member: the loop ends and the parameter check below rejects it.
            var source = UnwrapChainConversion(memberExpression.Expression);

            // A member read through a cast to an interface binds to the interface member. When the
            // cast source implements it implicitly, that is the same public member the comparison
            // reads by name, so the cast is transparent. When it implements it explicitly, the
            // selector reads a member the comparison never visits - and if an unrelated public
            // member shares the name, the path would silently exclude that one instead.
            if (memberExpression.Member is PropertyInfo { DeclaringType.IsInterface: true } interfaceProperty
                && memberExpression.Expression is UnaryExpression
                && source is not null
                && !source.Type.IsInterface
                && !source.Type.IsGenericParameter
                && interfaceProperty.DeclaringType!.IsAssignableFrom(source.Type)
                && !IsImplementedPublicly(source.Type, interfaceProperty))
            {
                throw new ArgumentException(
                    $"The member selector '{selector}' reads '{interfaceProperty.Name}' through an interface " +
                    $"that '{source.Type.Name}' implements explicitly. Equivalency comparison only reads public " +
                    "members, so no path corresponds to an explicit implementation. Select the public member " +
                    "directly, or pass the path to IgnoringMember(string).",
                    paramName);
            }

            parts.Insert(0, memberExpression.Member.Name);
            body = source;
        }

        // The chain has to start at the lambda's parameter. Anything else - a captured variable,
        // a method call, an indexer, a literal - is not a path the comparison could walk.
        if (parts.Count == 0 || body is not ParameterExpression)
        {
            throw new ArgumentException(
                $"The member selector '{selector}' is not a chain of property or field accesses. " +
                "Only member access is supported, for example x => x.Order.Customer.CreatedAt. " +
                "Pass the path to IgnoringMember(string) when it cannot be written that way.",
                paramName);
        }

        return string.Join(".", parts);
    }

    /// <summary>
    /// Whether the type's implementation of the interface property is a public member, which is
    /// what an ordinary implicit implementation is and an explicit one is not.
    /// </summary>
    [RequiresUnreferencedCode("Reads the interface map of the cast source type.")]
    private static bool IsImplementedPublicly(Type type, PropertyInfo interfaceProperty)
    {
        var accessor = interfaceProperty.GetMethod ?? interfaceProperty.SetMethod;
        if (accessor is null)
        {
            return false;
        }

        var map = type.GetInterfaceMap(interfaceProperty.DeclaringType!);
        for (var i = 0; i < map.InterfaceMethods.Length; i++)
        {
            if (map.InterfaceMethods[i] == accessor)
            {
                return map.TargetMethods[i].IsPublic;
            }
        }

        return false;
    }

    private static bool IsNullableMember(MemberInfo member)
    {
        var declaringType = member.DeclaringType;

        return declaringType is { IsGenericType: true }
               && declaringType.GetGenericTypeDefinition() == typeof(Nullable<>);
    }

    private static Expression? UnwrapResultConversion(Expression? expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
        {
            expression = conversion.Operand;
        }

        return expression;
    }

    // Inside the chain only a conversion of the reference itself is transparent: a cast to a base
    // type or an interface, or an unboxing, all of which leave the object the next member is read
    // from unchanged. A user-defined conversion (Method is not null) produces a different object,
    // so the members read through it belong to that object and not to anything the comparison
    // walks from the asserted value. Leaving it in place makes the parameter check below reject
    // the selector instead of returning a path against the wrong object.
    private static Expression? UnwrapChainConversion(Expression? expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } conversion)
        {
            expression = conversion.Operand;
        }

        return expression;
    }
}
