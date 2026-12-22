using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Conditions;
using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Tests;

/// <summary>
/// An And/Or chain must behave the same when the next assertion maps the context first, as the
/// generated assertions on a non-sealed receiver do (<c>source.Context.Map&lt;T&gt;(...)</c>).
/// The mapped assertion used to run the previous one as plain pre-work, so <c>Or</c> behaved like
/// <c>And</c> and <c>And</c> lost the combined expectation text.
/// </summary>
public class AndOrAcrossMappedContextTests
{
    private enum Combiner
    {
        And,
        Or,
    }

    private delegate Assertion<ChainWidget> FirstAssertion(IAssertionSource<ChainWidget> source, bool passes);

    private delegate Assertion<ChainWidget> SizeAssertion(IAssertionSource<ChainWidget> source, int size);

    private static readonly ChainWidget Widget = new() { Kind = "a", Size = 1 };

    private static readonly bool[] Bools = [false, true];
    private static readonly Combiner[] Combiners = [Combiner.And, Combiner.Or];

    private static readonly (string Name, FirstAssertion Assertion)[] FirstForms =
    [
        ("generated first", static (source, passes) => source.HasKind(passes ? "a" : "z")),
        ("unmapped first", static (source, passes) => source.HasKindUnmapped(passes ? "a" : "z")),
        ("built-in first", static (source, passes) => source.IsSameReferenceAs(passes ? Widget : new ChainWidget())),
    ];

    private static readonly SizeAssertion Unmapped = static (source, size) => source.HasSizeUnmapped(size);
    private static readonly SizeAssertion Generated = static (source, size) => source.HasSize(size);
    private static readonly SizeAssertion HandWritten = static (source, size) => source.HasSizeViaMap(size);

