using TUnit.Assertions.Core;
using TUnit.Assertions.Exceptions;

namespace TUnit.Assertions.Chaining;

/// <summary>
/// Combines two assertions with Or logic - at least one must pass.
/// Used internally by Or chaining. Most users won't interact with this directly.
/// </summary>
public class OrAssertion<TValue> : Assertion<TValue>
{
    private readonly Assertion<TValue> _first;
    private readonly Assertion<TValue> _second;

    public OrAssertion(
        Assertion<TValue> first,
        Assertion<TValue> second)
        : base(first.InternalContext)
    {
        _first = first ?? throw new ArgumentNullException(nameof(first));
        _second = second ?? throw new ArgumentNullException(nameof(second));
    }

    /// <summary>
    /// Throws when attempting to mix And with Or operators.
    /// </summary>
    public new AndContinuation<TValue> And => throw new MixedAndOrAssertionsException();

    public override async Task<TValue?> AssertAsync()
    {
        using var currentScope = AssertionScope.CreateIsolatedScope();
        Exception? firstException = null;

        // Try first assertion - use ExecuteCoreAsync to avoid recursion
        if (currentScope != null)
        {
            // Inside Assert.Multiple - track exception count
            var exceptionCountBefore = currentScope.ExceptionCount;
            var firstResult = await _first.ExecuteCoreAsync();

            if (currentScope.ExceptionCount > exceptionCountBefore)
            {
                // First assertion failed - store the exception
                firstException = currentScope.GetLastException();
            }
            else
            {
                // First assertion passed - we're done
                return firstResult;
            }
        }
        else
        {
            // Not in Assert.Multiple - use exception handling
            try
            {
                var result = await _first.ExecuteCoreAsync();
                // First passed - return success
                return result;
            }
            catch (AssertionException ex)
            {
                firstException = ex;
            }
        }

        // First failed, try second assertion - use ExecuteCoreAsync to avoid recursion
        if (currentScope != null)
        {
            var exceptionCountBefore = currentScope.ExceptionCount;
            var secondResult = await _second.ExecuteCoreAsync();

            if (currentScope.ExceptionCount > exceptionCountBefore)
            {
                // Both failed - build combined message
                var secondException = currentScope.GetLastException();

                currentScope.RemoveLastExceptions(2);
                currentScope.AddException(secondException.WithExpectation(BuildCombinedExpectation(), firstException.InnerException));

                return default;
            }
            else
            {
                // Second passed, but first failed - remove first failure
                currentScope.RemoveLastExceptions(1);
                return secondResult;
            }
        }
        else
        {
            // Not in Assert.Multiple
            try
            {
                var result = await _second.ExecuteCoreAsync();
                // Second passed - return success (first failed but Or means at least one passes)
                return result;
            }
            catch (AssertionException ex) when (ex.Failure is not null)
            {
                // Both failed - throw combined exception
                throw ex.WithExpectation(BuildCombinedExpectation(), firstException.InnerException);
            }
        }
    }

    private string BuildCombinedExpectation() =>
        $"{_first.GetExpectationWithReason()}\n\tor {_second.GetExpectationWithReason()}";

    protected override string GetExpectation() => BuildCombinedExpectation();
}
