using System.Globalization;
using TUnit.Assertions.Extensions;

namespace TUnit.Assertions.Tests;

public class TimeToleranceAssertionTests
{
    private static readonly DateTime Noon = new(2026, 3, 14, 12, 0, 0, DateTimeKind.Utc);

    // ==========================================
    // The case tolerance exists for: a timestamp the test did not choose
    // ==========================================

    [Test]
    public async Task DateTime_IsCloseTo_Timestamp_Produced_By_System_Under_Test_Passes()
    {
        var clock = new FixedClock(new DateTimeOffset(Noon.AddMilliseconds(535)));
        var log = new EventLog(clock);

        var recorded = log.Record();

        await Assert.That(recorded).IsCloseTo(clock.GetUtcNow().UtcDateTime, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task DateTime_IsEqualTo_Rejects_Timestamp_Produced_By_System_Under_Test()
    {
        // Without a tolerance the same timestamp fails, because the system under test rounded it.
        var clock = new FixedClock(new DateTimeOffset(Noon.AddMilliseconds(535)));
        var log = new EventLog(clock);

        var recorded = log.Record();

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(recorded).IsEqualTo(clock.GetUtcNow().UtcDateTime));
    }

    // ==========================================
    // IsCloseTo tests - DateTime
    // ==========================================

    [Test]
    public async Task DateTime_IsCloseTo_Within_Tolerance_Passes()
    {
        await Assert.That(Noon.AddMilliseconds(250)).IsCloseTo(Noon, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task DateTime_IsCloseTo_At_Boundary_Passes()
    {
        // The comparison is inclusive: exactly one tolerance apart is still close.
        await Assert.That(Noon.AddSeconds(1)).IsCloseTo(Noon, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task DateTime_IsCloseTo_One_Tick_Past_Boundary_Fails()
    {
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddSeconds(1).AddTicks(1)).IsCloseTo(Noon, TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task DateTime_IsCloseTo_Outside_Tolerance_Fails()
    {
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddMinutes(5)).IsCloseTo(Noon, TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task DateTime_IsCloseTo_Earlier_Value_Passes()
    {
        await Assert.That(Noon.AddMilliseconds(-250)).IsCloseTo(Noon, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task DateTime_IsCloseTo_Zero_Tolerance_Behaves_As_Equality()
    {
        await Assert.That(Noon).IsCloseTo(Noon, TimeSpan.Zero);

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddTicks(1)).IsCloseTo(Noon, TimeSpan.Zero));
    }

    [Test]
    public async Task DateTime_IsCloseTo_Is_Symmetric()
    {
        var earlier = Noon;
        var later = Noon.AddMilliseconds(400);

        await Assert.That(earlier).IsCloseTo(later, TimeSpan.FromSeconds(1));
        await Assert.That(later).IsCloseTo(earlier, TimeSpan.FromSeconds(1));

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(earlier).IsCloseTo(later, TimeSpan.FromMilliseconds(100)));
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(later).IsCloseTo(earlier, TimeSpan.FromMilliseconds(100)));
    }

    [Test]
    public async Task DateTime_IsCloseTo_Ignores_Kind()
    {
        // DateTime subtraction subtracts tick counts and never consults Kind, so two values with the
        // same wall-clock reading are zero apart even when they are labelled as different kinds and
        // therefore name different instants. This matches DateTime's own operators and IsEqualTo.
        var utc = DateTime.SpecifyKind(Noon, DateTimeKind.Utc);
        var local = DateTime.SpecifyKind(Noon, DateTimeKind.Local);
        var unspecified = DateTime.SpecifyKind(Noon, DateTimeKind.Unspecified);

        await Assert.That(utc).IsCloseTo(local, TimeSpan.Zero);
        await Assert.That(utc).IsCloseTo(unspecified, TimeSpan.Zero);
    }

    // ==========================================
    // IsCloseTo tests - DateTimeOffset
    // ==========================================

    [Test]
    public async Task DateTimeOffset_IsCloseTo_Same_Instant_In_Different_Offsets_Passes()
    {
        // 12:00 UTC and 14:00+02:00 are the same instant, so they are zero apart.
        var utc = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        var berlin = new DateTimeOffset(2026, 3, 14, 14, 0, 0, TimeSpan.FromHours(2));

        await Assert.That(utc).IsCloseTo(berlin, TimeSpan.Zero);
        await Assert.That(berlin).IsCloseTo(utc, TimeSpan.Zero);
    }

    [Test]
    public async Task DateTimeOffset_IsCloseTo_Same_Reading_In_Different_Offsets_Fails()
    {
        // The same reading in two offsets is two hours apart, which no small tolerance covers.
        var utc = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        var berlin = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.FromHours(2));

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(utc).IsCloseTo(berlin, TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task DateTimeOffset_IsCloseTo_Within_Tolerance_Passes()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

        await Assert.That(expected.AddMilliseconds(750)).IsCloseTo(expected, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task DateTimeOffset_IsCloseTo_Outside_Tolerance_Fails()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(expected.AddSeconds(30)).IsCloseTo(expected, TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task DateTimeOffset_IsCloseTo_Is_Symmetric()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        var later = expected.AddMilliseconds(400);

        await Assert.That(expected).IsCloseTo(later, TimeSpan.FromSeconds(1));
        await Assert.That(later).IsCloseTo(expected, TimeSpan.FromSeconds(1));
    }

    // ==========================================
    // IsCloseTo tests - TimeSpan
    // ==========================================

    [Test]
    public async Task TimeSpan_IsCloseTo_Within_Tolerance_Passes()
    {
        var measured = TimeSpan.FromMilliseconds(1_040);

        await Assert.That(measured).IsCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Outside_Tolerance_Fails()
    {
        var measured = TimeSpan.FromMilliseconds(1_400);

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(measured).IsCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50)));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Negative_Durations_Pass()
    {
        await Assert.That(TimeSpan.FromMinutes(-5).Add(TimeSpan.FromSeconds(1)))
            .IsCloseTo(TimeSpan.FromMinutes(-5), TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Zero_Tolerance_Behaves_As_Equality()
    {
        await Assert.That(TimeSpan.FromSeconds(1)).IsCloseTo(TimeSpan.FromSeconds(1), TimeSpan.Zero);

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(TimeSpan.FromSeconds(1).Add(TimeSpan.FromTicks(1)))
                .IsCloseTo(TimeSpan.FromSeconds(1), TimeSpan.Zero));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Is_Symmetric()
    {
        var shorter = TimeSpan.FromSeconds(1);
        var longer = TimeSpan.FromMilliseconds(1_040);

        await Assert.That(shorter).IsCloseTo(longer, TimeSpan.FromMilliseconds(50));
        await Assert.That(longer).IsCloseTo(shorter, TimeSpan.FromMilliseconds(50));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_MinValue_Against_Itself_Passes()
    {
        // TimeSpan.MinValue has no positive counterpart, so Duration() on the difference would throw.
        await Assert.That(TimeSpan.MinValue).IsCloseTo(TimeSpan.MinValue, TimeSpan.Zero);
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Extreme_Values_Fail_Without_Overflowing()
    {
        // The difference is larger than TimeSpan.MaxValue, so subtracting the two would overflow.
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(TimeSpan.MaxValue).IsCloseTo(TimeSpan.MinValue, TimeSpan.FromDays(1)));

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(TimeSpan.MinValue).IsCloseTo(TimeSpan.Zero, TimeSpan.FromDays(1)));
    }

    [Test]
    public async Task TimeSpan_IsNotCloseTo_Extreme_Values_Pass_Without_Overflowing()
    {
        await Assert.That(TimeSpan.MaxValue).IsNotCloseTo(TimeSpan.MinValue, TimeSpan.FromDays(1));
        await Assert.That(TimeSpan.MinValue).IsNotCloseTo(TimeSpan.Zero, TimeSpan.FromDays(1));
    }

    // ==========================================
    // IsNotCloseTo
    // ==========================================

    [Test]
    public async Task DateTime_IsNotCloseTo_Outside_Tolerance_Passes()
    {
        await Assert.That(Noon.AddMinutes(5)).IsNotCloseTo(Noon, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task DateTime_IsNotCloseTo_Within_Tolerance_Fails()
    {
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddMilliseconds(250)).IsNotCloseTo(Noon, TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task DateTime_IsNotCloseTo_At_Boundary_Fails()
    {
        // The boundary belongs to IsCloseTo, so the two assertions never both pass or both fail.
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddSeconds(1)).IsNotCloseTo(Noon, TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task DateTimeOffset_IsNotCloseTo_Outside_Tolerance_Passes()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

        await Assert.That(expected.AddHours(1)).IsNotCloseTo(expected, TimeSpan.FromMinutes(1));
    }

    [Test]
    public async Task DateTimeOffset_IsNotCloseTo_Same_Instant_In_Different_Offsets_Fails()
    {
        var utc = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
        var berlin = new DateTimeOffset(2026, 3, 14, 14, 0, 0, TimeSpan.FromHours(2));

        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(utc).IsNotCloseTo(berlin, TimeSpan.Zero));
    }

    [Test]
    public async Task TimeSpan_IsNotCloseTo_Outside_Tolerance_Passes()
    {
        await Assert.That(TimeSpan.FromMilliseconds(1_400))
            .IsNotCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
    }

    [Test]
    public async Task TimeSpan_IsNotCloseTo_Within_Tolerance_Fails()
    {
        await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(TimeSpan.FromMilliseconds(1_040))
                .IsNotCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50)));
    }

    // ==========================================
    // Chaining
    // ==========================================

    [Test]
    public async Task DateTime_IsCloseTo_Chains_With_And()
    {
        var recorded = Noon.AddMilliseconds(250);

        await Assert.That(recorded)
            .IsCloseTo(Noon, TimeSpan.FromSeconds(1))
            .And.IsNotCloseTo(Noon.AddHours(1), TimeSpan.FromMinutes(1));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Chains_With_Or()
    {
        var measured = TimeSpan.FromMilliseconds(1_040);

        await Assert.That(measured)
            .IsCloseTo(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50))
            .Or.IsCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
    }

    // ==========================================
    // Negative tolerance
    // ==========================================

    [Test]
    public async Task DateTime_IsCloseTo_Negative_Tolerance_Throws()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(Noon).IsCloseTo(Noon, TimeSpan.FromSeconds(-1)));
    }

    [Test]
    public async Task DateTime_IsNotCloseTo_Negative_Tolerance_Throws()
    {
        // A negative tolerance would make every value "not close", so the negation rejects it too
        // rather than passing for free.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(Noon).IsNotCloseTo(Noon, TimeSpan.FromSeconds(-1)));
    }

    [Test]
    public async Task DateTimeOffset_IsCloseTo_Negative_Tolerance_Throws()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(expected).IsCloseTo(expected, TimeSpan.FromTicks(-1)));
    }

    [Test]
    public async Task DateTimeOffset_IsNotCloseTo_Negative_Tolerance_Throws()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(expected).IsNotCloseTo(expected, TimeSpan.FromTicks(-1)));
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Negative_Tolerance_Throws()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(TimeSpan.Zero).IsCloseTo(TimeSpan.Zero, TimeSpan.FromSeconds(-1)));
    }