    [Test]
    public async Task Or_Into_Generated_Http_Assertion_Passes_When_Only_Second_Passes()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Created);

        await Assert.That(response).IsOk().Or.IsCreated();
    }

    [Test]
    public async Task Or_Into_Generated_Http_Assertion_Passes_When_Only_First_Passes()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Created);

        var result = await Assert.That(response).IsCreated().Or.IsOk();

        await Assert.That(result).IsSameReferenceAs(response);
    }

    [Test]
    public async Task And_Into_Generated_Http_Assertion_Reports_Combined_Expectation()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Created);

        var exception = await Assert.That(async () => await Assert.That(response).IsCreated().And.IsOk())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have status code 201 Created\n\tand to have status code 200 OK\nbut ");
    }

    [Test]
    public async Task Or_Into_Mapped_Assertion_Inside_Assert_Multiple_Passes_When_One_Side_Passes()
    {
        using (Assert.Multiple())
        {
            await Assert.That(Widget).HasKind("a").Or.HasSize(9);
            await Assert.That(Widget).HasKind("z").Or.HasSize(1);
            await Assert.That(Widget).HasKind("z").Or.HasSizeViaMap(1);
        }
    }

    [Test]
    public async Task Generated_Map_Matches_Unmapped_Chain_For_Every_Outcome()
    {
        await AssertTwoPartChainsMatchUnmappedAsync(Generated);
    }

    [Test]
    public async Task HandWritten_Map_Matches_Unmapped_Chain_For_Every_Outcome()
    {
        await AssertTwoPartChainsMatchUnmappedAsync(HandWritten);
    }

    [Test]
    public async Task HandWritten_Map_To_Another_Type_Combines_With_Previous_Assertion()
    {
        await Assert.That(Widget).HasKind("z").Or.HasSizeOf(1);
        await Assert.That(Widget).HasKind("a").Or.HasSizeOf(9);

        var exception = await Assert.That(async () => await Assert.That(Widget).HasKind("a").And.HasSizeOf(9))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind a\n\tand to be equal to 9\nbut ");
    }

    [Test]
    public async Task Because_On_The_Previous_Assertion_Stays_In_The_Combined_Expectation()
    {
        var expected = await OutcomeAsync(
            async () => await Assert.That(Widget).HasKind("a").Because("kinds matter").And.HasSizeUnmapped(9),
            insideMultiple: false);
        var actual = await OutcomeAsync(
            async () => await Assert.That(Widget).HasKind("a").Because("kinds matter").And.HasSize(9),
            insideMultiple: false);

        await Assert.That(actual).IsEqualTo(expected);
        await Assert.That(expected).Contains("to have kind a, because kinds matter | \tand to have size 9");
    }

    [Test]
    public async Task Matches_Modifiers_Keep_The_Link_To_The_Previous_Assertion()
    {
        await Assert.That("abc").IsEmpty().Or.Matches("B").IgnoringCase();

        await Assert.That(async () => await Assert.That("abc").IsEmpty().And.Matches("B").WithOptions(RegexOptions.IgnoreCase))
            .Throws<AssertionException>();
    }

    [Test]
    public async Task Three_Part_Chains_Mixing_Mapped_And_Unmapped_Parts_Match_Unmapped_Chain()
    {
        (string Name, SizeAssertion Second, SizeAssertion Third)[] shapes =
        [
            ("generated then unmapped", Generated, Unmapped),
            ("unmapped then generated", Unmapped, Generated),
            ("generated then hand-written", Generated, HandWritten),
        ];

        var cases =
            from shape in shapes
            from insideMultiple in Bools
            from combiner in Combiners
            from firstPasses in Bools
            from secondPasses in Bools
            from thirdPasses in Bools
            select (shape.Name, shape.Second, shape.Third, insideMultiple, combiner, firstPasses, secondPasses, thirdPasses);

        List<string> mismatches = [];
        foreach (var (name, second, third, insideMultiple, combiner, firstPasses, secondPasses, thirdPasses) in cases)
        {
            var kind = firstPasses ? "a" : "z";
            var secondSize = secondPasses ? 1 : 9;
            var thirdSize = thirdPasses ? 1 : 8;

            var expected = await OutcomeAsync(
                () => ThreePartChainAsync(combiner, kind, Unmapped, secondSize, Unmapped, thirdSize),
                insideMultiple);
            var actual = await OutcomeAsync(
                () => ThreePartChainAsync(combiner, kind, second, secondSize, third, thirdSize),
                insideMultiple);

            var shouldPass = combiner == Combiner.And
                ? firstPasses && secondPasses && thirdPasses
                : firstPasses || secondPasses || thirdPasses;

            if (actual != expected || (actual is null) != shouldPass)
            {
                mismatches.Add(
                    $"{name} multiple={insideMultiple} {combiner} {firstPasses}/{secondPasses}/{thirdPasses}: expected [{expected ?? "pass"}] but was [{actual ?? "pass"}]");
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    [Test]
    public async Task Mixing_And_With_Or_Across_A_Mapped_Part_Throws_Like_Unmapped_Chain()
    {
#pragma warning disable TUnitAssertions0001 // Mixing And with Or is the point of this test
        await Assert.That(async () => await Assert.That(Widget).HasKind("a").And.HasSizeUnmapped(1).Or.HasSizeUnmapped(2))
            .Throws<MixedAndOrAssertionsException>();
        await Assert.That(async () => await Assert.That(Widget).HasKind("a").And.HasSize(1).Or.HasSizeUnmapped(2))
            .Throws<MixedAndOrAssertionsException>();
        await Assert.That(async () => await Assert.That(Widget).HasKind("a").Or.HasSizeViaMap(1).And.HasSize(2))
            .Throws<MixedAndOrAssertionsException>();
#pragma warning restore TUnitAssertions0001
    }

    [Test]
    public async Task Awaited_Value_Inside_Assert_Multiple_Matches_The_Value_Outside()
    {
        object value = "x";
        string? typedAnd;
        string? typedOr;
        int length;
        List<ChainWidget?> widgets = [];

        using (Assert.Multiple())
        {
            typedAnd = await Assert.That(value).IsNotNull().And.IsTypeOf<string>();
            typedOr = await Assert.That(value).IsNull().Or.IsTypeOf<string>();
            length = await Assert.That("abc").IsNotNull().And.Length().IsEqualTo(3);
            widgets.Add(await Assert.That(Widget).HasKind("a").And.HasSize(1));
            widgets.Add(await Assert.That(Widget).HasKind("a").Or.HasSize(9));
            widgets.Add(await Assert.That(Widget).HasKind("z").Or.HasSize(1));
            widgets.Add(await Assert.That(Widget).HasKindUnmapped("a").And.HasSizeUnmapped(1));
            widgets.Add(await Assert.That(Widget).HasKindUnmapped("a").Or.HasSizeUnmapped(9));
            widgets.Add(await Assert.That(Widget).HasKindUnmapped("z").Or.HasSizeUnmapped(1));
        }

        await Assert.That(typedAnd).IsEqualTo("x");
        await Assert.That(typedOr).IsEqualTo("x");
        await Assert.That(length).IsEqualTo(3);
        await Assert.That(widgets.Count(widget => ReferenceEquals(widget, Widget))).IsEqualTo(6);
    }

    [Test]
    public async Task HasProperty_After_And_Runs_The_Previous_Assertion_Once()
    {
        var passing = new CheckCounter();
        await Assert.That(Widget).IsCounted(passing, passes: true).And.HasProperty(x => x.Size).IsEqualTo(1);

        var failing = new CheckCounter();
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(Widget).IsCounted(failing, passes: false).And.HasProperty(x => x.Size).IsEqualTo(1);
            }
        }).Throws<AssertionException>();

        await Assert.That(passing.Checks).IsEqualTo(1);
        await Assert.That(failing.Checks).IsEqualTo(1);
        await Assert.That(exception!.Message.Split("to be counted").Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task Assertion_After_HasProperty_Is_Not_Another_Alternative_To_The_Assertion_Before_A_Map()
    {
        // HasProperty runs the IsEmpty-or-IsNotNull chain as pre-work, so IsNotTypeOf must still be checked
        // rather than pass because IsEmpty passed.
        await Assert.That(async () => await Assert.That("").IsEmpty().Or.IsNotNull().Or.HasProperty(x => x.Length).IsEqualTo(0).IsNotTypeOf<string>())
            .Throws<AssertionException>()
            .And.HasMessageContaining("to not be of type String");
    }

    [Test]
    public async Task Second_HasProperty_Does_Not_Require_The_Assertion_Before_A_Map()
    {
        // HasKindUnmapped fails, but HasSize passes, so the Or chain behind the first HasProperty passes.
        await Assert.That(Widget).HasKindUnmapped("z").Or.HasSize(1).Or.HasProperty(x => x.Kind).IsEqualTo("a").HasProperty(x => x.Size).IsEqualTo(1);
    }

    [Test]
    public async Task Assertion_After_HasProperty_Does_Not_Run_The_Assertion_Before_A_Map_Again()
    {
        var counter = new CheckCounter();

        await Assert.That(Widget).IsCounted(counter, passes: true).And.HasSize(1).And.HasProperty(x => x.Size).IsEqualTo(1).HasSizeUnmapped(1);

        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    public async Task Assertion_After_HasProperty_On_A_Mapped_Source_Does_Not_Run_The_Assertion_Before_A_Map_Again()
    {
        var counter = new CheckCounter();

        await Assert.That(Widget).IsCounted(counter, passes: true).And.ViaMappedSource().HasProperty(x => x.Size).IsEqualTo(1).HasSizeUnmapped(1);

        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    public async Task Assertion_Created_Again_After_A_Further_Link_Keeps_The_Assertion_Before_The_Map()
    {
        // Within creates the last assertion again on the mapped context, after .And/.Or added a link there.
        await Assert.That(async () => await Assert.That(Widget).HasKindUnmapped("z").And.HasSizeViaMap(1).And.HasSizeNearUnmapped(1).Within(0))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to have kind z");
        await Assert.That(Widget).HasKindUnmapped("a").Or.HasSizeViaMap(9).Or.HasSizeNearUnmapped(9).Within(0);
    }

    [Test]
    public async Task Assertion_Created_Again_After_A_Further_Link_Keeps_The_Assertion_In_The_Middle()
    {
        // Only the middle assertion decides the outcome: the one the further .And/.Or linked to.
        await Assert.That(async () => await Assert.That(Widget).HasKindUnmapped("a").And.HasSizeViaMap(9).And.HasSizeNearUnmapped(1).Within(0))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to have size 9");
        await Assert.That(Widget).HasKindUnmapped("z").Or.HasSizeViaMap(1).Or.HasSizeNearUnmapped(9).Within(0);
    }

    [Test]
    public async Task Pre_Work_Queued_Before_A_Map_Fails_The_Chain_Outside_An_Or_Across_The_Map()
    {
        Dictionary<string, int> ints = new() { ["a"] = 1 };
        Dictionary<string, string> texts = new() { ["a"] = "1" };

        await Assert.That(async () => await Assert.That(ints).ContainsKey("x").And.Value.IsGreaterThan(5).Or.IsEqualTo(0L))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to contain key");
        await Assert.That(async () => await Assert.That(texts).ContainsKey("x").And.Value.WhenParsedInto<int>().IsGreaterThan(5).Or.IsEqualTo(1L))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to contain key");
        await Assert.That(async () => await Assert.That(Widget).HasProperty(x => x.Size).IsEqualTo(2).HasKindUnmapped("z").Or.HasSize(1))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be equal to 2");
        await Assert.That(async () => await Assert.That(Widget).HasKind("a").And.HasProperty(x => x.Size).IsEqualTo(2).HasKindUnmapped("a").Or.HasSize(1))
            .Throws<AssertionException>()
            .And.HasMessageContaining("to be equal to 2");
    }

    [Test]
    public async Task Pre_Work_Queued_Before_A_Map_Reports_Its_Own_Failure_Inside_Assert_Multiple()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(Widget).HasProperty(x => x.Size).IsEqualTo(2).HasKindUnmapped("a").And.HasSize(1);
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("to be equal to 2").And.DoesNotContain("to have kind a");
    }

    [Test]
    public async Task Each_Assertion_Created_Again_After_A_Further_Link_Runs_The_Whole_Chain()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                // Two assertions are built on one link before either is awaited: that is the case under test.
#pragma warning disable TUnitAssertions0002
                var sizeNear = Assert.That(Widget).HasKindUnmapped("z").Or.HasSizeViaMap(9).Or.HasSizeNearUnmapped(7);
                var tooStrict = sizeNear.Within(0);
#pragma warning restore TUnitAssertions0002
                await sizeNear.Within(9);
                await tooStrict;
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind z\n\tor to have size 9\n\tor to have size 7 within 0\nbut ");
    }

    [Test]
    public async Task Member_On_A_Mapped_Source_Continued_As_An_Assertion_Runs_The_Assertion_Before_The_Map_Once()
    {
        var counter = new CheckCounter();

        await ((Assertion<ChainWidget>)Assert.That(Widget).IsCounted(counter, passes: true).And.ViaMappedSource().Member(x => x.Size, size => size.IsEqualTo(1)))
            .And.HasSizeUnmapped(1);

        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    public async Task Member_Continued_As_An_Assertion_Does_Not_Run_The_Assertion_Before_A_Map_Again()
    {
        var counter = new CheckCounter();

        await ((Assertion<ChainWidget>)Assert.That(Widget).IsCounted(counter, passes: true).And.HasSize(1).And.Member(x => x.Size, size => size.IsEqualTo(1)))
            .And.HasSizeUnmapped(1);

        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    public async Task Assertion_Created_Again_On_The_Mapped_Context_Keeps_The_Link()
    {
        await Assert.That(async () => await Assert.That(Widget).HasKind("z").And.HasSizeNear(1).Within(1))
            .Throws<AssertionException>();
        await Assert.That(Widget).HasKind("z").Or.HasSizeNear(1).Within(1);
        await Assert.That(async () => await Assert.That(Widget).HasKind("z").Or.HasSizeNear(5).Within(1))
            .Throws<AssertionException>();
    }

    [Test]
    public async Task Each_Assertion_Taking_The_Same_Mapped_Link_Runs_The_Previous_Assertion()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                // Two assertions are built on one link before either is awaited: that is the case under test.
#pragma warning disable TUnitAssertions0002
                var sizeNear = Assert.That(Widget).HasKind("z").Or.HasSizeNear(7);
                var tooStrict = sizeNear.Within(0);
#pragma warning restore TUnitAssertions0002
                await sizeNear.Within(9);
                await tooStrict;
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind z\n\tor to have size 7 within 0\nbut ");
    }

    [Test]
    public async Task Each_Assertion_Taking_A_Link_Carried_Over_Two_Maps_Runs_The_Previous_Assertion()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                // Two assertions are built on one link before either is awaited: that is the case under test.
#pragma warning disable TUnitAssertions0002
                var sizeNear = Assert.That(Widget).HasKind("z").Or.HasSizeNearViaTwoMaps(7);
                var tooStrict = sizeNear.Within(0);
#pragma warning restore TUnitAssertions0002
                await sizeNear.Within(9);
                await tooStrict;
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind z\n\tor to have size 7 within 0\nbut ");
    }

    [Test]
    public async Task Each_Assertion_Taking_A_Chain_Carried_Over_A_Map_Runs_The_Whole_Chain()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                // Two assertions are built on one link before either is awaited: that is the case under test.
#pragma warning disable TUnitAssertions0002
                var sizeNear = Assert.That(Widget).HasKind("z").Or.HasSize(9).Or.HasSizeNear(7);
                var tooStrict = sizeNear.Within(0);
#pragma warning restore TUnitAssertions0002
                await sizeNear.Within(9);
                await tooStrict;
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind z\n\tor to have size 9\n\tor to have size 7 within 0\nbut ");
    }

    [Test]
    public async Task Async_Map_Combines_With_Previous_Assertion()
    {
        await Assert.That(Widget).HasKind("z").Or.HasSizeViaAsyncMap(1);
        await Assert.That(Widget).HasKind("a").Or.HasSizeViaAsyncMap(9);

        var exception = await Assert.That(async () => await Assert.That(Widget).HasKind("a").And.HasSizeViaAsyncMap(9))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind a\n\tand to have size 9\nbut ");
    }

    [Test]
    public async Task Two_Maps_In_A_Row_Combine_With_Previous_Assertion()
    {
        await Assert.That(Widget).HasKind("z").Or.HasSizeViaTwoMaps(1);
        await Assert.That(Widget).HasKind("a").Or.HasSizeViaTwoMaps(9);

        var exception = await Assert.That(async () => await Assert.That(Widget).HasKind("a").And.HasSizeViaTwoMaps(9))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings())
            .Contains("Expected to have kind a\n\tand to be equal to 9\nbut ");
    }

    [Test]
    public async Task Previous_Assertion_Runs_Before_The_Mapped_Value_Is_Read()
    {
        var capture = new KindCapture();

        await Assert.That(Widget).CapturesKind(capture).And.HasCapturedKind(capture, "a");
    }

    [Test]
    public async Task Previous_Assertion_Runs_Before_The_Mapped_Value_Is_Read_Inside_Member()
    {
        var capture = new KindCapture();
        var counter = new CheckCounter();

        await Assert.That(Widget).Member(x => x, widget => widget.IsCounted(counter, passes: true).And.CapturesKind(capture).And.HasCapturedKind(capture, "a"));

        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    public async Task Member_Result_Reused_In_Two_Chains_Runs_Its_Check_Each_Time()
    {
        await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
#pragma warning disable TUnitAssertions0002
                var member = Assert.That("abc").Member(x => x.Length, length => length.IsEqualTo(4));
#pragma warning restore TUnitAssertions0002
                await member.Or.IsEqualTo("abc");
                await member.Or.IsEqualTo("xyz");
            }
        }).Throws<AssertionException>();
    }

    [Test]
    public async Task Drill_Ins_Keep_Running_The_Previous_Assertion_First()
    {
        List<int> single = [7];
        List<int> two = [1, 2];
        Dictionary<string, int> map = new() { ["k"] = 1 };

        var item = await Assert.That(async () => await Assert.That(single).HasSingleItem().Item.IsEqualTo(8))
            .Throws<AssertionException>();
        var value = await Assert.That(async () => await Assert.That(map).ContainsKey("k").And.Value.IsEqualTo(2))
            .Throws<AssertionException>();
        var missingItem = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(two).HasSingleItem().Item.IsEqualTo(8);
            }
        }).Throws<AssertionException>();

        // The previous assertion ran on its own as pre-work, so the messages are not combined,
        // and inside Assert.Multiple the item assertion is skipped once HasSingleItem fails.
        await Assert.That(item!.Message.NormalizeLineEndings()).StartsWith("Expected to be 8\nbut ");
        await Assert.That(value!.Message.NormalizeLineEndings()).StartsWith("Expected to be 2\nbut ");
        await Assert.That(missingItem!.Message.NormalizeLineEndings()).StartsWith("Expected to have exactly one item\nbut ");
        await Assert.That(missingItem.Message).DoesNotContain("to be 8");
    }

    [Test]
    public async Task Failed_Item_Check_Inside_Assert_Multiple_Skips_The_Linked_Assertion_Before_HasProperty()
    {
        List<ChainWidget> none = [];
        var counter = new CheckCounter();

        // IsCounted would read the item that is not there, so it is skipped with the rest of the item's chain.
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(none).HasSingleItem().Item.IsCounted(counter, passes: true)
                    .And.HasProperty(x => x.Size).IsEqualTo(1).HasSizeUnmapped(1);
            }
        }).Throws<AssertionException>();

        await Assert.That(counter.Checks).IsEqualTo(0);
        await Assert.That(exception!.Message).Contains("exactly one item").And.DoesNotContain("to be counted");
    }

    [Test]
    public async Task Failed_Item_Check_Outside_Assert_Multiple_Skips_The_Linked_Assertion_Before_HasProperty()
    {
        List<ChainWidget> none = [];
        var counter = new CheckCounter();

        await Assert.That(async () => await Assert.That(none).HasSingleItem().Item.IsCounted(counter, passes: true)
                .And.HasProperty(x => x.Size).IsEqualTo(1).HasSizeUnmapped(1))
            .Throws<AssertionException>()
            .And.HasMessageContaining("exactly one item");

        await Assert.That(counter.Checks).IsEqualTo(0);
    }

    [Test]
    public async Task Failed_Outer_Item_Check_Inside_Assert_Multiple_Skips_The_Inner_Item_Check()
    {
        List<List<int>> none = [];

        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(none).HasSingleItem().Item.HasSingleItem().Item.IsEqualTo(5);
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message.Split("Expected to have exactly one item").Length - 1).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Passing_Item_Check_Still_Runs_The_Linked_Assertion_Before_HasProperty(bool insideMultiple)
    {
        List<ChainWidget> one = [Widget];
        var counter = new CheckCounter();

        var outcome = await OutcomeAsync(
            async () => await Assert.That(one).HasSingleItem().Item.IsCounted(counter, passes: true)
                .And.HasProperty(x => x.Size).IsEqualTo(1).HasSizeUnmapped(1),
            insideMultiple);

        await Assert.That(outcome).IsNull();
        await Assert.That(counter.Checks).IsEqualTo(1);
    }

    [Test]
    public async Task Failed_Key_Check_Skips_The_Linked_Assertion_Like_Item()
    {
        // The .Value drill-in skips what follows a failed ContainsKey inside Assert.Multiple, as .Item does after a
        // failed HasSingleItem: there is no value to check.
        Dictionary<string, ChainWidget> none = [];
        var counter = new CheckCounter();

        await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(none).ContainsKey("k").And.Value.IsCounted(counter, passes: true)
                    .And.HasProperty(x => x.Size).IsEqualTo(1).HasSizeUnmapped(1);
            }
        }).Throws<AssertionException>();

        await Assert.That(counter.Checks).IsEqualTo(0);
    }

    private static async Task AssertTwoPartChainsMatchUnmappedAsync(SizeAssertion mapped)
    {
        var cases =
            from first in FirstForms
            from insideMultiple in Bools
            from combiner in Combiners
            from firstPasses in Bools
            from secondPasses in Bools
            select (first.Name, first.Assertion, insideMultiple, combiner, firstPasses, secondPasses);

        List<string> mismatches = [];
        foreach (var (name, first, insideMultiple, combiner, firstPasses, secondPasses) in cases)
        {
            var size = secondPasses ? 1 : 9;

            var expected = await OutcomeAsync(
                () => TwoPartChainAsync(first, firstPasses, combiner, Unmapped, size),
                insideMultiple);
            var actual = await OutcomeAsync(
                () => TwoPartChainAsync(first, firstPasses, combiner, mapped, size),
                insideMultiple);

            var shouldPass = combiner == Combiner.And ? firstPasses && secondPasses : firstPasses || secondPasses;

            if (actual != expected || (actual is null) != shouldPass)
            {
                mismatches.Add(
                    $"{name} multiple={insideMultiple} {combiner} {firstPasses}/{secondPasses}: expected [{expected ?? "pass"}] but was [{actual ?? "pass"}]");
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    private static async Task TwoPartChainAsync(
        FirstAssertion first, bool firstPasses, Combiner combiner, SizeAssertion second, int size)
    {
        await second(Continue(first(Assert.That(Widget), firstPasses), combiner), size);
    }

    private static async Task ThreePartChainAsync(
        Combiner combiner, string kind, SizeAssertion second, int secondSize, SizeAssertion third, int thirdSize)
    {
        await third(Continue(second(Continue(Assert.That(Widget).HasKind(kind), combiner), secondSize), combiner), thirdSize);
    }

    private static IAssertionSource<ChainWidget> Continue(Assertion<ChainWidget> assertion, Combiner combiner)
        => combiner == Combiner.And ? assertion.And : assertion.Or;

    /// <summary>
    /// Returns <see langword="null"/> when the chain passes, otherwise the failure message without
    /// its call-site lines, which differ between the mapped and unmapped forms by design.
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
/// Not sealed, so the generator emits a covariant receiver that maps the context.
/// </summary>
public class ChainWidget
{
    public string Kind { get; init; } = "";

    public int Size { get; init; }
}

public static partial class ChainWidgetAssertions
{
    [GenerateAssertion(ExpectationMessage = "to have kind {kind}")]
    public static bool HasKind(this ChainWidget widget, string kind) => widget.Kind == kind;

    [GenerateAssertion(ExpectationMessage = "to have size {size}")]
    public static bool HasSize(this ChainWidget widget, int size) => widget.Size == size;
}

/// <summary>
/// Hand-written entry points over the generated assertion classes: one passes the context through,
/// the others map it as extension packages do.
/// </summary>
public static class ChainWidgetHandWrittenAssertions
{
    public static ChainWidget_HasKind_String_Assertion HasKindUnmapped(
        this IAssertionSource<ChainWidget> source,
        string kind,
        [CallerArgumentExpression(nameof(kind))] string? kindExpression = null)
    {
        source.Context.ExpressionBuilder.Append($".HasKindUnmapped({kindExpression})");
        return new ChainWidget_HasKind_String_Assertion(source.Context, kind);
    }

    public static ChainWidget_HasSize_Int_Assertion HasSizeUnmapped(
        this IAssertionSource<ChainWidget> source,
        int size,
        [CallerArgumentExpression(nameof(size))] string? sizeExpression = null)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeUnmapped({sizeExpression})");
        return new ChainWidget_HasSize_Int_Assertion(source.Context, size);
    }

    public static ChainWidget_HasSize_Int_Assertion HasSizeViaMap<TActual>(
        this IAssertionSource<TActual> source,
        int size,
        [CallerArgumentExpression(nameof(size))] string? sizeExpression = null)
        where TActual : ChainWidget
    {
        source.Context.ExpressionBuilder.Append($".HasSizeViaMap({sizeExpression})");
        return new ChainWidget_HasSize_Int_Assertion(source.Context.Map<ChainWidget>(static widget => widget), size);
    }

    public static UnmappedSizeNearAssertion HasSizeNearUnmapped(this IAssertionSource<ChainWidget> source, int size)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeNearUnmapped({size})");
        return new UnmappedSizeNearAssertion(source.Context, size, tolerance: 0);
    }

    public static SizeNearAssertion HasSizeNear(this IAssertionSource<ChainWidget> source, int size)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeNear({size})");
        return new SizeNearAssertion(source.Context.Map<int>(static widget => widget?.Size ?? 0), size, tolerance: 0);
    }

    public static SizeNearAssertion HasSizeNearViaTwoMaps(this IAssertionSource<ChainWidget> source, int size)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeNearViaTwoMaps({size})");
        var mapped = source.Context
            .Map<ChainWidget>(static (ChainWidget? widget) => widget)
            .Map<int>(static widget => widget?.Size ?? 0);
        return new SizeNearAssertion(mapped, size, tolerance: 0);
    }

    public static ChainWidget_HasSize_Int_Assertion HasSizeViaAsyncMap(this IAssertionSource<ChainWidget> source, int size)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeViaAsyncMap({size})");
        return new ChainWidget_HasSize_Int_Assertion(
            source.Context.Map<ChainWidget>(static async widget =>
            {
                await Task.Yield();
                return widget;
            }),
            size);
    }

    public static EqualsAssertion<int> HasSizeViaTwoMaps(this IAssertionSource<ChainWidget> source, int size)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeViaTwoMaps({size})");
        var mapped = source.Context
            .Map<ChainWidget>(static (ChainWidget? widget) => widget)
            .Map<int>(static widget => widget?.Size ?? 0);
        return new EqualsAssertion<int>(mapped, size);
    }

    // Returns a source over a mapped context, as Length() does, so the next call builds on it without a new link.
    public static MappedChainWidgetSource ViaMappedSource(this IAssertionSource<ChainWidget> source)
    {
        source.Context.ExpressionBuilder.Append(".ViaMappedSource()");
        return new MappedChainWidgetSource(source.Context.Map<ChainWidget>(static (ChainWidget? widget) => widget));
    }

    public static CapturingKindAssertion CapturesKind(this IAssertionSource<ChainWidget> source, KindCapture capture)
    {
        source.Context.ExpressionBuilder.Append(".CapturesKind()");
        return new CapturingKindAssertion(source.Context, capture);
    }

    // Reads what the previous assertion captured, as a drill-in does, so it relies on that assertion running first.
    public static EqualsAssertion<string> HasCapturedKind(this IAssertionSource<ChainWidget> source, KindCapture capture, string kind)
    {
        source.Context.ExpressionBuilder.Append($".HasCapturedKind({kind})");
        return new EqualsAssertion<string>(source.Context.Map<string>(_ => capture.Kind), kind);
    }

    public static CountedAssertion IsCounted(this IAssertionSource<ChainWidget> source, CheckCounter counter, bool passes)
    {
        source.Context.ExpressionBuilder.Append(".IsCounted()");
        return new CountedAssertion(source.Context, counter, passes);
    }

    public static EqualsAssertion<int> HasSizeOf(
        this IAssertionSource<ChainWidget> source,
        int size,
        [CallerArgumentExpression(nameof(size))] string? sizeExpression = null)
    {
        source.Context.ExpressionBuilder.Append($".HasSizeOf({sizeExpression})");
        return new EqualsAssertion<int>(source.Context.Map<int>(static widget => widget?.Size ?? 0), size);
    }
}

