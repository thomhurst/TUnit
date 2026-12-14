using System.Globalization;
using TUnit.Assertions.Conditions;
using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Tests;

/// <summary>
/// An And/Or link must keep its meaning when the next step is <c>WhenParsedInto</c> or <c>HasProperty</c>, as it does
/// when the next assertion maps the context. Both ran the previous assertion as plain pre-work, so <c>Or</c> behaved
/// like <c>And</c>.
/// </summary>
public class AndOrIntoParseAndPropertyTests
{
    private const string Text = "123";

    private enum Combiner
    {
        And,
        Or,
    }

    private delegate Task SecondPart(IAssertionSource<string> source, int value);

    private static readonly bool[] Bools = [false, true];
    private static readonly Combiner[] Combiners = [Combiner.And, Combiner.Or];

    private static readonly ChainWidget Widget = new() { Kind = "a", Size = 1 };

    [Test]
    public async Task Or_Into_WhenParsedInto_Passes_When_Only_The_Parsed_Value_Passes()
    {
        await Assert.That(Text).IsEmpty().Or.WhenParsedInto<int>().IsEqualTo(123);
    }

    [Test]
    public async Task WhenParsedInto_Matches_A_Plain_Map_For_Every_Outcome()
    {
        await AssertMatchesReferenceAsync(
            static async (source, value) => await source.WhenParsedInto<int>().IsEqualTo(value),
            static async (source, value) => await source.Mapped(static text => int.Parse(text!, CultureInfo.InvariantCulture)).IsEqualTo(value),
            passingValue: 123,
            failingValue: 9);
    }

    [Test]
    public async Task WhenParsedInto_Awaited_Directly_Combines_With_The_Previous_Assertion()
    {
        var parsed = await Assert.That(Text).IsEmpty().Or.WhenParsedInto<int>();

        await Assert.That(parsed).IsEqualTo(123);
        await Assert.That(async () => await Assert.That("abc").IsEmpty().Or.WhenParsedInto<int>())
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be empty");
    }

    [Test]
    public async Task Link_Carried_Through_WhenParsedInto_And_A_Further_Map_Combines_With_The_Previous_Assertion()
    {
        await Assert.That(Text).IsEmpty().Or.WhenParsedInto<int>().Mapped(static value => value).IsEqualTo(123);
        await Assert.That(Text).IsEmpty().Or.Mapped(static text => text).WhenParsedInto<int>().IsEqualTo(123);

        await Assert.That(async () => await Assert.That(Text).IsEmpty().And.WhenParsedInto<int>().Mapped(static value => value).IsEqualTo(123))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be empty");
        await Assert.That(async () => await Assert.That(Text).IsEmpty().And.Mapped(static text => text).WhenParsedInto<int>().IsEqualTo(123))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be empty");
    }

    [Test]
    public async Task Built_In_Maps_After_WhenParsedInto_Combine_With_The_Previous_Assertion()
    {
        await Assert.That(Text).IsEmpty().Or.WhenParsedInto<int>().IsTypeOf<int>();
        await Assert.That("2020-01-02").IsEmpty().Or.WhenParsedInto<DateTime>().HasProperty(x => x.Year).IsEqualTo(2020);

        await Assert.That(async () => await Assert.That(Text).IsEmpty().And.WhenParsedInto<int>().IsTypeOf<int>())
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be empty");
        await Assert.That(async () => await Assert.That("2020-01-02").IsEmpty().And.WhenParsedInto<DateTime>().HasProperty(x => x.Year).IsEqualTo(2020))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be empty");
    }

    [Test]
    public async Task Mixing_And_With_Or_After_WhenParsedInto_Throws_Like_After_A_Map()
    {
#pragma warning disable TUnitAssertions0001 // Mixing And with Or is the point of this test
        await Assert.That(async () => await Assert.That(Text).IsNotEmpty().And.WhenParsedInto<int>().IsGreaterThan(5).Or.IsEqualTo(1))
            .Throws<MixedAndOrAssertionsException>();
        await Assert.That(async () => await Assert.That(Text).IsEmpty().Or.WhenParsedInto<int>().IsGreaterThan(5).And.IsEqualTo(123))
            .Throws<MixedAndOrAssertionsException>();
#pragma warning restore TUnitAssertions0001
    }

    [Test]
    public async Task Or_Into_HasProperty_Passes_When_Only_The_Property_Passes()
    {
        await Assert.That("abc").IsEmpty().Or.HasProperty(x => x.Length).IsEqualTo(3);
    }

