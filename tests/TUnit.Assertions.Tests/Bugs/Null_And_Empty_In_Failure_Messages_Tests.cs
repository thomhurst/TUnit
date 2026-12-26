using TUnit.Assertions.Attributes;
using TUnit.Assertions.Enums;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for null, empty and whitespace-only values that failure messages printed as nothing, or a null
/// string that looked like an empty one: <c>Expected to be equal to "" but received ""</c>.
/// </summary>
public class Null_And_Empty_In_Failure_Messages_Tests
{
    private static readonly string? Null = null;
    private static readonly string Empty = "";
    private static readonly int? NoNumber = null;

    private static async Task AssertMessage(Func<Task> assertion, string expectation, string actual)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);
        var lines = exception!.Message.Split(["\r\n", "\n"], StringSplitOptions.None);

        await Assert.That(lines[0]).IsEqualTo($"Expected {expectation}");
        await Assert.That(lines[1]).IsEqualTo($"but {actual}");
    }

    [Test]
    public async Task String_IsEqualTo()
    {
        await AssertMessage(async () => await Assert.That(Null).IsEqualTo(Empty), "to be equal to \"\"", "received null");
        await AssertMessage(async () => await Assert.That(Empty).IsEqualTo(Null), "to be equal to null", "received \"\"");
        await AssertMessage(async () => await Assert.That(Null).IsEqualTo("a"), "to be equal to \"a\"", "received null");
        await AssertMessage(async () => await Assert.That(Null).IsEqualTo("a", StringComparer.Ordinal), "to be equal to \"a\"", "found null");
        await AssertMessage(async () => await Assert.That("a").IsEqualTo(Null, StringComparison.OrdinalIgnoreCase), "to be equal to null (OrdinalIgnoreCase)", "received \"a\"");
    }

    [Test]
    public async Task IsEqualTo()
    {
        object empty = "";
        object blank = " ";
        object text = "a";

        await AssertMessage(async () => await Assert.That(NoNumber).IsEqualTo(5), "to be equal to 5", "received null");
        await AssertMessage(async () => await Assert.That((Uri?) null).IsEqualTo(new Uri("http://localhost")), "to be equal to http://localhost/", "received null");
        await AssertMessage(async () => await Assert.That(empty).IsEqualTo(text), "to be equal to \"a\"", "received \"\"");
        await AssertMessage(async () => await Assert.That(blank).IsEqualTo(text), "to be equal to \"a\"", "received \" \"");
    }

    [Test]
    public async Task IsNotEqualTo()
    {
        await AssertMessage(async () => await Assert.That(Null).IsNotEqualTo(Null), "to not be equal to null", "received null");
        await AssertMessage(async () => await Assert.That(Empty).IsNotEqualTo(Empty), "to not be equal to \"\"", "received \"\"");
        await AssertMessage(async () => await Assert.That(NoNumber).IsNotEqualTo(NoNumber), "to not be equal to null", "received null");
    }

    [Test]
    public async Task Generated_Assertion()
    {
        object blank = " ";

        await AssertMessage(async () => await Assert.That(Empty).IsNull(), "to be null", "found \"\"");
        await AssertMessage(async () => await Assert.That(blank).IsNull(), "to be null", "found \" \"");
        await AssertMessage(async () => await Assert.That(blank).IsTrue(), "to be true", "found \" \"");
        await AssertMessage(async () => await Assert.That("a").IsNull(), "to be null", "found a");
        await AssertMessage(async () => await Assert.That(Empty).HasGenericText<string>(), "to have text", "found \"\"");
        await AssertMessage(async () => await Assert.That(Null).HasGenericText<string?>(), "to have text", "found null");
        await AssertMessage(async () => await Assert.That("a").HasGenericText<string>(), "to have text", "found a");
        await AssertMessage(async () => await Assert.That(5).HasGenericText<int>(), "to have text", "found 5");
        await AssertMessage(async () => await Assert.That(Empty).HasTextAsync(), "to have text", "found \"\"");
    }

    // The generated code looks for a string, which this type can never be, and must compile all the same.
    [Test]
    public async Task Generated_Assertion_For_A_Class_Constraint()
    {
        await AssertMessage(async () => await Assert.That(Stream.Null).IsClosed<Stream>(), "to be closed", $"found {Stream.Null}");
    }

    [Test]
    public async Task Generated_Assertion_Formats_The_Value_Once()
    {
        var value = new CountedToString();

        await AssertMessage(async () => await Assert.That((object)value).IsNull(), "to be null", "found text 1");
        await AssertMessage(async () => await Assert.That(value).HasGenericText<CountedToString>(), "to have text", "found text 2");
    }

    [Test]
    public async Task Satisfies()
    {
        await AssertMessage(async () => await Assert.That(Null).Satisfies(value => value == "a"), "to satisfy value => value == \"a\"", "received null");
        await AssertMessage(async () => await Assert.That(NoNumber).IsEquatableOrEqualTo(5), "to be equal to 5", "received null");
    }

    [Test]
    public async Task Collection_Items()
    {
        IList<string?> items = [null, "", "a"];
        IReadOnlyList<string?> readOnlyItems = [null, "", "a"];

        await AssertMessage(async () => await Assert.That(items).HasItemAt(0, "a"), "to have item a at index 0", "item at index 0 was null");
        await AssertMessage(async () => await Assert.That(items).HasItemAt(2, null), "to have item null at index 2", "item at index 2 was a");
        await AssertMessage(async () => await Assert.That(readOnlyItems).HasItemAt(1, "a"), "to have item a at index 1", "item at index 1 was \"\"");

        var missing = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { "a" }).Contains(""));
        await Assert.That(missing!.Message).StartsWith("Expected to contain \"\"");

        var different = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { "a", null }).IsEquivalentTo(["a", ""], CollectionOrdering.Matching));
        await Assert.That(different!.Message).Contains("expected \"\", but was null");

        var duplicate = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { "", "" }).HasDistinctItems());
        await Assert.That(duplicate!.Message).Contains("duplicate item found at index 1: \"\"");
    }

    [Test]
    public async Task Lists_Of_Values()
    {
        string?[] items = ["a", null, ""];

        var equivalent = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { "a" }).IsEquivalentTo(items));
        await Assert.That(equivalent!.Message).StartsWith("Expected to be equivalent to [a, null, \"\"]");

        var notEquivalent = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(items).IsNotEquivalentTo(items));
        await Assert.That(notEquivalent!.Message).StartsWith("Expected to not be equivalent to [a, null, \"\"]");

        var notEmpty = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(items).IsEmpty());
        await Assert.That(notEmpty!.Message).Contains("collection contains items: [a, null, \"\"]");
    }

    [Test]
    public async Task Last_Item()
    {
        IList<string?> items = ["a", null];
        IReadOnlyList<string?> readOnlyItems = ["a", ""];

        await AssertMessage(async () => await Assert.That(items).LastItem().IsNotEqualTo(null), "last item to not be null", "last item was null");
        await AssertMessage(async () => await Assert.That(readOnlyItems).LastItem().IsEqualTo("a"), "last item to be a", "last item was \"\"");
    }

    [Test]
    public async Task Dictionary_Values()
    {
        IReadOnlyDictionary<string, string?> readOnly = new Dictionary<string, string?> { ["a"] = null };
        IDictionary<string, string?> mutable = new Dictionary<string, string?> { ["a"] = null };

        await AssertMessage(async () => await Assert.That(readOnly).ContainsKey(""), "to contain key \"\"", "key \"\" not found");
        await AssertMessage(async () => await Assert.That(mutable).DoesNotContainValue(null), "to not contain value null", "value null was found");
        await AssertMessage(async () => await Assert.That(mutable).ContainsKeyWithValue("a", ""), "to contain key a with value \"\"", "key a has value null, not \"\"");
    }

    [Test]
    public async Task Async_Enumerable_Items()
    {
        await AssertMessage(async () => await Assert.That(AsyncItems(null)).DoesNotContain(null), "to not contain null", "null was found in the collection");
        await AssertMessage(async () => await Assert.That(AsyncItems("a")).Contains(""), "to contain \"\"", "\"\" was not found in the collection");
    }

    [Test]
    public async Task Dictionary_Predicates()
    {
        IDictionary<string, string?> mutable = new Dictionary<string, string?> { [""] = null };

        var keys = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(mutable).AllKeys(_ => false));
        await Assert.That(keys!.Message).Contains("but key \"\" did not satisfy the predicate");

        var values = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(mutable).AllValues(_ => false));
        await Assert.That(values!.Message).Contains("but value null did not satisfy the predicate");
    }

    [Test]
    public async Task Order_And_Range()
    {
        await AssertMessage(async () => await Assert.That("b").IsBetween("", "a"), "to be between [\"\", a]", "received b");
        await AssertMessage(async () => await Assert.That("").IsGreaterThan("a"), "to be greater than a", "received \"\"");

        var ordered = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { "b", null }).IsInOrder());
        await Assert.That(ordered!.Message).Contains("item at index 1 (null) was less than previous item (b)");

        var orderedBy = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { "b", "" }).IsOrderedBy(item => item));
        await Assert.That(orderedBy!.Message).Contains("(key: \"\")");
    }

    [Test]
    public async Task Assert_Null()
    {
        var value = "";

        var exception = Assert.Throws<AssertionException>(() => Assert.Null(value));

        await Assert.That(exception.Message).IsEqualTo("Expected value to be null, but it was \"\"");
    }

    [Test]
    public async Task Items_Are_Printed_With_ToString_As_Before()
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(new[] { new Formattable() }).IsEmpty());

        await Assert.That(exception!.Message).Contains("collection contains items: [plain]");
    }

    [Test]
    public async Task Other_Values_Are_Printed_As_Before()
    {
        await AssertMessage(async () => await Assert.That("a").IsEqualTo("b"), "to be equal to \"b\"", "received \"a\"");
        await AssertMessage(async () => await Assert.That("a").IsNotEqualTo("a"), "to not be equal to a", "received a");
        await AssertMessage(async () => await Assert.That(true).IsEqualTo(false), "to be equal to False", "received True");
        await AssertMessage(async () => await Assert.That(1.5).IsNotEqualTo(1.5), $"to not be equal to {1.5}", $"received {1.5}");
    }

    private static async IAsyncEnumerable<string?> AsyncItems(params string?[]? items)
    {
        await Task.Yield();
        foreach (var item in items ?? [null])
        {
            yield return item;
        }
    }

    private sealed class CountedToString
    {
        private int _calls;

        public override string ToString() => $"text {++_calls}";
    }

    private sealed class Formattable : IFormattable
    {
        public override string ToString() => "plain";

        public string ToString(string? format, IFormatProvider? formatProvider) => "formatted";
    }
}

public static partial class BlankValueAssertions
{
    [GenerateAssertion(ExpectationMessage = "have text")]
    public static bool HasGenericText<T>(this T value) => false;

    [GenerateAssertion(ExpectationMessage = "to be closed")]
    public static bool IsClosed<T>(this T value) where T : Stream => !value.CanRead;

    [GenerateAssertion(ExpectationMessage = "to have text")]
    public static Task<bool> HasTextAsync(this string value) => Task.FromResult(false);
}