    [Test]
    public async Task TimeSpan_IsNotCloseTo_Negative_Tolerance_Throws()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(TimeSpan.Zero).IsNotCloseTo(TimeSpan.Zero, TimeSpan.FromSeconds(-1)));
    }

    [Test]
    public async Task DateTime_IsCloseTo_Negative_Tolerance_Names_The_Parameter()
    {
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await Assert.That(Noon).IsCloseTo(Noon, TimeSpan.FromSeconds(-1)));

        await Assert.That(exception.ParamName).IsEqualTo("tolerance");
    }

    // ==========================================
    // Failure messages
    // ==========================================

    [Test]
    public async Task DateTime_IsCloseTo_Failure_Message_Reports_The_Difference()
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddSeconds(5)).IsCloseTo(Noon, TimeSpan.FromSeconds(1)));

        await Assert.That(exception.Message).Contains("to be close to");
        await Assert.That(exception.Message).Contains("within tolerance 00:00:01");
        await Assert.That(exception.Message).Contains("which differs by 00:00:05");
    }

    [Test]
    public async Task TimeSpan_IsCloseTo_Failure_Message_Reports_The_Difference_As_A_Duration()
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(TimeSpan.FromMilliseconds(1_400))
                .IsCloseTo(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50)));

        await Assert.That(exception.Message).Contains("which differs by 00:00:00.4000000");
    }

    [Test]
    public async Task DateTime_IsNotCloseTo_Failure_Message_Reports_The_Difference()
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddMilliseconds(250)).IsNotCloseTo(Noon, TimeSpan.FromSeconds(1)));

        await Assert.That(exception.Message).Contains("to not be close to");
        await Assert.That(exception.Message).Contains("which differs by only 00:00:00.2500000");
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>
    /// Stands in for code that stamps its own timestamp and stores it at second precision, as a
    /// database column without a sub-second component would.
    /// </summary>
    private sealed class EventLog
    {
        private readonly TimeProvider _timeProvider;

        public EventLog(TimeProvider timeProvider) => _timeProvider = timeProvider;

        public DateTime Record()
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        }
    }

    // The default DateTime rendering drops sub-second precision, so two values that differ by
    // less than a second would print identically. The found value is rendered round-trip,
    // which keeps the exact timestamp visible next to the exact difference.
    [Test]
    public async Task DateTime_Failure_Message_Shows_The_Found_Value_With_Sub_Second_Precision()
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(Noon.AddMilliseconds(250)).IsCloseTo(Noon, TimeSpan.FromMilliseconds(100)));

        await Assert.That(exception.Message).Contains("found 2026-03-14T12:00:00.2500000Z");
        await Assert.That(exception.Message).Contains("which differs by 00:00:00.2500000");
    }

    [Test]
    public async Task DateTimeOffset_Failure_Message_Shows_The_Found_Value_With_Sub_Second_Precision()
    {
        var noon = new DateTimeOffset(2024, 6, 15, 12, 0, 0, TimeSpan.FromHours(2));

        var exception = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(noon.AddMilliseconds(250)).IsCloseTo(noon, TimeSpan.FromMilliseconds(100)));

        await Assert.That(exception.Message).Contains("found 2024-06-15T12:00:00.2500000+02:00");
    }

    // Both sides share one rendering: were the expected side left at the culture's default, a value
    // 250 ms away could print the same reading as the one it was compared with.
    [Test]
    public async Task DateTime_Failure_Messages_Render_Both_Sides_Round_Trip()
    {
        var actual = Noon.AddMilliseconds(250);

        var close = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(actual).IsCloseTo(Noon, TimeSpan.FromMilliseconds(100)));
        var notClose = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(actual).IsNotCloseTo(Noon, TimeSpan.FromSeconds(1)));

        await Assert.That(NormalizeLineEndings(close.Message)).Contains(
            "to be close to 2026-03-14T12:00:00.0000000Z within tolerance 00:00:00.1000000\n" +
            "but found 2026-03-14T12:00:00.2500000Z, which differs by 00:00:00.2500000");
        await Assert.That(NormalizeLineEndings(notClose.Message)).Contains(
            "to not be close to 2026-03-14T12:00:00.0000000Z within tolerance 00:00:01\n" +
            "but found 2026-03-14T12:00:00.2500000Z, which differs by only 00:00:00.2500000");
    }

    [Test]
    public async Task DateTimeOffset_Failure_Messages_Render_Both_Sides_Round_Trip()
    {
        var expected = new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.FromHours(2));
        var actual = expected.AddMilliseconds(250);

        var close = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(actual).IsCloseTo(expected, TimeSpan.FromMilliseconds(100)));
        var notClose = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(actual).IsNotCloseTo(expected, TimeSpan.FromSeconds(1)));

        await Assert.That(NormalizeLineEndings(close.Message)).Contains(
            "to be close to 2026-03-14T12:00:00.0000000+02:00 within tolerance 00:00:00.1000000\n" +
            "but found 2026-03-14T12:00:00.2500000+02:00, which differs by 00:00:00.2500000");
        await Assert.That(NormalizeLineEndings(notClose.Message)).Contains(
            "to not be close to 2026-03-14T12:00:00.0000000+02:00 within tolerance 00:00:01\n" +
            "but found 2026-03-14T12:00:00.2500000+02:00, which differs by only 00:00:00.2500000");
    }

    [Test]
    public async Task Failure_Messages_Do_Not_Follow_The_Current_Culture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        AssertionException dateTime;
        AssertionException dateTimeOffset;
        AssertionException timeSpan;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var noonOffset = new DateTimeOffset(Noon);
            dateTime = await Assert.ThrowsAsync<AssertionException>(
                async () => await Assert.That(Noon.AddMilliseconds(250)).IsCloseTo(Noon, TimeSpan.FromMilliseconds(100)));
            dateTimeOffset = await Assert.ThrowsAsync<AssertionException>(
                async () => await Assert.That(noonOffset.AddMilliseconds(250)).IsCloseTo(noonOffset, TimeSpan.FromMilliseconds(100)));
            timeSpan = await Assert.ThrowsAsync<AssertionException>(
                async () => await Assert.That(TimeSpan.FromMilliseconds(1_400))
                    .IsCloseTo(TimeSpan.FromMilliseconds(1_500), TimeSpan.FromMilliseconds(50)));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        await Assert.That(dateTime.Message).Contains("to be close to 2026-03-14T12:00:00.0000000Z within");
        await Assert.That(dateTime.Message).Contains("found 2026-03-14T12:00:00.2500000Z,");
        await Assert.That(dateTimeOffset.Message).Contains("to be close to 2026-03-14T12:00:00.0000000+00:00 within");
        await Assert.That(dateTimeOffset.Message).Contains("found 2026-03-14T12:00:00.2500000+00:00,");
        await Assert.That(timeSpan.Message).Contains("to be close to 00:00:01.5000000 within tolerance 00:00:00.0500000");
        await Assert.That(timeSpan.Message).Contains("found 00:00:01.4000000, which differs by 00:00:00.1000000");
    }

    private static string NormalizeLineEndings(string message) => message.Replace("\r\n", "\n");
}
