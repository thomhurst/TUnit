using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Text;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that two objects are NOT structurally equivalent.
/// </summary>
[RequiresUnreferencedCode("Uses reflection for structural equivalency comparison")]
public class NotStructuralEquivalencyAssertion<TValue> : Assertion<TValue>
{
    private readonly object? _notExpected;
    private readonly string? _notExpectedExpression;
    private bool _usePartialEquivalency;
    private readonly HashSet<string> _ignoredMembers = new();
    private readonly HashSet<Type> _ignoredTypes = new();

    public NotStructuralEquivalencyAssertion(
        AssertionContext<TValue> context,
        object? notExpected,
        string? notExpectedExpression = null)
        : base(context)
    {
        _notExpected = notExpected;
        _notExpectedExpression = notExpectedExpression;
    }

    /// <summary>
    /// Enables partial equivalency mode where only properties/fields present on the expected object are compared.
    /// </summary>
    public NotStructuralEquivalencyAssertion<TValue> WithPartialEquivalency()
    {
        _usePartialEquivalency = true;
        Context.ExpressionBuilder.Append(".WithPartialEquivalency()");
        return this;
    }

    /// <summary>
    /// Ignores a specific member path during equivalency comparison.
    /// </summary>
    public NotStructuralEquivalencyAssertion<TValue> IgnoringMember(string memberPath)
    {
        _ignoredMembers.Add(memberPath);
        Context.ExpressionBuilder.Append($".IgnoringMember(\"{memberPath}\")");
        return this;
    }

    /// <summary>
    /// Ignores the member that the selector reads during equivalency comparison.
    /// The selector must be a chain of property or field accesses, for example
    /// <c>x => x.Order.Customer.CreatedAt</c>, which ignores "Order.Customer.CreatedAt".
    /// </summary>
    public NotStructuralEquivalencyAssertion<TValue> IgnoringMember<TMember>(Expression<Func<TValue, TMember>> selector)
    {
        var memberPath = MemberPathResolver.Resolve(selector, nameof(selector));

        _ignoredMembers.Add(memberPath);
        Context.ExpressionBuilder.Append($".IgnoringMember(x => x.{memberPath})");
        return this;
    }

    /// <summary>
    /// Ignores all properties/fields of a specific type during equivalency comparison.
    /// </summary>
    public NotStructuralEquivalencyAssertion<TValue> IgnoringType<T>()
    {
        return IgnoringType(typeof(T));
    }

    /// <summary>
    /// Ignores all properties/fields of a specific type during equivalency comparison.
    /// </summary>
    public NotStructuralEquivalencyAssertion<TValue> IgnoringType(Type type)
    {
        _ignoredTypes.Add(type);
        Context.ExpressionBuilder.Append($".IgnoringType<{type.Name}>()");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TValue> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}: {exception.Message}", exception));
        }

        // Create a temporary StructuralEquivalencyAssertion to reuse the comparison logic
        var tempAssertion = new StructuralEquivalencyAssertion<TValue>(
            new AssertionContext<TValue>(Context.Evaluation, new StringBuilder()),
            _notExpected);

        if (_usePartialEquivalency)
        {
            tempAssertion.WithPartialEquivalency();
        }

        foreach (var member in _ignoredMembers)
            tempAssertion.IgnoringMember(member);

        foreach (var type in _ignoredTypes)
            tempAssertion.IgnoringType(type);

        var result = tempAssertion.CompareObjects(
            value,
            _notExpected,
            "",
            new HashSet<object>(ReferenceEqualityComparer<object>.Instance),
            new HashSet<object>(ReferenceEqualityComparer<object>.Instance));

        // Invert the result - we want them to NOT be equivalent
        if (result.IsPassed)
        {
            return Task.FromResult(AssertionResult.Failed("objects are equivalent but should not be"));
        }

        return AssertionResult._passedTask;
    }

    protected override string GetExpectation()
    {
        // Extract the source variable name from the expression builder
        // Format: "Assert.That(variableName).IsNotEquivalentTo(...)"
        var expressionString = Context.ExpressionBuilder.ToString();
        var sourceVariable = ExpressionHelper.ExtractSourceVariable(expressionString);
        var notExpectedDesc = _notExpectedExpression ?? "expected value";

        return $"{sourceVariable} to not be equivalent to {notExpectedDesc}";
    }
}
