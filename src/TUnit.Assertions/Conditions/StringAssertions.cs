using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using TUnit.Assertions.Assertions.Regex;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that a string contains the expected substring.
/// </summary>
[AssertionExtension("Contains")]
public class StringContainsAssertion : Assertion<string>
{
    private readonly string _expected;
    private StringComparison _comparison = StringComparison.Ordinal;
    private bool _trimming = false;
    private bool _ignoringWhitespace = false;

    public StringContainsAssertion(
        AssertionContext<string> context,
        string expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringContainsAssertion(
        AssertionContext<string> context,
        string expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringContainsAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    public StringContainsAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    public StringContainsAssertion WithTrimming()
    {
        _trimming = true;
        Context.ExpressionBuilder.Append(".WithTrimming()");
        return this;
    }

    public StringContainsAssertion IgnoringWhitespace()
    {
        _ignoringWhitespace = true;
        Context.ExpressionBuilder.Append(".IgnoringWhitespace()");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var actualValue = value;
        var expectedValue = _expected;

        if (_trimming)
        {
            actualValue = actualValue.Trim();
            expectedValue = expectedValue.Trim();
        }

        if (_ignoringWhitespace)
        {
            actualValue = RemoveWhitespace(actualValue);
            expectedValue = RemoveWhitespace(expectedValue);
        }

        if (actualValue.Contains(expectedValue, _comparison))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\""));
    }

    private static string RemoveWhitespace(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

#if NETSTANDARD2_0
        // Use StringBuilder for netstandard2.0 compatibility
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
#else
        // Use Span<char> for better performance on modern .NET
        Span<char> buffer = input.Length <= 256
            ? stackalloc char[input.Length]
            : new char[input.Length];

        int writeIndex = 0;
        foreach (char c in input)
        {
            if (!char.IsWhiteSpace(c))
            {
                buffer[writeIndex++] = c;
            }
        }

        return new string(buffer.Slice(0, writeIndex));
#endif
    }

    protected override string GetExpectation() => $"to contain \"{_expected}\"";
}

/// <summary>
/// Asserts that a string does NOT contain the expected substring.
/// </summary>
[AssertionExtension("DoesNotContain")]
public class StringDoesNotContainAssertion : Assertion<string>
{
    private readonly string _expected;
    private StringComparison _comparison = StringComparison.Ordinal;

    public StringDoesNotContainAssertion(
        AssertionContext<string> context,
        string expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringDoesNotContainAssertion(
        AssertionContext<string> context,
        string expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringDoesNotContainAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    public StringDoesNotContainAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        if (!value.Contains(_expected, _comparison))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\" which contains \"{_expected}\""));
    }

    protected override string GetExpectation() => $"to not contain \"{_expected}\"";
}

/// <summary>
/// Asserts that a string starts with the expected substring.
/// </summary>
[AssertionExtension("StartsWith")]
public class StringStartsWithAssertion : Assertion<string>
{
    private readonly string _expected;
    private StringComparison _comparison = StringComparison.Ordinal;

    public StringStartsWithAssertion(
        AssertionContext<string> context,
        string expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringStartsWithAssertion(
        AssertionContext<string> context,
        string expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringStartsWithAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    public StringStartsWithAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        if (value.StartsWith(_expected, _comparison))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\""));
    }

    protected override string GetExpectation() => $"to start with \"{_expected}\"";
}

/// <summary>
/// Asserts that a string ends with the expected substring.
/// </summary>
[AssertionExtension("EndsWith")]
public class StringEndsWithAssertion : Assertion<string>
{
    private readonly string _expected;
    private StringComparison _comparison = StringComparison.Ordinal;

    public StringEndsWithAssertion(
        AssertionContext<string> context,
        string expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringEndsWithAssertion(
        AssertionContext<string> context,
        string expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringEndsWithAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    public StringEndsWithAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        if (value.EndsWith(_expected, _comparison))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\""));
    }

    protected override string GetExpectation() => $"to end with \"{_expected}\"";
}

