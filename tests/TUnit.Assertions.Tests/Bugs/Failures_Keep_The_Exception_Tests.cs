using System.Net.Http;
using TUnit.Assertions.Attributes;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for failures that named an unexpected exception only in their message: generated assertions,
/// ThrowsNothing, the synchronous Assert.Throws and Assert.ThrowsExactly, string Length with an inline assertion and
/// WhenParsedInto. The exception is now the inner exception, so its message and stack trace are reported.
/// </summary>
public class Failures_Keep_The_Exception_Tests
{
    private static void Throwing() => throw new InvalidOperationException("no connection");

    private static async Task ThrowingAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("no connection");
    }

    private static async Task<T> ThrowingValue<T>()
    {
        await ThrowingAsync();
        return default!;
    }

    private static async Task AssertKeepsTheException(Func<Task> assertion)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);

        await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
        await Assert.That(exception.InnerException!.StackTrace).Contains(nameof(Throwing));
    }

    private static Task AssertKeepsTheException(Action assertion)
    {
        return AssertKeepsTheException(() =>
        {
            assertion();
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task Generated_From_A_Method()
    {
        await AssertKeepsTheException(async () => await Assert.That(ThrowingValue<HttpResponseMessage>).IsOk());
    }

    [Test]
    public async Task Generated_From_An_Async_Method()
    {
        await AssertKeepsTheException(async () => await Assert.That(ThrowingValue<int>).IsEvenNumber());
    }

    [Test]
    public async Task Generated_From_An_Existing_Member()
    {
        await AssertKeepsTheException(async () => await Assert.That(ThrowingValue<double>).IsPositiveInfinity());
    }

    [Test]
    public async Task ThrowsNothing()
    {
        await AssertKeepsTheException(async () => await Assert.That(Throwing).ThrowsNothing());
        await AssertKeepsTheException(async () => await Assert.That(ThrowingAsync).ThrowsNothing());
        await AssertKeepsTheException(async () => await Assert.That(ThrowingValue<int>).ThrowsNothing());
    }

    [Test]
    public async Task Assert_Throws_Another_Exception()
    {
        await AssertKeepsTheException(() => { Assert.Throws<ArgumentException>(Throwing); });
        await AssertKeepsTheException(() => { Assert.Throws(typeof(ArgumentException), Throwing); });
        await AssertKeepsTheException(() => { Assert.Throws<ArgumentException>("name", Throwing); });
    }

    [Test]
    public async Task Assert_ThrowsExactly_Another_Exception()
    {
        await AssertKeepsTheException(() => { Assert.ThrowsExactly<ArgumentException>(Throwing); });
        await AssertKeepsTheException(() => { Assert.ThrowsExactly<ArgumentException>("name", Throwing); });
    }

    [Test]
    public async Task String_Length_With_An_Inline_Assertion()
    {
        await AssertKeepsTheException(async () =>
            await Assert.That(ThrowingValue<string>).Length(length => length.IsEqualTo(1)));
        await AssertKeepsTheException(async () =>
            await Assert.That("abc").Length(length => length.Satisfies(_ => { Throwing(); return true; })));

        var mismatch = await Assert.ThrowsAsync<AssertionException>(async () =>
            await Assert.That("abc").Length(length => length.IsEqualTo(1)));
        await Assert.That(mismatch!.InnerException).IsNull();
    }

    [Test]
    public async Task WhenParsedInto()
    {
        await AssertKeepsTheException(async () => await Assert.That(ThrowingValue<string>).WhenParsedInto<int>());
    }

    // The failure for "nothing was thrown" was caught by the method that threw it, and reported as another exception.
    [Test]
    public async Task Assert_Throws_Reports_That_Nothing_Was_Thrown()
    {
        var generic = Assert.Throws<AssertionException>(() => Assert.Throws<ArgumentException>(() => { }));
        var byType = Assert.Throws<AssertionException>(() => Assert.Throws(typeof(ArgumentException), () => { }));
        var exactly = Assert.Throws<AssertionException>(() => Assert.ThrowsExactly<ArgumentException>(() => { }));

        await Assert.That(generic.Message).IsEqualTo("Expected ArgumentException but no exception was thrown");
        await Assert.That(byType.Message).IsEqualTo("Expected ArgumentException but no exception was thrown");
        await Assert.That(exactly.Message).IsEqualTo("Expected exactly ArgumentException but no exception was thrown");
        await Assert.That(generic.InnerException).IsNull();
    }

    [Test]
    public async Task Assert_Throws_AssertionException_Fails_When_Nothing_Was_Thrown()
    {
        // Not Assert.Throws: that is the method under test.
        await Assert.That(() => { Assert.Throws<AssertionException>(() => { }); }).Throws<AssertionException>();
        await Assert.That(() => { Assert.Throws(typeof(AssertionException), () => { }); }).Throws<AssertionException>();
        await Assert.That(() => { Assert.ThrowsExactly<AssertionException>(() => { }); }).Throws<AssertionException>();
    }

    [Test]
    public async Task Assert_Throws_AssertionException_Returns_The_One_That_Was_Thrown()
    {
        var thrown = new AssertionException("failed");

        await Assert.That(Assert.Throws<AssertionException>(() => throw thrown)).IsSameReferenceAs(thrown);
        await Assert.That(Assert.Throws(typeof(AssertionException), () => throw thrown)).IsSameReferenceAs(thrown);
        await Assert.That(Assert.ThrowsExactly<AssertionException>(() => throw thrown)).IsSameReferenceAs(thrown);
    }
}

public static partial class FailuresKeepTheExceptionAssertionExtensions
{
    [GenerateAssertion(ExpectationMessage = "to be an even number")]
    public static async Task<bool> IsEvenNumber(this int value)
    {
        await Task.Yield();
        return value % 2 == 0;
    }
}
