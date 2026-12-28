using System.Text;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that a string is equal to an expected value.
/// Supports string comparison options like case-insensitivity, trimming, etc.
/// </summary>
[AssertionExtension("IsEqualTo")]
public class StringEqualsAssertion : Assertion<string>
{
    private readonly string? _expected;
    private readonly IEqualityComparer<string>? _comparer;
    private StringComparison _comparison = StringComparison.Ordinal;
    private bool _trimming;
    private bool _nullAndEmptyEquality;
    private bool _ignoringWhitespace;

    public StringEqualsAssertion(
        AssertionContext<string> context,
        string? expected)
        : base(context)
    {
        _expected = expected;
    }

    public StringEqualsAssertion(
        AssertionContext<string> context,
        string? expected,
        StringComparison comparison)
        : base(context)
    {
        _expected = expected;
        _comparison = comparison;
    }

    public StringEqualsAssertion(
        AssertionContext<string> context,
        string? expected,
        IEqualityComparer<string> comparer)
        : base(context)
    {
        _expected = expected;
        _comparer = comparer;
    }

    /// <summary>
    /// Makes the comparison case-insensitive.
    /// </summary>
    public StringEqualsAssertion IgnoringCase()
    {
        _comparison = StringComparison.OrdinalIgnoreCase;
        Context.ExpressionBuilder.Append(".IgnoringCase()");
        return this;
    }

    /// <summary>
    /// Specifies a custom string comparison type.
    /// </summary>
    public StringEqualsAssertion WithComparison(StringComparison comparison)
    {
        _comparison = comparison;
        Context.ExpressionBuilder.Append($".WithComparison({comparison})");
        return this;
    }

    /// <summary>
    /// Trims both strings before comparing.
    /// </summary>
    public StringEqualsAssertion WithTrimming()
    {
        _trimming = true;
        Context.ExpressionBuilder.Append(".WithTrimming()");
        return this;
    }

    /// <summary>
    /// Treats null and empty string as equal.
    /// </summary>
    public StringEqualsAssertion WithNullAndEmptyEquality()
    {
        _nullAndEmptyEquality = true;
        Context.ExpressionBuilder.Append(".WithNullAndEmptyEquality()");
        return this;
    }

    /// <summary>
    /// Removes all whitespace from both strings before comparing.
    /// </summary>
    public StringEqualsAssertion IgnoringWhitespace()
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

        var actualValue = value;
        var expectedValue = _expected;

        if (_trimming)
        {
            actualValue = actualValue?.Trim();
            expectedValue = expectedValue?.Trim();
        }

        if (_ignoringWhitespace)
        {
            actualValue = actualValue != null ? RemoveWhitespace(actualValue) : null;
            expectedValue = expectedValue != null ? RemoveWhitespace(expectedValue) : null;
        }

        if (_nullAndEmptyEquality)
        {
            actualValue = string.IsNullOrEmpty(actualValue) ? null : actualValue;
            expectedValue = string.IsNullOrEmpty(expectedValue) ? null : expectedValue;
        }

        // When a custom comparer is provided, use it directly
        if (_comparer != null)
        {
            if (_comparer.Equals(actualValue!, expectedValue!))
            {
                return AssertionResult._passedTask;
            }

            return Task.FromResult(AssertionResult.Failed($"found {Quote(value)}"));
        }

        if (string.Equals(actualValue, expectedValue, _comparison))
        {
            return AssertionResult._passedTask;
        }

