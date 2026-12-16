namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for And and Or chains dropping the exception of their source: the combined failure was a new
/// exception with only the message, while a single assertion keeps the exception as its inner exception.
/// </summary>
public class Combined_Failure_Inner_Exception_Tests
{
    private static async Task<int> ThrowingInt()
    {
        await Task.Yield();
        throw new InvalidOperationException("no connection");
    }

    private static async Task<AssertionException> Failure(Func<Task> assertion, bool insideMultiple)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(async () =>
        {
            using (insideMultiple ? Assert.Multiple() : null)
            {
                await assertion();
            }
        });

        return exception!;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Or_Keeps_The_Exception(bool insideMultiple)
    {
        var failure = await Failure(
            async () => await Assert.That(ThrowingInt).IsBetween(0, 1).Or.IsBetween(0, 2).Or.IsEqualTo(3), insideMultiple);

        await Assert.That(failure.Message).Contains("or to be 3");
        await Assert.That(failure.InnerException).IsTypeOf<InvalidOperationException>();
    }

    // A type check takes the thrown exception as its value, so its own failure has no inner exception.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Or_Keeps_The_Exception_When_Only_The_First_Side_Has_It(bool insideMultiple)
    {
        var failure = await Failure(
            async () => await Assert.That(ThrowingInt).IsEqualTo(1).Or.IsAssignableTo<string>(), insideMultiple);

        await Assert.That(failure.Message).Contains("or to be assignable to String");
        await Assert.That(failure.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task And_Keeps_The_Exception_When_The_First_Side_Fails(bool insideMultiple)
    {
        var failure = await Failure(
            async () => await Assert.That(ThrowingInt).IsBetween(0, 1).And.IsBetween(0, 2), insideMultiple);

        await Assert.That(failure.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task And_Keeps_The_Exception_When_The_Second_Side_Fails(bool insideMultiple)
    {
        var text = "abc";

        var failure = await Failure(
            async () => await Assert.That(text).IsNotEmpty().And.WhenParsedInto<int>().IsEqualTo(1), insideMultiple);

        await Assert.That(failure.Message).Contains("and to be 1");
        await Assert.That(failure.InnerException).IsTypeOf<FormatException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Or_Member_Keeps_The_Exception(bool insideMultiple)
    {
        var failure = await Failure(
            async () => await Assert.That(ThrowingInt).IsEqualTo(1).Or.Member(x => x.ToString(), text => text.IsEqualTo("a")),
            insideMultiple);

        await Assert.That(failure.Message).Contains("Both conditions failed");
        await Assert.That(failure.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Or_Member_Keeps_An_Exception_Thrown_By_A_Predicate(bool insideMultiple)
    {
        var value = "abc";

        var failure = await Failure(
            async () => await Assert.That(value).Satisfies(text => int.Parse(text!) == 1).Or.Member(x => x.Length, length => length.IsEqualTo(9)),
            insideMultiple);

        await Assert.That(failure.Message).Contains("Both conditions failed");
        await Assert.That(failure.InnerException).IsTypeOf<FormatException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Value_That_Does_Not_Match_Leaves_No_Inner_Exception(bool insideMultiple)
    {
        var value = 5;

        var or = await Failure(async () => await Assert.That(value).IsEqualTo(1).Or.IsEqualTo(2), insideMultiple);
        var and = await Failure(async () => await Assert.That(value).IsEqualTo(5).And.IsEqualTo(2), insideMultiple);

        await Assert.That(or.InnerException).IsNull();
        await Assert.That(and.InnerException).IsNull();
    }
}
