namespace TUnit.Core.Exceptions;

[Obsolete("Catch TestTimeoutException instead.")]
public class TimeoutException : TestTimeoutException
{
    internal TimeoutException(TimeSpan timeSpan) : base(timeSpan)
    {
    }
}

/// <summary>Thrown when a test exceeds its time limit.</summary>
public class TestTimeoutException : TUnitException
{
    internal TestTimeoutException(TimeSpan timeSpan) : base(GetMessage(timeSpan))
    {
    }

    private static string GetMessage(TimeSpan timeSpan)
    {
        return $"The test timed out after {timeSpan.TotalMilliseconds} milliseconds";
    }
}