        // Build detailed error message for string comparison failures
        var errorMessage = BuildStringDifferenceMessage(value, actualValue, expectedValue);
        return Task.FromResult(AssertionResult.Failed(errorMessage));
    }

    private string BuildStringDifferenceMessage(string? originalValue, string? actualValue, string? expectedValue)
    {
        // Use line-based diff for multiline strings
        if (LineDiffHelper.ShouldUseLineDiff(actualValue, expectedValue))
        {
            var diffResult = LineDiffHelper.GenerateDiff(actualValue!, expectedValue!, _comparison);
            return diffResult.FormattedDiff;
        }

        // For simple cases, just show the value
        if (actualValue == null || expectedValue == null ||
            (actualValue.Length <= 100 && expectedValue.Length <= 100))
        {
            return $"received {Quote(originalValue)}";
        }

        // Find the first index where the strings differ
        int diffIndex = -1;
        int minLength = Math.Min(actualValue.Length, expectedValue.Length);

        for (int i = 0; i < minLength; i++)
        {
            if (!CharEquals(actualValue[i], expectedValue[i]))
            {
                diffIndex = i;
                break;
            }
        }

        // If no difference found in common length, the difference is at the end
        if (diffIndex == -1 && actualValue.Length != expectedValue.Length)
        {
            diffIndex = minLength;
        }

        // If still no difference found, just show the value (shouldn't happen)
        if (diffIndex == -1)
        {
            return $"received {Quote(originalValue)}";
        }

        // Build the message with truncation and diff display
        var message = new StringBuilder();
        message.Append($"received \"{TruncateString(originalValue, 99)}\" which differs at index {diffIndex}:");
        message.AppendLine();

        // Show context around the difference (about 24 chars before and 26 after)
        int contextStart = Math.Max(0, diffIndex - 24);
        int contextEnd = Math.Min(expectedValue.Length, Math.Min(actualValue.Length, diffIndex + 27));

        // Build the diff display with arrows
#if NET8_0_OR_GREATER
        var expectedContextLength = Math.Min(contextEnd - contextStart, expectedValue.Length - contextStart);
        var actualContextLength = Math.Min(contextEnd - contextStart, actualValue.Length - contextStart);
        var expectedContext = expectedValue.AsSpan(contextStart, expectedContextLength);
        var actualContext = actualValue.AsSpan(contextStart, actualContextLength);
#else
        var expectedContext = expectedValue.Substring(contextStart, Math.Min(contextEnd - contextStart, expectedValue.Length - contextStart));
        var actualContext = actualValue.Substring(contextStart, Math.Min(contextEnd - contextStart, actualValue.Length - contextStart));
#endif

        // Calculate arrow position (relative to context start + prefix + opening quote)
        int arrowPosition = diffIndex - contextStart;
        string arrow = new string(' ', arrowPosition + 4); // +3 for "   " prefix, +1 for opening quote

        message.AppendLine($"{arrow}↓");
#if NET8_0_OR_GREATER
        message.AppendLine($"   \"{TruncateSpan(actualContext, 50)}\"");
        message.AppendLine($"   \"{TruncateSpan(expectedContext, 50)}\"");
#else
        message.AppendLine($"   \"{TruncateString(actualContext, 50)}\"");
        message.AppendLine($"   \"{TruncateString(expectedContext, 50)}\"");
#endif
        message.Append($"{arrow}↑");

        return message.ToString();
    }

    private bool CharEquals(char a, char b)
    {
        if (_comparison == StringComparison.Ordinal || _comparison == StringComparison.InvariantCulture)
        {
            return a == b;
        }

        if (_comparison == StringComparison.OrdinalIgnoreCase || _comparison == StringComparison.InvariantCultureIgnoreCase)
        {
            return char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
        }

        return string.Compare(a.ToString(), b.ToString(), _comparison) == 0;
    }

    private static string TruncateString(string? str, int maxLength)
    {
        if (str == null || str.Length <= maxLength)
        {
            return str ?? "";
        }

#if NET8_0_OR_GREATER
        return string.Concat(str.AsSpan(0, maxLength), "…");
#else
        return str.Substring(0, maxLength) + "…";
#endif
    }

#if NET8_0_OR_GREATER
    private static string TruncateSpan(ReadOnlySpan<char> span, int maxLength)
    {
        if (span.Length <= maxLength)
        {
            return new string(span);
        }

        return string.Concat(span.Slice(0, maxLength), "…");
    }
#endif

    protected override string GetExpectation()
    {
        var comparisonDesc = _comparison == StringComparison.Ordinal
            ? ""
            : $" ({_comparison})";
        var expected = Quote(_expected == null ? null : TruncateString(_expected, 99));
        return $"to be equal to {expected}{comparisonDesc}";
    }

    private static string Quote(string? value) => value == null ? "null" : $"\"{value}\"";

    private static string RemoveWhitespace(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

#if NETSTANDARD2_0
        // Use LINQ for netstandard2.0 compatibility
        return string.Concat(input.Where(c => !char.IsWhiteSpace(c)));
#elif NET8_0_OR_GREATER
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
#else
        // Use StringBuilder for other targets
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
#endif
    }
}
