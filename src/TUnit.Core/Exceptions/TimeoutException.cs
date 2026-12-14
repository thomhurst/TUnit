namespace TUnit.Core.Exceptions;

[Obsolete("Catch TestTimeoutException instead.")]
public class TimeoutException : TestTimeoutException
{
    internal TimeoutException(TimeSpan timeSpan) : base(timeSpan)
    {
    }
}

/// <summary>Provides a catchable base for the legacy TUnit.Core.Exceptions.TimeoutException.</summary>
/// <remarks>
/// In TUnit 1.x, tests that exceed a <c>[Timeout]</c> limit still throw
/// <see cref="System.TimeoutException"/>. Catch that type in retry filters and test hooks.
/// </remarks>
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
