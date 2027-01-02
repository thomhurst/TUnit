using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using TUnit.Assertions.Core;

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

    // The failure of a member chain has both failures in it, each with its own "but ".
    [Test]
    public async Task Chain_After_A_Member_Or_Shows_Both_Failures()
    {
        var order = new Order(5);

        var exception = await Assert.ThrowsAsync<AssertionException>(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(order).IsNull().Because("one").Or.Member(x => x.Id, id => id.IsEqualTo(6).Because("two")).And.IsNotNull().Because("three");
            }
        });

        var at = "\n\nat " + exception!.Message.NormalizeLineEndings().Split("\n\nat ")[^1];
        await Assert.That(exception.Message.NormalizeLineEndings()).IsEqualTo(
            "Expected to be null, because one OR to be 6, because two\n\tand to not be null, because three\nbut both conditions failed:\n" +
            $"1) Expected to be null, because one\nbut found Order {{ Id = 5 }}{at}\n" +
            $"2) Expected to be 6, because two\nbut found 5{at}");
    }

    [Test]
    public async Task Chain_Shows_The_Reason_Inside_A_Member_Count_Or_Length()
    {
        var order = new Order(5);
        string[] names = ["a", "b"];

        await AssertMessage(
            async () => await Assert.That(order).IsNull().Or.Member(x => x.Id, id => id.IsEqualTo(6).Because("one")).Or.IsNull().Because("two"),
            "Expected to be null OR to be 6, because one\n\tor to be null, because two\nbut found Order { Id = 5 }");

        await AssertMessage(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That(order).IsNotNull().Because("one").And.Member(x => x.Id, id => id.IsEqualTo(6).Because("two")).And.IsNotNull();
                }
            },
            "Expected to not be null, because one AND to be 6, because two\n\tand to not be null\nbut found 5");

        await AssertMessage(
            async () => await Assert.That(names).Count((IAssertionSource<int> count) => count.IsEqualTo(3).Because("one")),
            "Expected count to be 3, because one\nbut found 2");

        await AssertMessage(
            async () => await Assert.That("ab").Length(length => length.IsEqualTo(3).Because("one")),
            "Expected length to be 3, because one\nbut found 2");
    }

    [Test]
    public async Task Chain_Inside_A_Member_Count_Or_Length_Is_Shown_Whole()
    {
        var order = new Order(5);
        string[] names = ["a", "b"];

        await AssertMessage(
            async () => await Assert.That("ab").Length(length => length.IsEqualTo(1).And.IsEqualTo(2)),
            "Expected length to be 1\n\tand to be 2\nbut found 2");

        await AssertMessage(
            async () => await Assert.That(names).Count((IAssertionSource<int> count) => count.IsEqualTo(1).Because("one").Or.IsEqualTo(3).Because("two")),
            "Expected count to be 1, because one\n\tor to be 3, because two\nbut found 2");

        await AssertMessage(
            async () => await Assert.That(order).IsNull().Or.Member(x => x.Id, id => id.IsEqualTo(1).Or.IsEqualTo(2)).Or.IsNull(),
            "Expected to be null OR to be 1\n\tor to be 2\n\tor to be null\nbut found Order { Id = 5 }");

        await AssertMessage(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That("ab").Length(length => length.IsGreaterThan(1).And.IsLessThan(9)).And.StartsWith("b");
                }
            },
            "Expected length to be greater than 1\n\tand to be less than 9\n\tand to start with \"b\"\nbut received \"ab\"");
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

    // Inlined, it would not be in the stack trace.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool FailWithBut()
    {
        Assert.Fail("everything but this");
        return true;
    }

    [Test]
    public async Task Equivalent_Objects_Show_The_Whole_Source()
    {
        await AssertMessage(
            async () => await Assert.That(GetOrder(5)).IsEquivalentTo(new Order(6)),
            "Expected GetOrder(5) to be equivalent to new Order(6)\nbut Property Id did not match\nExpected: 6\nReceived: 5");

        await AssertMessage(
            async () => await Assert.That(GetOrder(5)).IsNotEquivalentTo(new Order(5)),
            "Expected GetOrder(5) to not be equivalent to new Order(5)\nbut objects are equivalent");
    }

    // The source ended at the first closing bracket, also one of a nested call or inside a string.
    [Test]
    public async Task Equivalent_Objects_Show_A_Source_With_Brackets()
    {
        var name = "a";

        await AssertSource(async () => await Assert.That(GetOrder(Next(4))).IsEquivalentTo(new Order(6)), "GetOrder(Next(4))");
        await AssertSource(async () => await Assert.That(GetOrder(5, ")")).IsEquivalentTo(new Order(6)), "GetOrder(5, \")\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, "\")")).IsEquivalentTo(new Order(6)), "GetOrder(5, \"\\\")\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, @"\")).IsEquivalentTo(new Order(6)), "GetOrder(5, @\"\\\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, @""")")).IsEquivalentTo(new Order(6)), "GetOrder(5, @\"\"\")\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, """a")""")).IsEquivalentTo(new Order(6)), "GetOrder(5, \"\"\"a\")\"\"\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, """a" b(c""")).IsEquivalentTo(new Order(6)), "GetOrder(5, \"\"\"a\" b(c\"\"\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $"{Text(")")})")).IsEquivalentTo(new Order(6)), "GetOrder(5, $\"{Text(\")\")})\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $"{{){name}")).IsEquivalentTo(new Order(6)), "GetOrder(5, $\"{{){name}\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $@"\{name})")).IsEquivalentTo(new Order(6)), "GetOrder(5, $@\"\\{name})\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, @$"\{name})")).IsEquivalentTo(new Order(6)), "GetOrder(5, @$\"\\{name})\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $@"{Text(")")})")).IsEquivalentTo(new Order(6)), "GetOrder(5, $@\"{Text(\")\")})\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, @$"{name}\")).IsEquivalentTo(new Order(6)), "GetOrder(5, @$\"{name}\\\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $"""{Text(""" ) """)})""")).IsEquivalentTo(new Order(6)), "GetOrder(5, $\"\"\"{Text(\"\"\" ) \"\"\")})\"\"\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $$"""{({{Text("""{""")}}}""")).IsEquivalentTo(new Order(6)), "GetOrder(5, $$\"\"\"{({{Text(\"\"\"{\"\"\")}}}\"\"\")");
        await AssertSource(async () => await Assert.That(name == "a" ? GetOrder(id: 5) : GetOrder(6)).IsEquivalentTo(new Order(6)), "name == \"a\" ? GetOrder(id: 5) : GetOrder(6)");
        await AssertSource(async () => await Assert.That(GetOrder(5, $"{Text(text: "})")}")).IsEquivalentTo(new Order(6)), "GetOrder(5, $\"{Text(text: \"})\")}\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $"{name:(}")).IsEquivalentTo(new Order(6)), "GetOrder(5, $\"{name:(}\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, $$"""{{name:(}}""")).IsEquivalentTo(new Order(6)), "GetOrder(5, $$\"\"\"{{name:(}}\"\"\")");
        await AssertSource(async () => await Assert.That(GetOrder(5, ')', '\'', '"')).IsEquivalentTo(new Order(6)), "GetOrder(5, ')', '\\'', '\"')");
        await AssertSource(async () => await Assert.That(new[] { GetOrder(5) }[0]).IsEquivalentTo(new Order(6)), "new[] { GetOrder(5) }[0]");
    }

    // A comment is not code: its quote has no end, and the message must still be the failure.
    [Test]
    public async Task Equivalent_Objects_With_A_Quote_In_A_Comment()
    {
        await AssertSource(async () => await Assert.That(GetOrder(5 /* it's five */)).IsEquivalentTo(new Order(6)), "value");
    }

    private static Task AssertSource(Func<Task> assertion, string source) => AssertMessage(
        assertion,
        $"Expected {source} to be equivalent to new Order(6)\nbut Property Id did not match\nExpected: 6\nReceived: 5");

    [Test]
    public async Task DateTime_Within()
    {
        var actual = new DateTime(2026, 1, 1);
        var expected = new DateTime(2026, 1, 2);
        var tolerance = TimeSpan.FromHours(1);

        await AssertMessage(
            async () => await Assert.That(actual).IsEqualTo(expected).Within(tolerance),
            $"Expected to be within 01:00:00 of {expected}\nbut found {actual}, which differs by 1.00:00:00");
    }

    [Test]
    public async Task DateTime_EqualsExact()
    {
        await AssertMessage(
            async () => await Assert.That(new DateTime(2026, 1, 1)).EqualsExact(new DateTime(2026, 1, 2)),
            "Expected to exactly equal 2026-01-02T00:00:00.0000000\nbut received 2026-01-01T00:00:00.0000000");
    }

    // The text depended on the name of the variable: "regex" gave another one than "pattern".
    [Test]
    public async Task Matches_Shows_The_Pattern()
    {
        var pattern = "^b";
        var regex = new Regex("^b");

        await AssertMessage(async () => await Assert.That("abc").Matches(pattern), "Expected to match pattern \"^b\"\nbut received \"abc\"");
        await AssertMessage(async () => await Assert.That("abc").Matches(regex), "Expected to match pattern \"^b\"\nbut received \"abc\"");
        await AssertMessage(
            async () => await Assert.That("bcd").DoesNotMatch(regex),
            "Expected to not match pattern \"^b\"\nbut received \"bcd\" which matches the pattern \"^b\"");
    }

    [Test]
    public async Task WithParameterName_On_Another_Exception()
    {
        await AssertMessage(
            async () => await Assert.That(() => throw new InvalidOperationException()).Throws<InvalidOperationException>().WithParameterName("p"),
            "Expected ArgumentException to have parameter name \"p\"\nbut InvalidOperationException has no parameter name");
    }

    private static int Next(int number) => number + 1;

    private static string Text(string text) => text;

    private static Order GetOrder(int id, params object[] _) => new(id);

    private sealed record Order(int Id);
}