public sealed class MappedChainWidgetSource : ValueAssertion<ChainWidget>
{
    public MappedChainWidgetSource(AssertionContext<ChainWidget> context)
        : base(context)
    {
    }
}

public sealed class CheckCounter
{
    public int Checks { get; set; }
}

/// <summary>
/// Counts how often its check runs, to show that a chained assertion runs once.
/// </summary>
public sealed class CountedAssertion : Assertion<ChainWidget>
{
    private readonly CheckCounter _counter;
    private readonly bool _passes;

    public CountedAssertion(AssertionContext<ChainWidget> context, CheckCounter counter, bool passes)
        : base(context)
    {
        _counter = counter;
        _passes = passes;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<ChainWidget> metadata)
    {
        _counter.Checks++;
        return Task.FromResult(_passes ? AssertionResult.Passed : AssertionResult.Failed("the check was told to fail"));
    }

    protected override string GetExpectation() => "to be counted";
}

/// <summary>
/// Creates itself again in <see cref="Within"/>, as some modifiers do, instead of returning the same instance.
/// </summary>
public sealed class SizeNearAssertion : Assertion<int>
{
    private readonly int _expected;
    private readonly int _tolerance;

    public SizeNearAssertion(AssertionContext<int> context, int expected, int tolerance)
        : base(context)
    {
        _expected = expected;
        _tolerance = tolerance;
    }

