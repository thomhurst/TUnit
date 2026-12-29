using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Tests.TestData;

/// <summary>
/// Test case: Assertion with negated method name
/// Should generate both positive and negative extension methods, and the negated one must
/// construct the assertion with negated: true so that it asserts the opposite condition.
/// </summary>
[AssertionExtension("IsTrue", NegatedMethodName = "IsFalse")]
public class TrueAssertion : Assertion<bool>
{
    private readonly bool _negated;

    public TrueAssertion(AssertionContext<bool> context, bool negated = false)
        : base(context)
    {
        _negated = negated;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<bool> metadata)
    {
        if (metadata.Value != _negated)
        {
            return Task.FromResult(AssertionResult.Passed);
        }

        return Task.FromResult(AssertionResult.Failed(_negated ? "value was true" : "value was false"));
    }

    protected override string GetExpectation() => _negated ? "to be false" : "to be true";
}
