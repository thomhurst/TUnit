using System.Globalization;
using System.Text.RegularExpressions;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for Matches(...).IgnoringCase() and .WithOptions(...) having no effect: the options were stored
/// but never used to build the regex. For a <see cref="Regex"/> instance, Matches and DoesNotMatch ignored them too.
/// They are now added to the options of the pattern or of the given regex. A modifier that would add options to a given
/// regex that ignores case under its own culture, by option or inline group, throws, as rebuilding it would change its
/// case equivalence.
/// </summary>
public class Matches_Modifiers_Tests
{
    private const string CannotAddMultilineMessage =
        "Cannot add RegexOptions.Multiline to a Regex that ignores case under its own culture; rebuilding it would "
        + "change its case equivalence. Create the Regex with the options instead.";

    // Matches "a\nb\nc" only with both its own Multiline and an added IgnoreCase, so the options must be combined.
    private static Regex MultilineB() => new("^B$", RegexOptions.Multiline);

    // Under tr-TR, "I" is the upper case of dotless "ı" and not of "i", so a case-insensitive "^i$" built there
    // rejects "I" in any culture.
    private static Regex UnderTurkishCulture(string pattern, RegexOptions options = RegexOptions.None)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            return new Regex(pattern, options);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Test]
    public async Task Matches_Pattern_IgnoringCase_Passes()
    {
        var text = "abc";

        await Assert.That(text).Matches("B").IgnoringCase();
    }

    [Test]
    public async Task Matches_Pattern_WithOptions_Passes()
    {
        var text = "abc";

        await Assert.That(text).Matches("B").WithOptions(RegexOptions.IgnoreCase);
    }

    [Test]
    public async Task Matches_Regex_IgnoringCase_Adds_To_Its_Own_Options()
    {
        var text = "a\nb\nc";

        await Assert.That(text).Matches(MultilineB()).IgnoringCase();
    }

    [Test]
    public async Task Matches_Regex_WithOptions_Adds_To_Its_Own_Options()
    {
        var text = "a\nb\nc";

        await Assert.That(text).Matches(MultilineB()).WithOptions(RegexOptions.IgnoreCase);
    }

    [Test]
    public async Task DoesNotMatch_Regex_IgnoringCase_Adds_To_Its_Own_Options()
    {
        var text = "a\nb\nc";

        await Assert.That(async () => await Assert.That(text).DoesNotMatch(MultilineB()).IgnoringCase())
            .Throws<AssertionException>();
    }

    [Test]
    public async Task DoesNotMatch_Regex_WithOptions_Adds_To_Its_Own_Options()
    {
        var text = "a\nb\nc";

        await Assert.That(async () => await Assert.That(text).DoesNotMatch(MultilineB()).WithOptions(RegexOptions.IgnoreCase))
            .Throws<AssertionException>();
    }

    [Test]
    public async Task Matches_Regex_Ignoring_Case_Under_Its_Own_Culture_WithOptions_Throws_At_Once()
    {
        var regex = UnderTurkishCulture("^i$", RegexOptions.IgnoreCase);
        var text = "I";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).Matches(regex).WithOptions(RegexOptions.Multiline));
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(CannotAddMultilineMessage);
    }

    [Test]
    public async Task DoesNotMatch_Regex_Ignoring_Case_Under_Its_Own_Culture_WithOptions_Throws_At_Once()
    {
        var regex = UnderTurkishCulture("^i$", RegexOptions.IgnoreCase);
        var text = "I";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).DoesNotMatch(regex).WithOptions(RegexOptions.Multiline));
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(CannotAddMultilineMessage);
    }

    [Test]
    public async Task WithOptions_Adding_Several_Options_Names_Each_Of_Them()
    {
        var regex = UnderTurkishCulture("^i$", RegexOptions.IgnoreCase);
        var text = "I";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).Matches(regex).WithOptions(RegexOptions.Multiline | RegexOptions.Singleline));
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(
            "Cannot add RegexOptions.Multiline | RegexOptions.Singleline to a Regex that ignores case under its own "
            + "culture; rebuilding it would change its case equivalence. Create the Regex with the options instead.");
    }

    [Test]
    public async Task Regex_Ignoring_Case_Under_Its_Own_Culture_IgnoringCase_Keeps_That_Culture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            var regex = UnderTurkishCulture("^i$", RegexOptions.IgnoreCase);
            // A regex rebuilt under en-US would accept "I", so rejecting it shows the given regex was used.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var text = "I";

            await Assert.That(async () => await Assert.That(text).Matches(regex).IgnoringCase())
                .Throws<AssertionException>();
            await Assert.That(text).DoesNotMatch(regex).IgnoringCase();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Test]
    [Arguments("(?i:^i$)", RegexOptions.None)]
    [Arguments("(?i)^i$", RegexOptions.None)]
    [Arguments("(?Im)^i$", RegexOptions.None)]
    [Arguments("(?i-s:^i$)", RegexOptions.None)]
    [Arguments("(?-m+i:^i$)", RegexOptions.None)]
