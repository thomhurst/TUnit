using System.Linq.Expressions;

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
    public static string Resolve<TValue, TMember>(Expression<Func<TValue, TMember>> selector, string paramName)
    {
        if (selector == null)
        {
            throw new ArgumentNullException(paramName);
        }

        var parts = new List<string>();
        var body = Unwrap(selector.Body);

        while (body is MemberExpression memberExpression)
        {
            parts.Insert(0, memberExpression.Member.Name);

            // Null for a static member: the loop ends and the parameter check below rejects it.
            body = Unwrap(memberExpression.Expression);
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

    private static Expression? Unwrap(Expression? expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
        {
            expression = conversion.Operand;
        }

        return expression;
    }
}