    [Test]
    public async Task HasProperty_Matches_A_Plain_Map_For_Every_Outcome()
    {
        await AssertMatchesReferenceAsync(
            static async (source, value) => await source.HasProperty(x => x.Length).IsEqualTo(value),
            static async (source, value) => await source.HasLengthViaMap(value),
            passingValue: 3,
            failingValue: 9);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Or_Into_HasProperty_Passes_And_Runs_The_Previous_Assertion_Once(bool insideMultiple)
    {
        var counter = new CheckCounter();

        var outcome = await OutcomeAsync(
            async () => await Assert.That(Widget).IsCounted(counter, passes: false).Or.HasProperty(x => x.Size).IsEqualTo(1),
            insideMultiple);

        await Assert.That(outcome).IsNull();
        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task HasProperty_Then_HasProperty_After_A_Link_Runs_Each_Check_Once(bool insideMultiple)
    {
        var counter = new CheckCounter();

        var outcome = await OutcomeAsync(
            async () => await Assert.That(Widget).IsCounted(counter, passes: true)
                .And.HasProperty(x => x.Kind).IsEqualTo("a").HasProperty(x => x.Size).IsEqualTo(9),
            insideMultiple);

        await Assert.That(counter.Checks).IsEqualTo(1);
        await Assert.That(outcome).IsNotNull();
        await Assert.That(outcome!.Split("to be equal to 9").Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task And_Into_HasProperty_Checks_The_Previous_Assertion_First_And_Reports_Once()
    {
        var multiple = await OutcomeAsync(
            async () => await Assert.That("abc").IsNotEmpty().And.HasProperty(x => x.Length).IsEqualTo(9),
            insideMultiple: true);

        await Assert.That(multiple).IsNotNull();
        await Assert.That(multiple!.Split("to be equal to 9").Length - 1).IsEqualTo(1);
        await Assert.That(async () => await Assert.That("abc").IsEqualTo("xyz").And.HasProperty(x => x.Length).IsEqualTo(9))
            .Throws<AssertionException>()
            .And.HasMessageContaining("xyz");
    }

    [Test]
    public async Task Null_Check_Before_HasProperty_Keeps_Its_Meaning()
    {
        ChainWidget? nothing = null;

        await Assert.That(nothing).IsNull().Or.HasProperty(x => x!.Size).IsEqualTo(1);

        await Assert.That(async () => await Assert.That(nothing).IsNotNull().And.HasProperty(x => x!.Size).IsEqualTo(1))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to not be null");
    }

    [Test]
    public async Task Previous_Assertion_Runs_Before_The_Property_Is_Read()
    {
        var capture = new KindCapture();

        await Assert.That(Widget).CapturesKind(capture).And.HasProperty(x => capture.Kind).IsEqualTo("a");
    }

    [Test]
    public async Task Link_Carried_Through_A_Map_And_HasProperty_Combines_With_The_Previous_Assertion()
    {
        await Assert.That(Widget).HasKind("z").Or.ViaMappedSource().HasProperty(x => x.Size).IsEqualTo(1);

        await Assert.That(async () => await Assert.That(Widget).HasKind("z").And.ViaMappedSource().HasProperty(x => x.Size).IsEqualTo(1))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to have kind z");
    }

    [Test]
    public async Task HasProperty_Keeps_Its_Or_When_The_Chain_Continues_On_The_Object()
    {
        await Assert.That("abc").IsEmpty().Or.HasProperty(x => x.Length).IsEqualTo(3).IsNotEmpty();

        await Assert.That(async () => await Assert.That("").IsEmpty().Or.HasProperty(x => x.Length).IsEqualTo(5).IsNotEmpty())
            .Throws<AssertionException>()
            .And.HasMessageContaining("to not be null or empty");
    }

    [Test]
    public async Task Assertion_After_HasProperty_Is_Not_Another_Alternative_To_The_Chain_Before_It()
    {
        // The Or chain up to the property check runs first. What follows on the object must still be checked
        // rather than pass because IsEmpty passed.
        await Assert.That(async () => await Assert.That("").IsEmpty().Or.IsNotNull().Or.HasProperty(x => x.Length).IsEqualTo(0).IsNotTypeOf<string>())
            .Throws<AssertionException>()
            .And.HasMessageContaining("to not be of type String");
        await Assert.That(async () => await Assert.That("").IsEmpty().Or.HasProperty(x => x.Length).IsEqualTo(0).IsNotEmpty())
            .Throws<AssertionException>()
            .And.HasMessageContaining("to not be null or empty");
    }

    [Test]
    public async Task Because_On_The_Previous_Assertion_Stays_In_The_Combined_Expectation()
    {
        var parsed = await Assert.That(async () =>
                await Assert.That(Text).IsNotEmpty().Because("ids are never blank").And.WhenParsedInto<int>().IsEqualTo(9))
            .Throws<AssertionException>();
        var property = await Assert.That(async () =>
                await Assert.That(Text).IsNotEmpty().Because("ids are never blank").And.HasProperty(x => x.Length).IsEqualTo(9))
            .Throws<AssertionException>();

        await Assert.That(parsed!.Message.NormalizeLineEndings())
            .Contains("because ids are never blank\n\tand ");
        await Assert.That(property!.Message.NormalizeLineEndings())
            .Contains("because ids are never blank\n\tand to be equal to 9\nbut ");
    }

    [Test]
    public async Task Drill_Ins_After_A_Link_Still_Run_The_Previous_Assertion_First()
    {
        List<int> single = [7];
        Dictionary<string, int> map = new() { ["k"] = 1 };

        // The item and the value only exist once the assertions before them passed, so those run first on their own
        // and the message is not combined.
        var item = await Assert.That(async () => await Assert.That(single).IsNotEmpty().And.HasSingleItem().Item.IsEqualTo(8))
            .Throws<AssertionException>();
        var value = await Assert.That(async () => await Assert.That(map).IsNotEmpty().And.ContainsKey("k").And.Value.IsEqualTo(2))
            .Throws<AssertionException>();

        await Assert.That(item!.Message.NormalizeLineEndings()).StartsWith("Expected to be 8\nbut ");
        await Assert.That(value!.Message.NormalizeLineEndings()).StartsWith("Expected to be 2\nbut ");
    }

    private static async Task AssertMatchesReferenceAsync(SecondPart actual, SecondPart reference, int passingValue, int failingValue)
    {
        var cases =
            from insideMultiple in Bools
            from combiner in Combiners
            from firstPasses in Bools
            from secondPasses in Bools
            select (insideMultiple, combiner, firstPasses, secondPasses);

        List<string> mismatches = [];
        foreach (var (insideMultiple, combiner, firstPasses, secondPasses) in cases)
        {
            var expected = firstPasses ? Text : "124";
            var value = secondPasses ? passingValue : failingValue;

            var referenceOutcome = await OutcomeAsync(
                async () => await reference(Continue(First(Assert.That(Text), expected), combiner), value),
                insideMultiple);
            var actualOutcome = await OutcomeAsync(
                async () => await actual(Continue(First(Assert.That(Text), expected), combiner), value),
                insideMultiple);

            var shouldPass = combiner == Combiner.And ? firstPasses && secondPasses : firstPasses || secondPasses;

            if (actualOutcome != referenceOutcome || (actualOutcome is null) != shouldPass)
            {
                mismatches.Add(
                    $"multiple={insideMultiple} {combiner} {firstPasses}/{secondPasses}: "
                    + $"expected [{referenceOutcome ?? "pass"}] but was [{actualOutcome ?? "pass"}]");
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    private static Assertion<string> First(IAssertionSource<string> source, string expected) => source.IsEqualTo(expected);

    private static IAssertionSource<string> Continue(Assertion<string> assertion, Combiner combiner)
        => combiner == Combiner.And ? assertion.And : assertion.Or;

    /// <summary>
    /// Returns <see langword="null"/> when the chain passes, otherwise the failure message without
    /// its call-site lines, which differ between the forms compared by design.
    /// </summary>
    private static async Task<string?> OutcomeAsync(Func<Task> chain, bool insideMultiple)
    {
        try
        {
            if (insideMultiple)
            {
                using (Assert.Multiple())
                {
                    await chain();
                }
            }
            else
            {
                await chain();
            }

            return null;
        }
        catch (AssertionException exception)
        {
            var lines = exception.Message.NormalizeLineEndings().Split('\n')
                .Where(line => !line.StartsWith("at Assert.That(", StringComparison.Ordinal));
            return string.Join(" | ", lines);
        }
    }
}

/// <summary>
/// Plain maps that <c>WhenParsedInto</c> and <c>HasProperty</c> must match.
/// </summary>
public static class AndOrIntoParseAndPropertyAssertions
{
    /// <summary>
    /// Maps the context with a plain <c>Map</c>.
    /// </summary>
    public static MappedValueSource<TTo> Mapped<TFrom, TTo>(this IAssertionSource<TFrom> source, Func<TFrom?, TTo?> mapper)
    {
        source.Context.ExpressionBuilder.Append(".Mapped()");
        return new MappedValueSource<TTo>(source.Context.Map<TTo>(mapper));
    }

    /// <summary>
    /// The plain-map twin of <c>HasProperty(x => x.Length).IsEqualTo(length)</c>, with the same expectation.
    /// </summary>
    public static EqualsAssertion<int> HasLengthViaMap(this IAssertionSource<string> source, int length)
    {
        source.Context.ExpressionBuilder.Append($".HasLengthViaMap({length})");
        return new EqualsAssertion<int>(source.Context.Map<int>(static text => text?.Length ?? 0), length);
    }
}

public sealed class MappedValueSource<TValue> : ValueAssertion<TValue>
{
    public MappedValueSource(AssertionContext<TValue> context)
        : base(context)
    {
    }
}
