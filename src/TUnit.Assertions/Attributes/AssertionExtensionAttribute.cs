using System;

namespace TUnit.Assertions.Attributes;

/// <summary>
/// Marks an assertion class to have extension methods automatically generated based on its constructors.
/// The generator will create extension methods for IAssertionSource&lt;T&gt; that construct instances of this assertion.
/// Each public constructor (that takes AssertionContext&lt;T&gt; as the first parameter) will generate a corresponding extension method.
/// </summary>
/// <example>
/// <code>
/// [AssertionExtension("IsLetter")]
/// public class IsLetterAssertion : Assertion&lt;char&gt;
/// {
///     public IsLetterAssertion(AssertionContext&lt;char&gt; context) : base(context) { }
///     // Generates: public static IsLetterAssertion IsLetter(this IAssertionSource&lt;char&gt; source)
/// }
///
/// [AssertionExtension("IsEqualTo")]
/// public class EqualsAssertion&lt;TValue&gt; : Assertion&lt;TValue&gt;
/// {
///     public EqualsAssertion(AssertionContext&lt;TValue&gt; context, TValue expected) : base(context) { }
///     // Generates: public static EqualsAssertion&lt;TValue&gt; IsEqualTo&lt;TValue&gt;(this IAssertionSource&lt;TValue&gt; source, TValue expected, [CallerArgumentExpression] string? expression = null)
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class AssertionExtensionAttribute : Attribute
{
    /// <summary>
    /// Creates a new AssertionExtensionAttribute with the specified method name.
    /// </summary>
    /// <param name="methodName">The name of the extension method to generate (e.g., "IsEqualTo", "Contains")</param>
    public AssertionExtensionAttribute(string methodName)
    {
        MethodName = methodName;
    }

    /// <summary>
    /// The name of the extension method to generate.
    /// This will be used as the method name in the generated extension.
    /// </summary>
    public string MethodName { get; }

    /// <summary>
    /// Optional: The name of a negated version of this assertion to generate.
    /// If specified, the generator will create an additional extension method with this name.
    /// Every public constructor must then end with a <c>bool negated</c> parameter: the generated
    /// methods pass <c>negated: false</c> under <see cref="MethodName"/> and <c>negated: true</c>
    /// under this name, and the assertion inverts its own result when the flag is set. The parameter
    /// is supplied by the generated methods and never appears on them. A constructor that does not
    /// take it is reported as TUNITGEN009, because the generated method would otherwise construct
    /// the positive assertion under the negated name and so silently assert the positive
    /// condition: calling the negated method would pass exactly when the positive one does.
    /// </summary>
    /// <example>
    /// <code>
    /// [AssertionExtension("Contains", NegatedMethodName = "DoesNotContain")]
    /// public class ContainsAssertion : Assertion&lt;string&gt;
    /// {
    ///     private readonly string _expected;
    ///     private readonly bool _negated;
    ///
    ///     public ContainsAssertion(AssertionContext&lt;string&gt; context, string expected, bool negated = false)
    ///         : base(context)
    ///     {
    ///         _expected = expected;
    ///         _negated = negated;
    ///     }
    ///     // Generates: Contains(this IAssertionSource&lt;string&gt; source, string expected)
    ///     //            DoesNotContain(this IAssertionSource&lt;string&gt; source, string expected)
    /// }
    /// </code>
    /// </example>
    public string? NegatedMethodName { get; set; }

    /// <summary>
    /// Optional: The overload resolution priority for the generated extension methods.
    /// Higher values are preferred over lower values during overload resolution.
    /// Default is 0. When 0, no OverloadResolutionPriority attribute is generated.
    /// Use higher values (e.g., 2) for specialized overloads that should take precedence.
    /// </summary>
    /// <example>
    /// [AssertionExtension("IsEqualTo", OverloadResolutionPriority = 2)]
    /// </example>
    public int OverloadResolutionPriority { get; set; } = 0;
}
