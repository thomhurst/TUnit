using TUnit.Assertions.Core;
using TUnit.Assertions.Exceptions;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Conditions.Helpers;

internal static class InlineAssertionHelper
{
    internal static async Task<(AssertionResult Result, Assertion<T>? InnerAssertion)> ExecuteInlineAssertionAsync<T>(
        T actualValue,
        string label,
        Func<IAssertionSource<T>, Assertion<T>?> assertion)
    {
        var source = new ValueAssertion<T>(actualValue, label);
        var resultingAssertion = assertion(source);

        if (resultingAssertion == null)
        {
            return (AssertionResult.Passed, null);
        }

        try
        {
            await resultingAssertion.AssertAsync();
            return (AssertionResult.Passed, resultingAssertion);
        }
        catch (Exception ex)
        {
            // The caller shows the expectation of the inner assertion as its own.
            var message = (ex as AssertionException)?.Failure ?? ex.Message;
            return (AssertionResult.Failed(message, AssertionException.GetCause(ex)), resultingAssertion);
        }
    }
}
