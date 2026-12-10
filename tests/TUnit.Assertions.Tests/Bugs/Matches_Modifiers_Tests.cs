using System.Globalization;
using System.Text.RegularExpressions;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for Matches(...).IgnoringCase() and .WithOptions(...) having no effect: the options were stored
/// but never used to build the regex. For a <see cref="Regex"/> instance, Matches and DoesNotMatch ignored them too.
/// They are now added to the options of the pattern or of the given regex, except that a given regex that ignores
/// case under its own culture is used as it is.
/// </summary>
public class Matches_Modifiers_Tests
{
    // Matches "a\nb\nc" only with both its own Multiline and an added IgnoreCase, so the options must be combined.
    private static Regex MultilineB() => new("^B$", RegexOptions.Multiline);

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
    public async Task Regex_Ignoring_Case_Under_Its_Own_Culture_Keeps_That_Culture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            // Under tr-TR, "I" is the upper case of dotless "ı", not of "i", so this regex rejects "I".
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var regex = new Regex("^i$", RegexOptions.IgnoreCase);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var text = "I";

            await Assert.That(async () => await Assert.That(text).Matches(regex).WithOptions(RegexOptions.Multiline))
                .Throws<AssertionException>();
            await Assert.That(text).DoesNotMatch(regex).WithOptions(RegexOptions.Multiline);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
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
