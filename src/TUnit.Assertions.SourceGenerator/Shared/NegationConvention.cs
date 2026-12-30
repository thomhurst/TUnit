using System;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace TUnit.SourceGen.Shared;

/// <summary>
/// How an <c>[AssertionExtension(NegatedMethodName = "...")]</c> class receives its sense: a trailing
/// <c>bool negated</c> constructor parameter, for which the methods generated from the class pass
/// <c>false</c> under <c>MethodName</c> and <c>true</c> under <c>NegatedMethodName</c>.
/// Linked into <c>TUnit.Assertions.Should.SourceGenerator</c>, which only sees those methods as
/// metadata and has to reach the same conclusion the generator that wrote them did.
/// </summary>
internal static class NegationConvention
{
    public const string ParameterName = "negated";

    private const string AssertionExtensionAttributeName = "AssertionExtensionAttribute";
    private const string AssertionExtensionAttributeNamespace = "TUnit.Assertions.Attributes";

    /// <summary>
    /// Whether extension methods are generated from the constructor: its first parameter must be the
    /// <c>AssertionContext&lt;T&gt;</c>.
    /// </summary>
    public static bool IsAssertionConstructor(IMethodSymbol constructor)
        => constructor.Parameters.Length > 0
           && constructor.Parameters[0].Type is INamedTypeSymbol { Name: "AssertionContext", TypeArguments.Length: 1 } contextType
           && contextType.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core";

    /// <summary>
    /// Whether the constructor ends with the <c>bool negated</c> parameter that lets the assertion
    /// invert itself, so a generator can supply the sense instead of only changing the name.
    /// </summary>
    public static bool AcceptsNegation(IMethodSymbol constructor)
    {
        // Parameter 0 is the AssertionContext<T>, so a negation parameter needs a second parameter.
        return constructor.Parameters.Length >= 2
            && IsNegationParameter(constructor.Parameters[constructor.Parameters.Length - 1]);
    }

    /// <summary>
    /// Whether the parameter is the <c>bool negated</c> of the convention, by type and name.
    /// </summary>
    public static bool IsNegationParameter(IParameterSymbol parameter)
        => parameter.Type.SpecialType == SpecialType.System_Boolean
           && parameter.RefKind == RefKind.None
           && !parameter.IsParams
           && string.Equals(parameter.Name, ParameterName, StringComparison.Ordinal);

    /// <summary>
    /// The sense that <paramref name="methodName"/> stands for on <paramref name="assertionType"/>:
    /// <c>false</c> for <c>MethodName</c>, <c>true</c> for <c>NegatedMethodName</c>, and null when the
    /// class declares no negated method or the name is neither of the two.
    /// </summary>
    public static bool? GetSense(INamedTypeSymbol assertionType, string methodName)
    {
        var attribute = assertionType.GetAttributes().FirstOrDefault(static a =>
            a.AttributeClass?.Name == AssertionExtensionAttributeName
            && a.AttributeClass.ContainingNamespace?.ToDisplayString() == AssertionExtensionAttributeNamespace);

        if (attribute is null
            || attribute.ConstructorArguments.Length == 0
            || attribute.NamedArguments.FirstOrDefault(static a => a.Key == "NegatedMethodName").Value.Value is not string { Length: > 0 } negatedMethodName)
        {
            return null;
        }

        if (string.Equals(methodName, attribute.ConstructorArguments[0].Value as string, StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(methodName, negatedMethodName, StringComparison.Ordinal) ? true : null;
    }

    /// <summary>
    /// Whether every constructor that extension methods are generated from accepts the negation
    /// parameter. Negation is a property of the class: one constructor without the parameter
    /// means no negated method is generated at all (TUNITGEN009).
    /// </summary>
    public static bool AllConstructorsAcceptNegation(INamedTypeSymbol assertionType)
        => assertionType.InstanceConstructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public && IsAssertionConstructor(c))
            .All(AcceptsNegation);
}
