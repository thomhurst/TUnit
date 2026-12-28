using TUnit.Assertions.Core;
using TUnit.Assertions.Exceptions;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Tests;

/// <summary>
/// Assertions that run other assertions (<c>Count(item => ...)</c>, <c>All().Satisfy(...)</c>, <c>Satisfies(...)</c>,
/// <c>WaitsFor(...)</c>, <c>.Or.Member(...)</c>, and custom assertions written the same way) find out whether an inner
/// assertion failed by catching its exception. Inside <c>Assert.Multiple</c> the inner failure used to be collected
/// instead of thrown, so they took it for a pass: counts were wrong, <c>Or</c> failed although a side passed,
/// <c>WaitsFor</c> stopped waiting, and messages lost the outer expectation. Each must behave as it does outside.
/// </summary>
public class InnerAssertionsInsideAssertMultipleTests
{
    private static readonly List<string> Fruits = ["apple", "banana", "blueberry", "cherry"];
    private static readonly IReadOnlyList<string> ReadOnlyFruits = ["apple", "banana", "blueberry", "cherry"];
    private static readonly IEnumerable<string> FruitSequence = Fruits;
    private static readonly string Word = "apple";
    private static readonly Order SingleItemOrder = new() { Quantity = 1 };

    [Test]
    public async Task Count_Counts_Only_The_Items_That_Pass()
    {
        await PassesInsideAssertMultipleAsync(async () => await Assert.That(Fruits).Count(f => f.StartsWith("b")).IsEqualTo(2));
    }

