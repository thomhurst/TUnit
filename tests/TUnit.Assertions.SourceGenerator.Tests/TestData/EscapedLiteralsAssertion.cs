#if NET
using System.Diagnostics.CodeAnalysis;
using TUnit.Assertions.Attributes;

namespace TUnit.Assertions.Tests.TestData;

/// <summary>
/// Test case: string values containing quotes and backslashes in forwarded attributes,
/// expectation messages and parameter defaults.
/// Should be emitted as correctly escaped C# literals.
/// </summary>
public static partial class EscapedLiteralsExtensions
{
    [GenerateAssertion(ExpectationMessage = "be \"quoted\" \\t here")]
    [Obsolete("Use \"IsQuotedV2\" \\ instead", DiagnosticId = "ID\\1", UrlFormat = "https://example.com/\"{0}\"")]
    [RequiresUnreferencedCode("Needs \"reflection\" \\ here", Url = "https://example.com/\"ruc\"")]
    [RequiresDynamicCode("Needs \"dynamic\" \\ code", Url = "https://example.com/\\dyn")]
    public static bool IsQuoted(this string value) => value.Contains('"');

    [GenerateAssertion(ExpectationMessage = "contain \"{needle}\" \\ {_needle.Length} chars")]
    public static bool ContainsQuoted(this string value, string needle = "a\"b\\c", char separator = '\\', char quote = '\'')
        => value.Contains(needle);

    [GenerateAssertion(ExpectationMessage = "match \"{_needle.Replace(\"{\", \"(\")}\" {{literal}}")]
    public static bool MatchesBraced(this string value, string needle)
        => value.Contains(needle);

    [GenerateAssertion(ExpectationMessage = "match {_needle.Replace(@\"\\\", string.Empty)} \\")]
    public static bool MatchesVerbatim(this string value, string needle)
        => value.Contains(needle);

    [GenerateAssertion(ExpectationMessage = "wrap {$@\"<{_needle}>\\\"} and {@$\"[{_needle.Replace(\"}\", \"\")}]\"}")]
    public static bool MatchesVerbatimInterpolated(this string value, string needle)
        => value.Contains(needle);

    [GenerateAssertion(ExpectationMessage = "raw {_needle + \"\"\"say \"hi\" \\\"\"\"} and {$\"\"\"<{_needle}>\"\"\"}")]
    public static bool MatchesRaw(this string value, string needle)
        => value.Contains(needle);

    [GenerateAssertion(ExpectationMessage = "have {_needle.Length:0'\"x\\'} chars, {_needle,5} aligned")]
    public static bool HasFormattedLength(this string value, string needle)
        => value.Contains(needle);
}
#endif