/// <summary>
/// Asserts that a string does NOT start with the expected substring.
/// </summary>
[AssertionExtension("DoesNotStartWith")]
public class StringDoesNotStartWithAssertion : Assertion<string>
{
    private readonly string _expected;
    private StringComparison _comparison = StringComparison.Ordinal;

    public StringDoesNotStartWithAssertion(
        AssertionContext<string> context,
        string expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringDoesNotStartWithAssertion(
        AssertionContext<string> context,
        string expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringDoesNotStartWithAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    public StringDoesNotStartWithAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        if (!value.StartsWith(_expected, _comparison))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\""));
    }

    protected override string GetExpectation() => $"to not start with \"{_expected}\"";
}

/// <summary>
/// Asserts that a string does NOT end with the expected substring.
/// </summary>
[AssertionExtension("DoesNotEndWith")]
public class StringDoesNotEndWithAssertion : Assertion<string>
{
    private readonly string _expected;
    private StringComparison _comparison = StringComparison.Ordinal;

    public StringDoesNotEndWithAssertion(
        AssertionContext<string> context,
        string expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringDoesNotEndWithAssertion(
        AssertionContext<string> context,
        string expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringDoesNotEndWithAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    public StringDoesNotEndWithAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        if (!value.EndsWith(_expected, _comparison))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\""));
    }

    protected override string GetExpectation() => $"to not end with \"{_expected}\"";
}

/// <summary>
/// Asserts that a string has a specific length.
/// </summary>
public class StringLengthAssertion : Assertion<string>
{
    private readonly int _expectedLength;

    public StringLengthAssertion(
        AssertionContext<string> context,
        int expectedLength)
        : base(context)
    {
        _expectedLength = expectedLength;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        if (value.Length == _expectedLength)
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received string with length {value.Length}"));
    }

    protected override string GetExpectation() => $"to have length {_expectedLength}";
}

/// <summary>
/// Asserts on the length of a string using an inline assertion lambda, preserving string context for chaining.
/// Example: await Assert.That(str).Length(l => l.IsEqualTo(5)).And.StartsWith("h");
/// </summary>
public class StringLengthWithInlineAssertionAssertion : Assertion<string>
{
    private readonly Func<IAssertionSource<int>, Assertion<int>?> _lengthAssertion;
    private int _actualLength;
    private Assertion<int>? _innerAssertion;

    internal StringLengthWithInlineAssertionAssertion(
        AssertionContext<string> context,
        Func<IAssertionSource<int>, Assertion<int>?> lengthAssertion)
        : base(context)
    {
        _lengthAssertion = lengthAssertion;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return AssertionResult.Failed($"threw {exception.GetType().Name}");
        }

        if (value == null)
        {
            return AssertionResult.Failed("string was null");
        }

        _actualLength = value.Length;

        var (result, innerAssertion) = await Helpers.InlineAssertionHelper.ExecuteInlineAssertionAsync(
            _actualLength, "length", _lengthAssertion);
        _innerAssertion = innerAssertion;
        return result;
    }

    protected override string GetExpectation()
    {
        if (_innerAssertion != null)
        {
            return $"length {_innerAssertion.InternalGetExpectation()}";
        }

        return "to satisfy length assertion";
    }
}

/// <summary>
/// Asserts that a string matches a regular expression pattern and returns a collection of all matches.
/// </summary>
public class StringMatchesAssertion : Assertion<RegexMatchCollection>
{
    private readonly string _pattern;
    private readonly Regex? _regex;

    // Shared with the instances the modifiers return: the mapped context builds the regex only when the value
    // is evaluated, so it must see options set after it was created.
    private readonly StrongBox<RegexOptions> _options;

    public StringMatchesAssertion(
        AssertionContext<string> context,
        string pattern)
        : this(context, pattern, null, new StrongBox<RegexOptions>(RegexOptions.None))
    {
    }

    public StringMatchesAssertion(
        AssertionContext<string> context,
        Regex regex)
        : this(context, regex.ToString(), regex, new StrongBox<RegexOptions>(RegexOptions.None))
    {
    }

