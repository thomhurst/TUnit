using System;

namespace TUnit.Assertions.Should.Attributes;

/// <summary>
/// Overrides the auto-conjugated Should name produced by the source generator for a class
/// decorated with <c>[AssertionExtension]</c>. Use when the conjugation rules don't produce
/// the desired Should-flavored name.
/// </summary>
/// <remarks>
/// The override applies to the extension method whose name matches the class's
/// <c>[AssertionExtension(MethodName)]</c>. A class that declares
/// <c>[AssertionExtension(NegatedMethodName = "...")]</c> gets no Should-flavored methods at all:
/// its two methods differ only in the <c>bool negated</c> argument they pass to the one assertion
/// class, and the Should generator cannot read that sense from metadata, so it skips the pair
/// rather than wrap it with the wrong sense. Give the positive and negated forms distinct classes
/// (TUnit's own naming convention) and place a <c>[ShouldName]</c> on each.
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
