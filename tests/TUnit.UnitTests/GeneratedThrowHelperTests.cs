using TUnit.Core.Helpers;

namespace TUnit.UnitTests;

/// <summary>
/// The argument-count messages are observable behaviour: users read them in a failure report and
/// assert on them in their own tests, and reflection mode produces the same text from
/// <c>ReflectionTestDataCollector</c>. These tests pin the text byte for byte, including the
/// singular form at one argument, so that moving the construction out of the generated code into
/// this helper cannot change what a user sees.
/// </summary>
public class GeneratedThrowHelperTests
{
    [Test]
    [Arguments(0, 1, "Expected exactly 0 arguments, but got 1")]
    [Arguments(1, 0, "Expected exactly 1 argument, but got 0")]
    [Arguments(1, 2, "Expected exactly 1 argument, but got 2")]
    [Arguments(2, 1, "Expected exactly 2 arguments, but got 1")]
    [Arguments(10, 11, "Expected exactly 10 arguments, but got 11")]
    public async Task ArgumentCount_Message(int expected, int actual, string message)
    {
        var exception = GeneratedThrowHelper.ArgumentCount(expected, actual);

        await Assert.That(exception).IsTypeOf<ArgumentException>();
        await Assert.That(exception.Message).IsEqualTo(message);
    }

    [Test]
    [Arguments(1, 0, "Expected at least 1 argument, but got 0")]
    [Arguments(2, 1, "Expected at least 2 arguments, but got 1")]
    public async Task ArgumentCountAtLeast_Message(int minimum, int actual, string message)
    {
        var exception = GeneratedThrowHelper.ArgumentCountAtLeast(minimum, actual);

        await Assert.That(exception).IsTypeOf<ArgumentException>();
        await Assert.That(exception.Message).IsEqualTo(message);
    }

    [Test]
    [Arguments(1, 2, 3, "Expected between 1 and 2 arguments, but got 3")]
    [Arguments(0, 1, 2, "Expected between 0 and 1 arguments, but got 2")]
    public async Task ArgumentCountBetween_Message(int minimum, int maximum, int actual, string message)
    {
        var exception = GeneratedThrowHelper.ArgumentCountBetween(minimum, maximum, actual);

        await Assert.That(exception).IsTypeOf<ArgumentException>();
        await Assert.That(exception.Message).IsEqualTo(message);
    }

    /// <summary>
    /// The helper returns the exception instead of throwing it, so the <c>throw</c> stays in the
    /// generated invoker and the stack trace a user sees starts there, exactly as it did when the
    /// generated code built the message itself.
    /// </summary>
    [Test]
    public async Task Helper_Returns_The_Exception_Without_A_Stack_Trace()
    {
        var exception = GeneratedThrowHelper.ArgumentCount(2, 1);

        await Assert.That(exception.StackTrace).IsNull();
    }
}
