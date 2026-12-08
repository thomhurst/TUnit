using System.Net;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Tests;

/// <summary>
/// Some sources queue a check as pre-work on their context: <c>HasProperty(...).IsEqualTo(...)</c> queues the
/// property check, and <c>ContainsKey(key).And.Value</c> queues the key check. An assertion that maps the context
/// first (IsTypeOf, IsNotNull, Length, the generated assertions on a non-sealed type) must take that pre-work along,
/// and <c>Member(...)</c>, which maps to a side branch, must leave it to run before an And/Or the member joins.
/// Otherwise the check is skipped and the chain passes, or a missing key surfaces as a null value.
/// </summary>
public class PreWorkAcrossMappedContextTests
{
    private const string WrongKind = "to be equal to \"wrong-kind\"";
    private const string MissingKey = "to contain key missing";
    private const string SameReference = "to be the same reference";

    private static readonly PreWorkWidget Widget = new() { Kind = "a", Size = 1, Name = "abc" };

    [Test]
    public async Task HasProperty_Then_HasProperty_Checks_The_First_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").HasProperty(x => x.Size).IsEqualTo(1),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_IsTypeOf_Checks_The_Property()
    {
        PreWorkWidget widget = new PreWorkSubWidget { Kind = "a", Size = 1 };

        await FailsWithAsync(
            async () => await Assert.That(widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsTypeOf<PreWorkSubWidget>(),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_IsAssignableTo_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsAssignableTo<PreWorkWidget>(),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_IsNotNull_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsNotNull(),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Member_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").Member(x => x.Size, size => size.IsEqualTo(1)),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Generated_Assertion_On_NonSealed_Type_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").HasSize(1),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_AssertionExtension_On_NonSealed_Type_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").HasNameOf("abc"),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Generated_HttpResponseMessage_Assertion_Checks_The_Property()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { ReasonPhrase = "OK" };

        await FailsWithAsync(
            async () => await Assert.That(response).HasProperty(x => x.ReasonPhrase).IsEqualTo("wrong-kind").IsOk(),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_IsNotEqualTo_Then_Mapped_Assertion_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsNotEqualTo("a").HasSize(1),
            "to not be equal to");
    }

    [Test]
    public async Task HasProperty_IsNull_Then_Mapped_Assertion_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Name).IsNull().HasSize(1),
            "to be null");
    }

    [Test]
    public async Task HasProperty_IsNotNull_Then_Mapped_Assertion_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Token).IsNotNull().HasSize(1),
            "to not be null");
    }

    [Test]
    public async Task HasProperty_Then_Mapped_Assertion_And_Continuation_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").HasSize(1).And.HasKind("a"),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Mapped_Assertion_Or_Continuation_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").HasSize(1).Or.HasSize(9),
            WrongKind);
    }

    [Test]
    public async Task And_Into_HasProperty_Then_Mapped_Assertion_Checks_The_Earlier_Assertion()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasKind("z").And.HasProperty(x => x.Kind).IsEqualTo("a").HasSize(1),
            "to have kind z");
    }

    [Test]
    public async Task HasProperty_Then_HasProperty_Inside_Assert_Multiple_Reports_The_First_Property()
    {
        await FailsWithAsync(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").HasProperty(x => x.Size).IsEqualTo(1);
                }
            },
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Checks_The_Property_Before_Either_Side()
    {
        // Both sides of the Or pass, so only the queued property check can fail the chain.
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).Or.Member(x => x.Size, size => size.IsEqualTo(1)),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Reports_The_Property_Alone_When_The_Member_Fails()
    {
        var exception = await Assert.That(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).Or.Member(x => x.Size, size => size.IsEqualTo(999)))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(WrongKind).And.DoesNotContain("Both conditions failed");
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Inside_Assert_Multiple_Reports_The_Property()
    {
        await FailsWithAsync(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).Or.Member(x => x.Size, size => size.IsEqualTo(1));
                }
            },
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_And_Member_Reports_The_Property_First()
    {
        var exception = await Assert.That(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(new PreWorkWidget()).And.Member(x => x.Size, size => size.IsEqualTo(1)))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(WrongKind).And.DoesNotContain(SameReference);
    }

    [Test]
    public async Task HasProperty_Then_And_Member_Inside_Assert_Multiple_Reports_The_Property_First()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(new PreWorkWidget()).And.Member(x => x.Size, size => size.IsEqualTo(1));
            }
        }).Throws<AssertionException>();

        var message = exception!.Message;
        await Assert.That(message.IndexOf(WrongKind, StringComparison.Ordinal))
            .IsGreaterThanOrEqualTo(0)
            .And.IsLessThan(message.IndexOf(SameReference, StringComparison.Ordinal));
    }

    [Test]
    public async Task HasProperty_Then_Member_Or_Continuation_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").Member(x => x.Size, size => size.IsEqualTo(999)).Or.IsSameReferenceAs(Widget),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Then_Or_Checks_The_Property_Before_Every_Alternative()
    {
        // Every alternative passes, so only the queued property check can fail the chain.
        await FailsWithAsync(
            async () => await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).Or.Member(x => x.Size, size => size.IsEqualTo(1)).Or.IsSameReferenceAs(Widget),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Then_Or_Inside_Assert_Multiple_Reports_The_Property()
    {
        await FailsWithAsync(
            async () =>
            {
                using (Assert.Multiple())
                {
                    await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).Or.Member(x => x.Size, size => size.IsEqualTo(1)).Or.IsSameReferenceAs(Widget);
                }
            },
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Converted_To_Assertion_Checks_The_Property()
    {
        await FailsWithAsync(
            async () => await (Assertion<PreWorkWidget>)Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).Or.Member(x => x.Size, size => size.IsEqualTo(1)),
            WrongKind);
    }

    [Test]
    public async Task HasProperty_Then_And_Member_Then_And_Inside_Assert_Multiple_Reports_The_Property_Alone()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget).And.Member(x => x.Size, size => size.IsEqualTo(1)).And.IsSameReferenceAs(Widget);
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(WrongKind).And.DoesNotContain(SameReference);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Or_Member_Fails_On_The_Key()
    {
        var dictionary = new Dictionary<string, string> { ["key"] = "abc" };

        var exception = await Assert.That(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.IsNull().Or.Member(x => x.Length, length => length.IsEqualTo(3)))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(MissingKey).And.DoesNotContain("Both conditions failed");
    }

    [Test]
    public async Task HasSingleItem_Item_WhenParsedInto_Fails_On_The_Item_Count()
    {
        string[] values = ["1", "2"];

        var exception = await Assert.That(
            async () => await Assert.That(values).HasSingleItem().Item.WhenParsedInto<int>().IsEqualTo(1))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("exactly one item").And.DoesNotContain("ArgumentNullException");
    }

    [Test]
    public async Task HasSingleItem_Item_WhenParsedInto_Inside_Assert_Multiple_Skips_The_Parse()
    {
        string[] values = ["1", "2"];

        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(values).HasSingleItem().Item.WhenParsedInto<int>().IsEqualTo(1);
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("exactly one item").And.DoesNotContain("ArgumentNullException");
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Value_Length_Fails_On_The_Key()
    {
        var dictionary = new Dictionary<string, string> { ["key"] = "abc" };

        await FailsWithAsync(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.Length().IsLessThanOrEqualTo(10),
            MissingKey);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Value_Cross_Type_IsEqualTo_Fails_On_The_Key()
    {
        var dictionary = new Dictionary<string, PreWorkReading> { ["key"] = new(5) };

        await FailsWithAsync(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.IsEqualTo(0.0),
            MissingKey);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Value_Generated_Assertion_Names_The_Key()
    {
        var dictionary = new Dictionary<string, PreWorkWidget> { ["key"] = Widget };

        await FailsWithAsync(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.HasSize(1),
            MissingKey);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Value_IsNotNull_Names_The_Key()
    {
        var dictionary = new Dictionary<string, PreWorkWidget> { ["key"] = Widget };

        await FailsWithAsync(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.IsNotNull(),
            MissingKey);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Value_Member_Names_The_Key()
    {
        var dictionary = new Dictionary<string, PreWorkWidget> { ["key"] = Widget };

        await FailsWithAsync(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.Member(x => x.Size, size => size.IsEqualTo(1)),
            MissingKey);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Value_WhenParsedInto_Names_The_Key()
    {
        var dictionary = new Dictionary<string, string> { ["key"] = "123" };

        await FailsWithAsync(
            async () => await Assert.That(dictionary).ContainsKey("missing").And.Value.WhenParsedInto<int>().IsEqualTo(0),
            MissingKey);
    }

    [Test]
    public async Task ContainsKey_Missing_Then_Generated_Assertion_Inside_Assert_Multiple_Reports_The_Key_Once()
    {
        var dictionary = new Dictionary<string, PreWorkWidget> { ["key"] = Widget };

        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(dictionary).ContainsKey("missing").And.Value.HasSize(1);
            }
        }).Throws<AssertionException>();

        await Assert.That(CountOccurrences(exception!.Message, MissingKey)).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Then_Mapped_Assertion_Runs_The_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token).HasSize(1);

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Then_HasProperty_Runs_The_First_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token).HasProperty(x => x.Size).IsEqualTo(1);

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Then_Mapped_Assertion_And_Continuation_Runs_The_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token).HasSize(1).And.HasKind("a");

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Then_Member_Runs_The_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token).Member(x => x.Size, size => size.IsEqualTo(1));

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Then_Or_Member_Runs_The_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token).IsSameReferenceAs(widget).Or.Member(x => x.Size, size => size.IsEqualTo(999));

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Then_Unmapped_Assertion_Runs_The_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token).IsSameReferenceAs(widget);

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task HasProperty_Awaited_Directly_Runs_The_Property_Check_Once()
    {
        var token = new PreWorkToken();
        var widget = new PreWorkWidget { Kind = "a", Size = 1, Token = token };

        await Assert.That(widget).HasProperty(x => x.Token).IsEqualTo(token);

        await Assert.That(token.EqualsCalls).IsEqualTo(1);
    }

    [Test]
    public async Task ContainsKey_Present_Then_Value_Mapped_Assertions_Pass()
    {
        var widgets = new Dictionary<string, PreWorkWidget> { ["key"] = Widget };
        var names = new Dictionary<string, string> { ["key"] = "abc" };

        await Assert.That(widgets).ContainsKey("key").And.Value.HasSize(1);
        await Assert.That(widgets).ContainsKey("key").And.Value.IsNotNull().And.HasKind("a");
        await Assert.That(names).ContainsKey("key").And.Value.Length().IsEqualTo(3);
    }

    [Test]
    public async Task Nested_Member_After_HasSingleItem_Item_Passes_For_One_Item()
    {
        var holder = new PreWorkHolder { Items = [Widget] };

        await Assert.That(holder).Member(x => x.Items, items => (object)items.HasSingleItem().Item.Member(x => x.Size, size => size.IsEqualTo(1)));
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task Nested_Member_After_HasSingleItem_Item_Fails_On_The_Item_Count(int count)
    {
        var holder = new PreWorkHolder { Items = [.. Enumerable.Repeat(Widget, count)] };

        await FailsWithAsync(
            async () => await Assert.That(holder).Member(x => x.Items, items => (object)items.HasSingleItem().Item.Member(x => x.Size, size => size.IsEqualTo(1))),
            "exactly one item");
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task Nested_Member_After_HasSingleItem_Item_Of_Value_Type_Fails_On_The_Item_Count(int count)
    {
        // Skipping the count check would read the default item, which matches, so the chain would pass.
        var holder = new PreWorkHolder { Readings = [.. Enumerable.Repeat(new PreWorkReading(0), count)] };

        await FailsWithAsync(
            async () => await Assert.That(holder).Member(x => x.Readings, readings => (object)readings.HasSingleItem().Item.Member(x => x.Degrees, degrees => degrees.IsEqualTo(0.0))),
            "exactly one item");
    }

    [Test]
    public async Task Nested_Member_After_HasSingleItem_Item_Inside_Assert_Multiple_Skips_The_Member()
    {
        var holder = new PreWorkHolder { Items = [Widget, Widget] };

        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(holder).Member(x => x.Items, items => (object)items.HasSingleItem().Item.Member(x => x.Size, size => size.IsEqualTo(1)));
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("exactly one item").And.DoesNotContain("InvalidOperationException");
    }

    [Test]
    public async Task Nested_Member_Converted_To_Assertion_After_HasSingleItem_Item_Passes_For_One_Item()
    {
        var holder = new PreWorkHolder { Items = [Widget] };

        await Assert.That(holder).Member(x => x.Items, items => (Assertion<PreWorkWidget>)items.HasSingleItem().Item.Member(x => x.Size, size => size.IsEqualTo(1)));
    }

    [Test]
    public async Task Nested_Member_Converted_To_Assertion_After_HasSingleItem_Item_Fails_On_The_Item_Count()
    {
        var holder = new PreWorkHolder { Items = [Widget, Widget] };

        await FailsWithAsync(
            async () => await Assert.That(holder).Member(x => x.Items, items => (Assertion<PreWorkWidget>)items.HasSingleItem().Item.Member(x => x.Size, size => size.IsEqualTo(1))),
            "exactly one item");
    }

    [Test]
    public async Task Nested_HasProperty_After_And_Passes_For_One_Item()
    {
        var holder = new PreWorkHolder { Items = [Widget] };

        await Assert.That(holder).IsNotNull().And.Member(x => x.Items, items => (object)items.HasSingleItem().Item.HasProperty(x => x.Kind, "a"));
    }

    [Test]
    public async Task Nested_HasProperty_After_And_Fails_On_The_Item_Count()
    {
        var holder = new PreWorkHolder { Items = [Widget, Widget] };

        await FailsWithAsync(
            async () => await Assert.That(holder).IsNotNull().And.Member(x => x.Items, items => (object)items.HasSingleItem().Item.HasProperty(x => x.Kind, "a")),
            "exactly one item");
    }

    [Test]
    public async Task Member_Result_Inside_Satisfies_Runs_A_Property_Check_Queued_Before_It()
    {
        var holder = new PreWorkHolder { Inner = Widget };

        await FailsWithAsync(
            async () => await Assert.That(holder).Satisfies(x => x!.Inner, inner => inner.HasProperty(x => x!.Kind).IsEqualTo("wrong-kind").Member(x => x!.Size, size => size.IsEqualTo(1))),
            WrongKind);
    }

    [Test]
    public async Task Nested_Member_Runs_A_Property_Check_Queued_Inside_The_Lambda()
    {
        var holder = new PreWorkHolder { Inner = Widget };

        await FailsWithAsync(
            async () => await Assert.That(holder).Member(x => x.Inner, inner => (object)inner.HasProperty(x => x.Kind).IsEqualTo("wrong-kind").Member(x => x.Size, size => size.IsEqualTo(1))),
            WrongKind);
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task Failed_Item_Check_Inside_Assert_Multiple_Skips_The_Member_Joined_By_And(int count)
    {
        var gauges = Enumerable.Repeat(new PreWorkGauge("gauge"), count).ToArray();

        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(gauges).HasSingleItem().Item.IsEqualTo(default(PreWorkGauge))
                    .And.Member(x => x.Degrees, degrees => degrees.IsEqualTo(0.0))
                    .And.IsTypeOf<PreWorkGauge>();
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("exactly one item").And.DoesNotContain(nameof(InvalidOperationException));
    }

    [Test]
    public async Task Failed_Item_Check_Skips_The_Member_Joined_By_And()
    {
        var exception = await Assert.That(
            async () => await Assert.That(Array.Empty<PreWorkGauge>()).HasSingleItem().Item.IsEqualTo(default(PreWorkGauge))
                .And.Member(x => x.Degrees, degrees => degrees.IsEqualTo(0.0))
                .And.IsTypeOf<PreWorkGauge>())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("exactly one item").And.DoesNotContain(nameof(InvalidOperationException));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Passed_Item_Check_Runs_The_Member_Joined_By_And(bool insideAssertMultiple)
    {
        PreWorkGauge[] gauges = [new("gauge")];

        Func<Task> chain = async () => await Assert.That(gauges).HasSingleItem().Item.IsEqualTo(new PreWorkGauge("gauge"))
            .And.Member(x => x.Degrees, degrees => degrees.IsEqualTo(1.0))
            .And.IsTypeOf<PreWorkGauge>();

        var exception = await Assert.That(async () =>
        {
            if (!insideAssertMultiple)
            {
                await chain();
                return;
            }

            using (Assert.Multiple())
            {
                await chain();
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("to be 1").And.DoesNotContain("exactly one item");
    }

    [Test]
    public async Task Failed_Property_Check_Inside_Assert_Multiple_Still_Runs_The_Member_Joined_By_And()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(Widget).HasProperty(x => x.Kind).IsEqualTo("wrong-kind").IsSameReferenceAs(Widget)
                    .And.Member(x => x.Size, size => size.IsEqualTo(999))
                    .And.IsTypeOf<PreWorkWidget>();
            }
        }).Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains(WrongKind).And.Contains("to be 999");
    }

    private static async Task FailsWithAsync(Func<Task> chain, string expectedMessagePart)
    {
        await Assert.That(chain).Throws<AssertionException>().And.HasMessageContaining(expectedMessagePart);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}

public class PreWorkWidget
{
    public string Kind { get; init; } = "";

    public int Size { get; init; }

    public string? Name { get; init; }

    public PreWorkToken? Token { get; init; }
}

public class PreWorkSubWidget : PreWorkWidget;

public class PreWorkHolder
{
    public List<PreWorkWidget> Items { get; init; } = [];

    public List<PreWorkReading> Readings { get; init; } = [];

    public PreWorkWidget? Inner { get; init; }
}

/// <summary>
/// Counts equality checks, so a test can tell whether a queued property check ran, and how often.
/// </summary>
public sealed class PreWorkToken
{
    public int EqualsCalls { get; private set; }

    public override bool Equals(object? obj)
    {
        EqualsCalls++;
        return ReferenceEquals(this, obj);
    }

    public override int GetHashCode() => 0;
}

/// <summary>
/// A value whose member throws when read on <c>default</c>, the value <c>HasSingleItem().Item</c> holds when the
/// collection does not have exactly one item, so a test can tell whether a member assertion ran on it.
/// </summary>
public readonly struct PreWorkGauge(string name)
{
    public const string MissingItemRead = "Degrees read on a missing item";

    private readonly string? _name = name;

    public double Degrees => _name is null ? throw new InvalidOperationException(MissingItemRead) : 0.0;
}

public readonly record struct PreWorkReading(double Degrees)
{
    public static implicit operator double(PreWorkReading reading) => reading.Degrees;
}

public static partial class PreWorkWidgetAssertions
{
    [GenerateAssertion(ExpectationMessage = "to have kind {kind}")]
    public static bool HasKind(this PreWorkWidget widget, string kind) => widget.Kind == kind;

    [GenerateAssertion(ExpectationMessage = "to have size {size}")]
    public static bool HasSize(this PreWorkWidget widget, int size) => widget.Size == size;
}

[AssertionExtension("HasNameOf")]
public class PreWorkWidgetNameAssertion : Assertion<PreWorkWidget>
{
    private readonly string _name;

    public PreWorkWidgetNameAssertion(AssertionContext<PreWorkWidget> context, string name)
        : base(context)
    {
        _name = name;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<PreWorkWidget> metadata)
        => Task.FromResult(metadata.Value?.Name == _name
            ? AssertionResult.Passed
            : AssertionResult.Failed($"found {metadata.Value?.Name ?? "null"}"));

    protected override string GetExpectation() => $"to have name {_name}";
}
