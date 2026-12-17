using TUnit.Assertions.Attributes;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Source-generated assertions for bool type using [GenerateAssertion] attributes.
/// These wrap simple boolean checks as extension methods.
/// </summary>
file static partial class BooleanAssertionExtensions
{
    [GenerateAssertion(ExpectationMessage = "to be true", InlineMethodBody = true)]
    public static bool IsTrue(this bool value) => value == true;
    [GenerateAssertion(ExpectationMessage = "to be false", InlineMethodBody = true)]
    public static bool IsFalse(this bool value) => value == false;
    [GenerateAssertion(ExpectationMessage = "to be true", InlineMethodBody = true)]
    public static bool IsTrue(this bool? value) => value == true;
    [GenerateAssertion(ExpectationMessage = "to be false", InlineMethodBody = true)]
    public static bool IsFalse(this bool? value) => value == false;
    // An object may hold a boxed bool it got without its static type, e.g. from reflection or a
    // dictionary: an object-typed value could not be checked as a bool at all, while the analyzer
    // pointed .IsEqualTo(true) callers at .IsTrue() it could not resolve (TUnit #7982).
    [GenerateAssertion(ExpectationMessage = "to be true", InlineMethodBody = true)]
    public static bool IsTrue(this object? value) => value is true;
    [GenerateAssertion(ExpectationMessage = "to be false", InlineMethodBody = true)]
    public static bool IsFalse(this object? value) => value is false;
}