#if NET // .NET Framework rejects these two patterns ("Unterminated [] set")
    [Arguments("^[^](?i:i)$", RegexOptions.ECMAScript)]
    [Arguments(@"^\c[(?i:i)$", RegexOptions.None)]
#endif
    [Arguments("(?x)# [\n(?i:^i$)", RegexOptions.None)]
    public async Task Matches_Regex_With_Inline_Ignore_Case_Under_Its_Own_Culture_WithOptions_Throws_At_Once(
        string pattern, RegexOptions options)
    {
        var regex = UnderTurkishCulture(pattern, options);
        var text = "I";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).Matches(regex).WithOptions(RegexOptions.Multiline));
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(CannotAddMultilineMessage);
    }

    [Test]
    public async Task DoesNotMatch_Regex_With_Inline_Ignore_Case_Under_Its_Own_Culture_WithOptions_Throws_At_Once()
    {
        var regex = UnderTurkishCulture("(?i:^i$)");
        var text = "I";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).DoesNotMatch(regex).WithOptions(RegexOptions.Multiline));
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(CannotAddMultilineMessage);
    }

    [Test]
    public async Task Regex_With_Inline_Ignore_Case_Under_Its_Own_Culture_IgnoringCase_Throws_At_Once()
    {
        var regex = UnderTurkishCulture("(?i:^i$)");
        var text = "I";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).Matches(regex).IgnoringCase());
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(
            "Cannot add RegexOptions.IgnoreCase to a Regex that ignores case under its own culture; rebuilding it would "
            + "change its case equivalence. Create the Regex with the options instead.");
    }

    // Each pattern matches the middle line of "a\nb\nc" only with Multiline, so a rebuild without it fails.
    [Test]
    [Arguments(@"(?-i)^b$", RegexOptions.None)]
    [Arguments(@"(?i-i)^b$", RegexOptions.None)]
    [Arguments(@"(?i-i+s)^b$", RegexOptions.None)]
    [Arguments(@"^(?:\(\?i\)|b)$", RegexOptions.None)]
    [Arguments(@"(?i)^B$", RegexOptions.CultureInvariant)]
    public async Task WithOptions_Rebuilds_A_Regex_Whose_Case_Folding_Does_Not_Depend_On_Its_Culture(
        string pattern, RegexOptions options)
    {
        var regex = UnderTurkishCulture(pattern, options);
        var text = "a\nb\nc";

        await Assert.That(text).Matches(regex).WithOptions(RegexOptions.Multiline);
    }

    [Test]
    [Arguments(@"[(?i)]|b")]
    [Arguments(@"(?#see (?i)b")]
    [Arguments("(?x)# (?i)\n^b$")]
    public async Task Text_That_Only_Looks_Like_An_Inline_Ignore_Case_Group_Also_Throws(string pattern)
    {
        var regex = UnderTurkishCulture(pattern);
        var text = "b";

#pragma warning disable TUnitAssertions0002 // The modifier throws before there is an assertion to await
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Assert.That(text).Matches(regex).WithOptions(RegexOptions.Multiline));
#pragma warning restore TUnitAssertions0002

        await Assert.That(exception.Message).IsEqualTo(CannotAddMultilineMessage);
    }

    [Test]
    public async Task Matches_Pattern_IgnoringCase_Failure_Names_The_Pattern()
    {
        var text = "abc";

        var exception = await Assert.That(async () => await Assert.That(text).Matches("X").IgnoringCase())
            .Throws<AssertionException>();

        await Assert.That(exception!.Message.NormalizeLineEndings()).IsEqualTo(
            """
            Expected to match pattern
            but The regex "X" does not match with "abc"

            at Assert.That(text).Matches("X").IgnoringCase()
            """.NormalizeLineEndings());
    }
}
