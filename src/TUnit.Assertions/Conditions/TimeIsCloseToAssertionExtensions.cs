using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Source-generated tolerance assertions for the time types, using [GenerateAssertion] attributes.
/// |actual - expected| &lt;= tolerance, with the tolerance expressed as a TimeSpan.
/// </summary>
// The DateTime and DateTimeOffset messages render both sides round-trip (O): the default format follows
// the current culture and drops sub-second digits, so the two could look equal in a failure. The
// expectation names the generated field, because the generator rewrites only a bare {expected}.
// TimeSpan needs no format: its default is the culture-invariant, tick-precise "c".
internal static class TimeIsCloseToAssertionExtensions
{
    /// <summary>
    /// Asserts that a DateTime is close to an expected value within an absolute tolerance.
    /// The subtraction compares tick counts, so it ignores <see cref="DateTimeKind"/> exactly as
    /// <c>DateTime</c>'s own operators do.
    /// </summary>
    [GenerateAssertion(ExpectationMessage = "to be close to {_expected:O} within tolerance {tolerance}")]
    public static AssertionResult IsCloseTo(this DateTime value, DateTime expected, TimeSpan tolerance)
    {
        EnsureToleranceIsNotNegative(tolerance);

        var difference = (value - expected).Duration();

        return difference <= tolerance
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {value:O}, which differs by {difference}");
    }

    /// <summary>
    /// Asserts that a DateTime is not close to an expected value within an absolute tolerance.
    /// </summary>
    [GenerateAssertion(ExpectationMessage = "to not be close to {_expected:O} within tolerance {tolerance}")]
    public static AssertionResult IsNotCloseTo(this DateTime value, DateTime expected, TimeSpan tolerance)
    {
        EnsureToleranceIsNotNegative(tolerance);

        var difference = (value - expected).Duration();

        return difference > tolerance
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {value:O}, which differs by only {difference}");
    }

    /// <summary>
    /// Asserts that a DateTimeOffset is close to an expected value within an absolute tolerance.
    /// The subtraction compares the two instants, so values in different offsets that name the same
    /// instant are zero apart.
    /// </summary>
    [GenerateAssertion(ExpectationMessage = "to be close to {_expected:O} within tolerance {tolerance}")]
    public static AssertionResult IsCloseTo(this DateTimeOffset value, DateTimeOffset expected, TimeSpan tolerance)
    {
        EnsureToleranceIsNotNegative(tolerance);

        var difference = (value - expected).Duration();

        return difference <= tolerance
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {value:O}, which differs by {difference}");
    }

    /// <summary>
    /// Asserts that a DateTimeOffset is not close to an expected value within an absolute tolerance.
    /// </summary>
    [GenerateAssertion(ExpectationMessage = "to not be close to {_expected:O} within tolerance {tolerance}")]
    public static AssertionResult IsNotCloseTo(this DateTimeOffset value, DateTimeOffset expected, TimeSpan tolerance)
    {
        EnsureToleranceIsNotNegative(tolerance);

        var difference = (value - expected).Duration();

        return difference > tolerance
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {value:O}, which differs by only {difference}");
    }

    /// <summary>
    /// Asserts that a TimeSpan is close to an expected value within an absolute tolerance.
    /// </summary>
    [GenerateAssertion(ExpectationMessage = "to be close to {expected} within tolerance {tolerance}")]
    public static AssertionResult IsCloseTo(this TimeSpan value, TimeSpan expected, TimeSpan tolerance)
    {
        EnsureToleranceIsNotNegative(tolerance);

        var difference = AbsoluteTickDifference(value, expected);

        return difference <= tolerance.Ticks
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {value}, which differs by {FormatTicks(difference)}");
    }

    /// <summary>
    /// Asserts that a TimeSpan is not close to an expected value within an absolute tolerance.
    /// </summary>
    [GenerateAssertion(ExpectationMessage = "to not be close to {expected} within tolerance {tolerance}")]
    public static AssertionResult IsNotCloseTo(this TimeSpan value, TimeSpan expected, TimeSpan tolerance)
    {
        EnsureToleranceIsNotNegative(tolerance);

        var difference = AbsoluteTickDifference(value, expected);

        return difference > tolerance.Ticks
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {value}, which differs by only {FormatTicks(difference)}");
    }

    // The tolerance is validated here rather than around the positive assertion alone, so that
    // IsNotCloseTo rejects a negative tolerance too instead of passing for every value.
    private static void EnsureToleranceIsNotNegative(TimeSpan tolerance)
    {
        if (tolerance < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerance), "Tolerance cannot be negative.");
        }
    }

    // A DateTime or DateTimeOffset difference always fits in a TimeSpan, but two TimeSpan values can
    // be further apart than TimeSpan.MaxValue, and Duration() throws on TimeSpan.MinValue. Widening
    // the tick counts keeps the comparison exact, as the long overload does for numbers.
    private static decimal AbsoluteTickDifference(TimeSpan value, TimeSpan expected)
        => Math.Abs((decimal) value.Ticks - expected.Ticks);

    private static string FormatTicks(decimal ticks)
        => ticks <= long.MaxValue
            ? TimeSpan.FromTicks((long) ticks).ToString()
            : $"{ticks} ticks";
}
