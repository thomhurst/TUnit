namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for string IsEqualTo, DateTime EqualsExact and IsBetween ignoring the exception of their source:
/// they checked the default value it leaves, so they passed when that default was expected, and hid the exception
/// otherwise.
/// </summary>
public class Comparisons_On_Throwing_Source_Tests
{
    private static async Task<string?> ThrowingString()
    {
        await Task.Yield();
        throw new InvalidOperationException("no connection");
    }

    private static async Task<int> ThrowingInt()
    {
        await Task.Yield();
        throw new InvalidOperationException("no connection");
    }

    private static async Task<DateTime> ThrowingDateTime()
    {
        await Task.Yield();
        throw new InvalidOperationException("no connection");
    }

    private static async Task AssertNamesTheException(Func<Task> assertion)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);

        await Assert.That(exception!.Message).Contains("threw InvalidOperationException");
        await Assert.That(exception.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task String_IsEqualTo_Null_Fails()
    {
        await AssertNamesTheException(async () => await Assert.That(ThrowingString).IsEqualTo((string?) null));
    }

    [Test]
    public async Task String_IsEqualTo_Value_Names_The_Exception()
    {
        await AssertNamesTheException(async () => await Assert.That(ThrowingString).IsEqualTo("ready"));
    }

    [Test]
    public async Task String_IsEqualTo_Empty_WithNullAndEmptyEquality_Fails()
    {
        await AssertNamesTheException(async () =>
            await Assert.That(ThrowingString).IsEqualTo("").WithNullAndEmptyEquality());
    }

    [Test]
    public async Task String_IsEqualTo_Null_With_Comparer_Fails()
    {
        await AssertNamesTheException(async () =>
            await Assert.That(ThrowingString).IsEqualTo((string?) null, StringComparer.OrdinalIgnoreCase));
    }

    [Test]
    public async Task String_IsEqualTo_Null_After_Failed_IsTypeOf_Fails()
    {
        object value = 5;

        await Assert.ThrowsAsync<AssertionException>(async () =>
            await Assert.That(value).IsTypeOf<string>().Or.IsEqualTo((string?) null));
    }

    [Test]
    public async Task DateTime_EqualsExact_Default_Fails()
    {
        await AssertNamesTheException(async () => await Assert.That(ThrowingDateTime).EqualsExact(default));
    }

    [Test]
    public async Task DateTime_EqualsExact_Value_Names_The_Exception()
    {
        await AssertNamesTheException(async () =>
            await Assert.That(ThrowingDateTime).EqualsExact(new DateTime(2026, 1, 2)));
    }

    [Test]
    public async Task IsBetween_Range_With_Default_Fails()
    {
        await AssertNamesTheException(async () => await Assert.That(ThrowingInt).IsBetween(0, 100));
    }

    [Test]
    public async Task IsBetween_Range_Without_Default_Names_The_Exception()
    {
        await AssertNamesTheException(async () => await Assert.That(ThrowingInt).IsBetween(1, 100));
    }

    [Test]
    public async Task IsBetween_On_Reference_Type_Names_The_Exception()
    {
        await AssertNamesTheException(async () => await Assert.That(ThrowingString).IsBetween("a", "z"));
    }

    [Test]
    public async Task Sources_That_Return_The_Default_Still_Pass()
    {
        await Assert.That(() => Task.FromResult<string?>(null)).IsEqualTo((string?) null);
        await Assert.That(() => Task.FromResult<string?>(null)).IsEqualTo("").WithNullAndEmptyEquality();
        await Assert.That(() => Task.FromResult(default(DateTime))).EqualsExact(default);
        await Assert.That(() => Task.FromResult(0)).IsBetween(0, 100);
    }
}
