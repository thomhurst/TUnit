namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for failure messages with a wrong, missing or doubled text.
/// </summary>
public class Failure_Message_Wording_Tests
{
    private static async Task AssertMessage(Func<Task> assertion, string expected)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);

        await Assert.That(exception!.Message.NormalizeLineEndings()).StartsWith(expected.NormalizeLineEndings() + "\n\nat ");
    }

    // The chain put the failure under its own expectation by cutting the message at the first "but ".
    [Test]
    public async Task Chain_With_But_In_The_Expectation()
    {
        await AssertMessage(
            async () => await Assert.That("all").IsNotEmpty().And.IsEqualTo("all but one"),
            "Expected to not be null or empty\n\tand to be equal to \"all but one\"\nbut received \"all\"");

        await AssertMessage(
            async () => await Assert.That("all").IsEqualTo("one but last").Or.IsEqualTo("all but one"),
            "Expected to be equal to \"one but last\"\n\tor to be equal to \"all but one\"\nbut received \"all\"");

        await AssertMessage(
            async () => await Assert.That("all").IsNotEmpty().And.IsNotNull().And.IsEqualTo("all but one"),
            "Expected to not be null or empty\n\tand to not be null\n\tand to be equal to \"all but one\"\nbut received \"all\"");
    }

    [Test]
    public async Task Chain_With_But_In_The_Failure()
    {
        int[] numbers = [1, 2, 3];

        await AssertMessage(
            async () => await Assert.That(numbers).IsNotEmpty().And.IsEquivalentTo([1, 2, 3, 4]),
            "Expected to not be empty\n\tand to be equivalent to [1, 2, 3, 4]\nbut collection has 3 items but expected 4");

        await AssertMessage(
            async () => await Assert.That(numbers).IsEmpty().Or.IsEquivalentTo([1, 2, 3, 4]),
            "Expected to be empty\n\tor to be equivalent to [1, 2, 3, 4]\nbut collection has 3 items but expected 4");
    }

    [Test]
    public async Task Chain_With_But_In_The_Expectation_Inside_Multiple()
    {
        await AssertMessage(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That("all").IsNotEmpty().And.IsEqualTo("all but one");
                }
            },
            "Expected to not be null or empty\n\tand to be equal to \"all but one\"\nbut received \"all\"");

        await AssertMessage(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That("all").IsEqualTo("all but one").And.IsNotEmpty();
                }
            },
            "Expected to be equal to \"all but one\"\n\tand to not be null or empty\nbut received \"all\"");

        await AssertMessage(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That("all").IsEqualTo("one but last").Or.IsEqualTo("all but one");
                }
            },
            "Expected to be equal to \"one but last\"\n\tor to be equal to \"all but one\"\nbut received \"all\"");
    }

    [Test]
    public async Task Chain_Shows_Every_Reason()
    {
        await AssertMessage(
            async () => await Assert.That(5).IsGreaterThan(1).And.IsLessThan(3).Because("all but one are small"),
            "Expected to be greater than 1\n\tand to be less than 3, because all but one are small\nbut received 5");

        await AssertMessage(
            async () => await Assert.That(5).IsEqualTo(1).Because("one").Or.IsEqualTo(2).Because("because two"),
            "Expected to be 1, because one\n\tor to be 2, because two\nbut found 5");

        await AssertMessage(
            async () => await Assert.That(5).IsGreaterThan(1).Because("one").And.IsLessThan(9).Because("two").And.IsEqualTo(6).Because("three"),
            "Expected to be greater than 1, because one\n\tand to be less than 9, because two\n\tand to be 6, because three\nbut found 5");
    }

    // A failure without an expectation of its own stays as it is, also when its text has "but ", and keeps its stack trace.
    [Test]
    public async Task Chain_Keeps_A_Failure_Without_An_Expectation()
    {
        var and = await Assert.ThrowsAsync<AssertionException>(async () =>
            await Assert.That(5).IsGreaterThan(1).And.Satisfies(_ => FailWithBut()));
        var or = await Assert.ThrowsAsync<AssertionException>(async () =>
            await Assert.That(5).IsLessThan(1).Or.Satisfies(_ => FailWithBut()));

        await Assert.That(and!.Message).IsEqualTo("everything but this");
        await Assert.That(and.StackTrace!).Contains(nameof(FailWithBut));
        await Assert.That(or!.Message).IsEqualTo("everything but this");
        await Assert.That(or.StackTrace!).Contains(nameof(FailWithBut));
    }

    private static bool FailWithBut()
    {
        Assert.Fail("everything but this");
        return true;
    }
}
