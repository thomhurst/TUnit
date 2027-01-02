using System;

namespace TUnit.Assertions.Should.Attributes;

/// <summary>
/// Overrides the auto-conjugated Should name produced by the source generator for a class
/// decorated with <c>[AssertionExtension]</c>. Use when the conjugation rules don't produce
/// the desired Should-flavored name.
/// </summary>
/// <remarks>
/// The override applies to the extension method whose name matches the class's
/// <c>[AssertionExtension(MethodName)]</c>. The negated form of a class that declares
/// <c>[AssertionExtension(NegatedMethodName = "...")]</c> is not renamed: its Should name always
/// comes from conjugating <c>NegatedMethodName</c>. To override both names, give the positive and
/// negated forms distinct classes (TUnit's own naming convention) and place a <c>[ShouldName]</c>
/// on each.
/// This attribute applies only to assertion classes. Methods decorated with
/// <c>[GenerateAssertion]</c> use generated, file-scoped assertion classes that cannot be annotated;
/// those Should names are always produced by automatic conjugation.
/// </remarks>
/// <example>
/// <code>
/// [AssertionExtension("IsOdd")]
/// [ShouldName("BeOdd")]
/// public class IsOddAssertion : Assertion&lt;int&gt; { ... }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class ShouldNameAttribute : Attribute
{
    public ShouldNameAttribute(string name) => Name = name;

    /// <summary>The Should-flavored method name to emit (overrides conjugation).</summary>
    public string Name { get; }
}
