using TUnit.Assertions.Attributes;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Assertions;

file static class GenericAssertions
{
    [GenerateAssertion(InlineMethodBody = true, ExpectationMessage = "to be in the collection")]
    public static AssertionResult IsIn<T>(this T value, IEnumerable<T> collection) => MembershipCheck.IsIn(value, collection);

    // TODO: This overload cannot be inlined due to nullability issues with IEqualityComparer<T>
    // and cannot be called as a non-inlined method due to generator limitations
    // [GenerateAssertion]
    // public static bool IsIn<T>(this T value, IEnumerable<T> collection, IEqualityComparer<T>? equalityComparer) => collection.Contains(value, equalityComparer);

    [GenerateAssertion(InlineMethodBody = true, ExpectationMessage = "to be in the collection")]
    public static AssertionResult IsIn<T>(this T value, params T[] collection) => MembershipCheck.IsIn(value, collection);

    [GenerateAssertion(InlineMethodBody = true, ExpectationMessage = "to not be in the collection")]
    public static AssertionResult IsNotIn<T>(this T value, IEnumerable<T> collection) => MembershipCheck.IsNotIn(value, collection);

    // TODO: This overload cannot be inlined due to nullability issues with IEqualityComparer<T>
    // and cannot be called as a non-inlined method due to generator limitations
    // [GenerateAssertion]
    // public static bool IsNotIn<T>(this T value, IEnumerable<T> collection, IEqualityComparer<T>? equalityComparer) => !collection.Contains(value, equalityComparer);

    [GenerateAssertion(InlineMethodBody = true, ExpectationMessage = "to not be in the collection")]
    public static AssertionResult IsNotIn<T>(this T value, params T[] collection) => MembershipCheck.IsNotIn(value, collection);
}
