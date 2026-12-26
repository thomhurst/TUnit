namespace TUnit.Assertions.Exceptions;

public class AssertionException : BaseAssertionException
{
    public AssertionException(string? message) : base(message)
    {
    }

    public AssertionException(string? message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>
    /// The part of the message after the expectation and "but", so an And/Or chain can show it under the expectation of the
    /// whole chain. Null when the message has no expectation of its own.
    /// </summary>
    internal string? Failure { get; private init; }

    internal static AssertionException Create(string message, Exception? innerException, string? failure = null)
        => innerException is null
            ? new AssertionException(message) { Failure = failure }
            : new AssertionException(message, innerException) { Failure = failure };

    internal static AssertionException CreateFromExpectation(string expectation, string failure, Exception? innerException)
    {
        var message = $"""
            Expected {expectation}
            but {failure}
            """;

        return Create(message, innerException, failure);
    }

    /// <summary>
    /// The same failure with the expectation of a whole And/Or chain. A message that was not built from an expectation,
    /// such as one from <c>Assert.Fail</c> inside a predicate, has no expectation to replace and stays as it is.
    /// </summary>
    internal AssertionException WithExpectation(string expectation, Exception? fallbackCause = null)
        => Failure is null ? this : CreateFromExpectation(expectation, Failure, InnerException ?? fallbackCause);

    // An exception that is not an assertion failure, such as one thrown by a predicate, is the cause itself.
    internal static Exception? GetCause(Exception exception)
        => exception is AssertionException ? exception.InnerException : exception;
}