    public SizeNearAssertion Within(int tolerance)
    {
        Context.ExpressionBuilder.Append($".Within({tolerance})");
        return new SizeNearAssertion(Context, _expected, tolerance);
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) =>
        Task.FromResult(Math.Abs(metadata.Value - _expected) <= _tolerance
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {metadata.Value}"));

    protected override string GetExpectation() => $"to have size {_expected} within {_tolerance}";
}

/// <summary>
/// Like <see cref="SizeNearAssertion"/>, but on the widget's own context, without a map.
/// </summary>
public sealed class UnmappedSizeNearAssertion : Assertion<ChainWidget>
{
    private readonly int _expected;
    private readonly int _tolerance;

    public UnmappedSizeNearAssertion(AssertionContext<ChainWidget> context, int expected, int tolerance)
        : base(context)
    {
        _expected = expected;
        _tolerance = tolerance;
    }

    public UnmappedSizeNearAssertion Within(int tolerance)
    {
        Context.ExpressionBuilder.Append($".Within({tolerance})");
        return new UnmappedSizeNearAssertion(Context, _expected, tolerance);
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<ChainWidget> metadata) =>
        Task.FromResult(Math.Abs((metadata.Value?.Size ?? 0) - _expected) <= _tolerance
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {metadata.Value?.Size}"));

    protected override string GetExpectation() => $"to have size {_expected} within {_tolerance}";
}

public sealed class KindCapture
{
    public string? Kind { get; set; }
}

public sealed class CapturingKindAssertion : Assertion<ChainWidget>
{
    private readonly KindCapture _capture;

    public CapturingKindAssertion(AssertionContext<ChainWidget> context, KindCapture capture)
        : base(context)
    {
        _capture = capture;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<ChainWidget> metadata)
    {
        _capture.Kind = metadata.Value?.Kind;
        return Task.FromResult(AssertionResult.Passed);
    }

    protected override string GetExpectation() => "to have a kind";
}
