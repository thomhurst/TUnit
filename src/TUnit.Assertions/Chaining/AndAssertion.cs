using TUnit.Assertions.Core;
using TUnit.Assertions.Exceptions;

namespace TUnit.Assertions.Chaining;

/// <summary>
/// Combines two assertions with And logic - both must pass.
/// Used internally by And chaining. Most users won't interact with this directly.
/// </summary>
public class AndAssertion<TValue> : Assertion<TValue>
{
    private readonly Assertion<TValue> _first;
    private readonly Assertion<TValue> _second;

    public AndAssertion(
        Assertion<TValue> first,
        Assertion<TValue> second)
        : base(first.InternalContext)
    {
        _first = first ?? throw new ArgumentNullException(nameof(first));
        _second = second ?? throw new ArgumentNullException(nameof(second));
    }

    /// <summary>
    /// Throws when attempting to mix Or with And operators.
    /// </summary>
    public new OrContinuation<TValue> Or => throw new MixedAndOrAssertionsException();

    public override async Task<TValue?> AssertAsync()
    {
        using var currentScope = AssertionScope.CreateIsolatedScope();

        // Try first assertion - use ExecuteCoreAsync to avoid recursion
        if (currentScope != null)
        {
            // Inside Assert.Multiple - track exception count
            var exceptionCountBefore = currentScope.ExceptionCount;
            await _first.ExecuteCoreAsync();

            if (currentScope.ExceptionCount > exceptionCountBefore)
            {
                // First assertion failed - build combined message showing both parts
                var firstException = currentScope.GetLastException();
                currentScope.RemoveLastExceptions(1);
                currentScope.AddException(firstException.WithExpectation(BuildCombinedExpectation()));

                return default;
            }
        }
        else
        {
            // Not in Assert.Multiple - first must pass
            await _first.ExecuteCoreAsync();  // Will throw if fails
        }

        // First passed, try second assertion - use ExecuteCoreAsync to avoid recursion
        if (currentScope != null)
        {
            var exceptionCountBefore = currentScope.ExceptionCount;
            var secondResult = await _second.ExecuteCoreAsync();

            if (currentScope.ExceptionCount > exceptionCountBefore)
            {
                // Second failed - build combined message
                var secondException = currentScope.GetLastException();
                currentScope.RemoveLastExceptions(1);
                currentScope.AddException(secondException.WithExpectation(BuildCombinedExpectation()));

                return default;
            }

            // Both passed
            return secondResult;
        }
        else
        {
            // Not in Assert.Multiple
            try
            {
                var result = await _second.ExecuteCoreAsync();
                return result;
            }
            catch (AssertionException ex) when (ex.Failure is not null)
            {
                // Second failed - build combined message
                throw ex.WithExpectation(BuildCombinedExpectation());
            }
        }
    }

    private string BuildCombinedExpectation() =>
        $"{_first.GetExpectationWithReason()}\n\tand {_second.GetExpectationWithReason()}";

    protected override string GetExpectation() => BuildCombinedExpectation();
}
