using System.Runtime.CompilerServices;
using System.Text;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Chaining;

/// <summary>
/// Stands in for the assertion before an <c>.And</c> or <c>.Or</c> when the next assertion maps the
/// context to another type, so <see cref="AndAssertion{TValue}"/> and <see cref="OrAssertion{TValue}"/>
/// can combine the two as they do when both share one value type.
/// </summary>
internal sealed class MappedLinkAssertion<TPrevious, TValue> : Assertion<TValue>
{
    private readonly Assertion<TPrevious> _previous;
    private readonly StrongBox<bool> _previousRanInEvaluation;

    internal MappedLinkAssertion(
        Assertion<TPrevious> previous,
        EvaluationContext<TValue> mappedEvaluation,
        StringBuilder expressionBuilder)
        : this(previous, new StrongBox<bool>(), mappedEvaluation, expressionBuilder)
    {
    }

    private MappedLinkAssertion(
        Assertion<TPrevious> previous,
        StrongBox<bool> previousRanInEvaluation,
        EvaluationContext<TValue> mappedEvaluation,
        StringBuilder expressionBuilder)
        : base(CreateContext(previous, previousRanInEvaluation, mappedEvaluation, expressionBuilder))
    {
        _previous = previous;
        _previousRanInEvaluation = previousRanInEvaluation;
    }

    // Its own context, without links, so the And/OrAssertion built around it does not pick up the link again.
    // The first run evaluates it: the previous assertion runs before the mapped value is read, and a failure
    // it throws stops the chain before the mapper runs.
    private static AssertionContext<TValue> CreateContext(
        Assertion<TPrevious> previous,
        StrongBox<bool> previousRanInEvaluation,
        EvaluationContext<TValue> mappedEvaluation,
        StringBuilder expressionBuilder)
    {
        var evaluation = new EvaluationContext<TValue>(async () =>
        {
            await previous.ExecuteCoreAsync();
            previousRanInEvaluation.Value = true;
            return await mappedEvaluation.GetAsync();
        });

        return new AssertionContext<TValue>(evaluation, expressionBuilder);
    }

    // The evaluation is cached, so every later run checks the previous assertion here: a failure it only
    // recorded inside Assert.Multiple must not count as a pass the next time.
    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<TValue> metadata)
    {
        if (_previousRanInEvaluation.Value)
        {
            _previousRanInEvaluation.Value = false;
        }
        else
        {
            await _previous.ExecuteCoreAsync();
        }

        return AssertionResult.Passed;
    }

    protected override string GetExpectation()
    {
        var expectation = _previous.InternalGetExpectation();
        if (_previous.InternalBecauseMessage is not { } because)
        {
            return expectation;
        }

        var becausePrefix = because.StartsWith("because ", StringComparison.OrdinalIgnoreCase)
            ? because
            : $"because {because}";
        return $"{expectation}, {becausePrefix}";
    }
}
