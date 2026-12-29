using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Tests;

/// <summary>
/// An <see cref="AssertionExtensionAttribute"/> with a <c>NegatedMethodName</c> must produce a method
/// that asserts the opposite of the positive one. The generator used to change only the name, so the
/// negated method constructed the very same assertion and agreed with the positive one on every
/// value: a test written with it passed whether the condition held or not. These tests run both
/// methods for real, so they fail if the generated negated method ever stops negating.
/// </summary>
public class NegatedAssertionExtensionTests
{
    [Test]
    public async Task Positive_Method_Passes_When_The_Condition_Holds()
    {
        await Assert.That(4).IsNegatableEven();
    }

    [Test]
    public async Task Negated_Method_Passes_When_The_Condition_Does_Not_Hold()
    {
        await Assert.That(5).IsNotNegatableEven();
    }

    [Test]
    public async Task Negated_Method_Fails_Where_The_Positive_One_Passes()
    {
        // The heart of it: 4 is even, so IsNotNegatableEven must fail. While the generated method
        // constructed the positive assertion, this call passed.
        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(4).IsNotNegatableEven());

        await Assert.That(exception.Message).Contains("to not be an even number");
    }

    [Test]
    public async Task Positive_Method_Fails_Where_The_Negated_One_Passes()
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(5).IsNegatableEven());

        await Assert.That(exception.Message).Contains("to be an even number");
    }

    [Test]
    public async Task Negation_Travels_With_The_Constructor_Arguments()
    {
        // A constructor that takes values as well as the flag: the values stay on the generated
        // method's signature and the flag does not.
        await Assert.That(10).IsNegatableMultipleOf(5);
        await Assert.That(10).IsNotNegatableMultipleOf(3);

        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(10).IsNotNegatableMultipleOf(5));

        await Assert.That(exception.Message).Contains("to not be divisible by 5");
    }
}

/// <summary>Fixture: a negatable assertion whose only constructor argument is the negation flag.</summary>
[AssertionExtension("IsNegatableEven", NegatedMethodName = "IsNotNegatableEven")]
public class NegatableEvenAssertion : Assertion<int>
{
    private readonly bool _negated;

    public NegatableEvenAssertion(AssertionContext<int> context, bool negated = false)
        : base(context)
    {
        _negated = negated;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata)
    {
        var isEven = metadata.Value % 2 == 0;

        return Task.FromResult(isEven != _negated
            ? AssertionResult.Passed
            : AssertionResult.Failed($"it was {metadata.Value}"));
    }

    protected override string GetExpectation() => _negated ? "to not be an even number" : "to be an even number";
}

/// <summary>Fixture: a negatable assertion that also takes a value argument.</summary>
[AssertionExtension("IsNegatableMultipleOf", NegatedMethodName = "IsNotNegatableMultipleOf")]
public class NegatableMultipleOfAssertion : Assertion<int>
{
    private readonly int _divisor;
    private readonly bool _negated;

    public NegatableMultipleOfAssertion(AssertionContext<int> context, int divisor, bool negated = false)
        : base(context)
    {
        _divisor = divisor;
        _negated = negated;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata)
    {
        var isDivisible = metadata.Value % _divisor == 0;

        return Task.FromResult(isDivisible != _negated
            ? AssertionResult.Passed
            : AssertionResult.Failed($"it was {metadata.Value}"));
    }

    protected override string GetExpectation()
        => _negated ? $"to not be divisible by {_divisor}" : $"to be divisible by {_divisor}";
}