    private StringMatchesAssertion(
        AssertionContext<string> context,
        string pattern,
        Regex? regex,
        StrongBox<RegexOptions> options)
        : base(CreateMappedContext(context, pattern, regex, options))
    {
        _pattern = pattern;
        _regex = regex;
        _options = options;
    }

    // Private constructor for chaining methods like IgnoringCase
    private StringMatchesAssertion(
        AssertionContext<RegexMatchCollection> mappedContext,
        string pattern,
        Regex? regex,
        StrongBox<RegexOptions> options)
        : base(mappedContext)
    {
        _pattern = pattern;
        _regex = regex;
        _options = options;
    }

    /// <summary>
    /// Matches the pattern case-insensitively by adding <see cref="RegexOptions.IgnoreCase"/>.
    /// For a <see cref="Regex"/> instance, it is added to the regex's own options, so it changes nothing for a regex
    /// built with <see cref="RegexOptions.IgnoreCase"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The given <see cref="Regex"/> turns on case-insensitive matching only with an inline group such as <c>(?i)</c>,
    /// under the culture it was built with (without <see cref="RegexOptions.CultureInvariant"/>). Rebuilding it would
    /// change its case equivalence, so create the <see cref="Regex"/> with <see cref="RegexOptions.IgnoreCase"/> instead.
    /// </exception>
    public StringMatchesAssertion IgnoringCase()
    {
        SetOptions(_options.Value | RegexOptions.IgnoreCase);
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return new StringMatchesAssertion(Context, _pattern, _regex, _options);
    }

    /// <summary>
    /// Matches the pattern with the given options, replacing any set earlier (including by <see cref="IgnoringCase"/>).
    /// For a <see cref="Regex"/> instance, they are added to the regex's own options.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The given <see cref="Regex"/> ignores case, through <see cref="RegexOptions.IgnoreCase"/> or an inline group
    /// such as <c>(?i)</c>, under the culture it was built with (without <see cref="RegexOptions.CultureInvariant"/>),
    /// and <paramref name="options"/> would add options it lacks. Rebuilding it would change its case equivalence, so
    /// create the <see cref="Regex"/> with those options instead.
    /// </exception>
    public StringMatchesAssertion WithOptions(RegexOptions options)
    {
        SetOptions(options);
        Context.ExpressionBuilder.Append($".WithOptions({options})");
        return new StringMatchesAssertion(Context, _pattern, _regex, _options);
    }

    private void SetOptions(RegexOptions options)
    {
        RegexOptionsHelper.ThrowIfCannotAdd(_regex, options);
        _options.Value = options;
    }

    private static AssertionContext<RegexMatchCollection> CreateMappedContext(
        AssertionContext<string> context,
        string pattern,
        Regex? regex,
        StrongBox<RegexOptions> options)
    {
        return context.Map<RegexMatchCollection>(stringValue =>
        {
            // Validate the regex pattern first (by creating a Regex object if we don't have one)
            // This ensures RegexParseException is thrown before ArgumentNullException for invalid patterns
            var regexObj = regex is null
                ? new Regex(pattern, options.Value)
                : RegexOptionsHelper.WithAddedOptions(regex, options.Value);

            // Now check if value is null and throw ArgumentNullException
            if (stringValue == null)
            {
                throw new ArgumentNullException(nameof(stringValue), "value was null");
            }

            // Perform the matches
            var matches = regexObj.Matches(stringValue);

            if (matches.Count == 0)
            {
                throw new InvalidOperationException($"The regex \"{pattern}\" does not match with \"{stringValue}\"");
            }

            return new RegexMatchCollection(matches);
        });
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<RegexMatchCollection> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            // Check what type of exception it is
            if (exception is InvalidOperationException)
            {
                return Task.FromResult(AssertionResult.Failed(exception.Message, exception));
            }
            // Rethrow native exceptions (ArgumentNullException, RegexParseException, RegexMatchTimeoutException)
            // so they can be tested with .Throws<T>()
            throw exception;
        }