    [Test]
    public async Task Count_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Fruits).Count(f => f.StartsWith("b")).IsEqualTo(3));
    }

    [Test]
    public async Task Count_Does_Not_Treat_An_Exception_As_A_Non_Matching_Item()
    {
        await Assert.That(async () => await Assert.That(Fruits).Count(f => f.Matches("[")).IsEqualTo(0))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task Count_Of_The_Collection_Fails_With_The_Same_Message()
    {
        // The parameter type selects the overload that asserts on the count, not the one that counts matching items.
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Fruits).Count((IAssertionSource<int> count) => count.IsEqualTo(5)));
    }

    [Test]
    public async Task All_Satisfy_Or_Passes_When_The_Second_Side_Passes()
    {
        await PassesInsideAssertMultipleAsync(async () => await Assert.That(Fruits).All().Satisfy(f => f.StartsWith("b")).Or.Contains("apple"));
    }

    [Test]
    public async Task All_Satisfy_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Fruits).All().Satisfy(f => f.StartsWith("b")));
    }

    [Test]
    public async Task All_Satisfy_With_A_Selector_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Fruits).All().Satisfy(f => f.Length, length => length.IsGreaterThan(5)));
    }

    [Test]
    public async Task Satisfies_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Word).Satisfies(w => w!.Length, length => length.IsEqualTo(9)));
    }

    [Test]
    public async Task SatisfiesAsync_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Word).SatisfiesAsync(w => Task.FromResult(w!.Length), length => length.IsEqualTo(9)));
    }

    [Test]
    public async Task Item_At_Of_A_List_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Fruits).ItemAt(0).Satisfies(item => item.IsEqualTo("cherry")));
    }

    [Test]
    public async Task Last_Item_Of_A_List_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Fruits).LastItem().Satisfies(item => item.IsEqualTo("apple")));
    }

    [Test]
    public async Task Item_At_Of_A_Read_Only_List_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(ReadOnlyFruits).ItemAt(0).Satisfies(item => item.IsEqualTo("cherry")));
    }

    [Test]
    public async Task Last_Item_Of_A_Read_Only_List_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(ReadOnlyFruits).LastItem().Satisfies(item => item.IsEqualTo("apple")));
    }

    [Test]
    public async Task Length_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(Word).Length(length => length.IsEqualTo(9)));
    }

    [Test]
    public async Task With_Inner_Exceptions_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () =>
            await Assert.That(() => throw new AggregateException(new InvalidOperationException("first")))
                .Throws<AggregateException>()
                .WithInnerExceptions(exceptions => exceptions.Count().IsEqualTo(3)));
    }

    [Test]
    public async Task WaitsFor_Keeps_Polling_Until_The_Assertion_Passes()
    {
        var reads = 0;
        Func<int> read = () => Interlocked.Increment(ref reads);

        using (Assert.Multiple())
        {
            await Assert.That(read).WaitsFor(
                value => value.IsGreaterThanOrEqualTo(3),
                timeout: TimeSpan.FromSeconds(5),
                pollingInterval: TimeSpan.FromMilliseconds(1));
        }

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task Member_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(SingleItemOrder).Member(o => o.Quantity, quantity => quantity.IsEqualTo(2)));
    }

    [Test]
    public async Task Member_Or_Passes_When_The_Second_Side_Passes()
    {
        await PassesInsideAssertMultipleAsync(async () => await Assert.That(SingleItemOrder).Member(o => o.Quantity, quantity => quantity.IsEqualTo(2)).Or.IsNotNull());
    }

    [Test]
    public async Task Or_Member_Passes_When_The_Member_Side_Passes()
    {
        await PassesInsideAssertMultipleAsync(async () => await Assert.That(SingleItemOrder).IsNull().Or.Member(o => o.Quantity, quantity => quantity.IsEqualTo(1)));
    }

    [Test]
    public async Task Or_Member_Reports_Both_Sides_When_Both_Fail()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(SingleItemOrder).IsNull().Or.Member(o => o.Quantity, quantity => quantity.IsEqualTo(2)));
    }

    [Test]
    public async Task Custom_Assertion_That_Catches_Inner_Failures_Passes()
    {
        await PassesInsideAssertMultipleAsync(async () => await Assert.That(FruitSequence).HasAnyItem(f => f.StartsWith("ch")));
    }

    [Test]
    public async Task Custom_Assertion_That_Catches_Inner_Failures_Fails_With_The_Same_Message()
    {
        await FailsTheSameInsideAssertMultipleAsync(async () => await Assert.That(FruitSequence).HasAnyItem(f => f.StartsWith("kiwi")));
    }

    [Test]
    public async Task Custom_Assertion_Or_Passes_When_The_Second_Side_Passes()
    {
        await PassesInsideAssertMultipleAsync(async () => await Assert.That(FruitSequence).HasAnyItem(f => f.StartsWith("kiwi")).Or.IsNotNull());
    }

    [Test]
    public async Task Every_Failing_Statement_Is_Still_Collected()
    {
        var exception = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await Assert.That(Fruits).All().Satisfy(f => f.StartsWith("b"));
                await Assert.That(Fruits).Count(f => f.StartsWith("b")).IsEqualTo(3);
                await Assert.That(SingleItemOrder).Member(o => o.Quantity, quantity => quantity.IsEqualTo(2)).Or.IsNull();
            }
        }).Throws<AssertionException>();

        var collected = await Assert.That(exception!.InnerException).IsTypeOf<AggregateException>();
        await Assert.That(collected!.InnerExceptions).Count().IsEqualTo(3);
    }

    private static async Task PassesInsideAssertMultipleAsync(Func<Task> assertion)
    {
        await assertion();

        using (Assert.Multiple())
        {
            await assertion();
        }
    }

    private static async Task FailsTheSameInsideAssertMultipleAsync(Func<Task> assertion)
    {
        var outside = await Assert.That(assertion).Throws<AssertionException>();

        var inside = await Assert.That(async () =>
        {
            using (Assert.Multiple())
            {
                await assertion();
            }
        }).Throws<AssertionException>();

        await Assert.That(inside!.Message).IsEqualTo(outside!.Message);
    }

    private sealed class Order
    {
        public int Quantity { get; init; }
    }
}

// Written as an assertion package would write it: the inner assertion's outcome comes from catching its failure.
file sealed class HasAnyItemAssertion<TItem> : Assertion<IEnumerable<TItem>>
{
    private readonly Func<IAssertionSource<TItem>, Assertion<TItem>> _itemAssertion;

    public HasAnyItemAssertion(AssertionContext<IEnumerable<TItem>> context, Func<IAssertionSource<TItem>, Assertion<TItem>> itemAssertion)
        : base(context)
    {
        _itemAssertion = itemAssertion;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<IEnumerable<TItem>> metadata)
    {
        foreach (var item in metadata.Value ?? [])
        {
            try
            {
                await _itemAssertion(new ValueAssertion<TItem>(item, "item")).AssertAsync();
                return AssertionResult.Passed;
            }
            catch (AssertionException)
            {
                // This item did not pass; try the next one.
            }
        }

        return AssertionResult.Failed("no item passed");
    }

    protected override string GetExpectation() => "to have an item that passes the assertion";
}

file static class HasAnyItemExtensions
{
    public static HasAnyItemAssertion<TItem> HasAnyItem<TItem>(this IAssertionSource<IEnumerable<TItem>> source, Func<IAssertionSource<TItem>, Assertion<TItem>> itemAssertion)
    {
        source.Context.ExpressionBuilder.Append(".HasAnyItem(...)");
        return new HasAnyItemAssertion<TItem>(source.Context, itemAssertion);
    }
}
