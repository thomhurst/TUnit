namespace TUnit.Assertions.Exceptions;

public class AssertionException : BaseAssertionException
{
    public AssertionException(string? message) : base(message)
    {
    }

    public AssertionException(string? message, Exception innerException) : base(message, innerException)
    {
    }

    internal static AssertionException Create(string message, Exception? innerException)
        => innerException is null ? new AssertionException(message) : new AssertionException(message, innerException);
}