        // If we have a RegexMatchCollection, at least one match succeeded
        return AssertionResult._passedTask;
    }

    protected override string GetExpectation()
    {
        // Check expression builder to detect if variable was named "regex" (GeneratedRegex pattern)
        var expression = Context.ExpressionBuilder.ToString();
        if (expression.Contains(".Matches(regex)") || expression.Contains(".Matches(Matches_"))
        {
            return "to match regex";
        }
        return "to match pattern";
    }
}

/// <summary>
/// Asserts that a string does NOT match a regular expression pattern.
/// </summary>
[AssertionExtension("DoesNotMatch")]
public class StringDoesNotMatchAssertion : Assertion<string>
{
    private readonly string _pattern;
    private readonly Regex? _regex;
    private RegexOptions _options = RegexOptions.None;

    public StringDoesNotMatchAssertion(
        AssertionContext<string> context,
        string pattern)
        : base(context)
    {
        _pattern = pattern;
        _regex = null;
    }

    public StringDoesNotMatchAssertion(
        AssertionContext<string> context,
        Regex regex)
        : base(context)
    {
        _pattern = regex.ToString();
        _regex = regex;
    }

    /// <summary>
    /// Matches the pattern case-insensitively by adding <see cref="RegexOptions.IgnoreCase"/>.
    /// For a <see cref="Regex"/> instance, it is added to the regex's own options, so it changes nothing for a regex
    /// built with <see cref="RegexOptions.IgnoreCase"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The given <see cref="Regex"/> turns on case-insensitive matching only with an inline group such as <c>(?i)</c>,
    /// under the culture it was built with (without <see cref="RegexOptions.CultureInvariant"/>). Rebuilding it would
    /// change its case equivalence, so create the <see cref="Regex"/> with <see cref="RegexOptions.IgnoreCase"/> instead.
    /// </exception>
    public StringDoesNotMatchAssertion IgnoringCase()
    {
        SetOptions(_options | RegexOptions.IgnoreCase);
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    /// <summary>
    /// Matches the pattern with the given options, replacing any set earlier (including by <see cref="IgnoringCase"/>).
    /// For a <see cref="Regex"/> instance, they are added to the regex's own options.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The given <see cref="Regex"/> ignores case, through <see cref="RegexOptions.IgnoreCase"/> or an inline group
    /// such as <c>(?i)</c>, under the culture it was built with (without <see cref="RegexOptions.CultureInvariant"/>),
    /// and <paramref name="options"/> would add options it lacks. Rebuilding it would change its case equivalence, so
    /// create the <see cref="Regex"/> with those options instead.
    /// </exception>
    public StringDoesNotMatchAssertion WithOptions(RegexOptions options)
    {
        SetOptions(options);
        Context.ExpressionBuilder.Append($".WithOptions({options})");
        return this;
    }

    private void SetOptions(RegexOptions options)
    {
        RegexOptionsHelper.ThrowIfCannotAdd(_regex, options);
        _options = options;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<string> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        // Validate the regex pattern first (by creating a Regex object if we don't have one)
        // This ensures RegexParseException is thrown before ArgumentNullException for invalid patterns
        var regex = _regex is null
            ? new Regex(_pattern, _options)
            : RegexOptionsHelper.WithAddedOptions(_regex, _options);

        // Now check if value is null and throw ArgumentNullException
        if (value == null)
        {
            throw new ArgumentNullException(nameof(value), "value was null");
        }

        // Use the validated regex to check the match
        bool isMatch = regex.IsMatch(value);

        if (!isMatch)
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"received \"{value}\" which matches the pattern \"{_pattern}\""));
    }

    protected override string GetExpectation()
    {
        // Check expression builder to detect if variable was named "regex" (GeneratedRegex pattern)
        var expression = Context.ExpressionBuilder.ToString();
        if (expression.Contains(".DoesNotMatch(regex)") || expression.Contains(".DoesNotMatch(DoesNotMatch_") || expression.Contains(".DoesNotMatch(FindNumber"))
        {
            return "to not match regex";
        }
        return "to not match pattern";
    }
}

file static class RegexOptionsHelper
{
    /// <summary>
    /// Throws when <paramref name="options"/> would add options to a given <paramref name="regex"/> that ignores case,
    /// through <see cref="RegexOptions.IgnoreCase"/> or an inline group such as <c>(?i)</c>, under the culture it was
    /// built with (without <see cref="RegexOptions.CultureInvariant"/>). That culture cannot be read back, so a rebuilt
    /// regex would fold case under the current culture instead.
    /// </summary>
    public static void ThrowIfCannotAdd(Regex? regex, RegexOptions options)
    {
        if (regex is null)
        {
            return;
        }

        var added = options & ~regex.Options;
        if (added == RegexOptions.None || (regex.Options & RegexOptions.CultureInvariant) != 0)
        {
            return;
        }

        if ((regex.Options & RegexOptions.IgnoreCase) != 0 || TurnsOnIgnoreCaseInline(regex.ToString()))
        {
            throw new InvalidOperationException(
                $"Cannot add RegexOptions.{added.ToString().Replace(", ", " | RegexOptions.")} to a Regex that ignores case "
                + "under its own culture; rebuilding it would change its case equivalence. Create the Regex with the "
                + "options instead.");
        }
    }

    /// <summary>
    /// Whether <paramref name="pattern"/> turns on case-insensitive matching with an inline option group such as
    /// <c>(?i)</c>, <c>(?Im:...)</c> or <c>(?i-s)</c>. Escaped characters, character classes and <c>(?#...)</c> comments
    /// are skipped. A <c>#</c> comment under <see cref="RegexOptions.IgnorePatternWhitespace"/> is not, so text in one
    /// can give a false yes, which at worst makes a modifier throw.
    /// </summary>
    private static bool TurnsOnIgnoreCaseInline(string pattern)
    {
        var inCharacterClass = false;

        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];

            if (c == '\\')
            {
                i++;
            }
            else if (inCharacterClass)
            {
                inCharacterClass = c != ']';
            }
            else if (c == '[')
            {
                inCharacterClass = true;

                // A ']' straight after '[' or '[^' is a literal, not the end of the class.
                if (i + 1 < pattern.Length && pattern[i + 1] == '^')
                {
                    i++;
                }

                if (i + 1 < pattern.Length && pattern[i + 1] == ']')
                {
                    i++;
                }
            }
            else if (c == '(' && i + 1 < pattern.Length && pattern[i + 1] == '?')
            {
                if (i + 2 < pattern.Length && pattern[i + 2] == '#')
                {
                    // A comment group ends at the first ')'.
                    i = pattern.IndexOf(')', i);
                    if (i < 0)
                    {
                        return false;
                    }
                }
                else if (OptionGroupTurnsOnIgnoreCase(pattern, i + 2))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the text at <paramref name="start"/>, just after a <c>(?</c>, is an option group (<c>imnsx</c> letters in
    /// either case, an optional <c>-</c> before the ones it turns off, then <c>)</c> or <c>:</c>) that leaves
    /// <c>i</c> on.
    /// </summary>
    private static bool OptionGroupTurnsOnIgnoreCase(string pattern, int start)
    {
        var turningOn = true;
        var ignoreCase = false;

        for (var i = start; i < pattern.Length; i++)
        {
            switch (char.ToLowerInvariant(pattern[i]))
            {
                case 'i':
                    ignoreCase = turningOn;
                    break;
                case 'm' or 'n' or 's' or 'x':
                    break;
                case '-':
                    turningOn = false;
                    break;
                case ')' or ':':
                    return ignoreCase;
                default:
                    return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <paramref name="regex"/> with <paramref name="options"/> added to its own options. The regex is rebuilt,
    /// with the same pattern and match timeout, only when that changes its options, so a source-generated regex keeps
    /// its generated code unless a modifier asks for something it lacks. <see cref="ThrowIfCannotAdd"/> keeps the
    /// modifiers from asking this for a regex that ignores case under its own culture, by option or inline group.
    /// </summary>
    public static Regex WithAddedOptions(Regex regex, RegexOptions options)
    {
        var combined = regex.Options | options;
        return combined == regex.Options
            ? regex
            : new Regex(regex.ToString(), combined, regex.MatchTimeout);
    }
}
