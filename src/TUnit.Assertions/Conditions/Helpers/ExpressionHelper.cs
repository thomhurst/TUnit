namespace TUnit.Assertions.Conditions.Helpers;

/// <summary>
/// Helper methods for parsing and extracting information from assertion expressions.
/// Consolidates expression parsing logic to ensure consistent behavior across assertion classes.
/// </summary>
internal static class ExpressionHelper
{
    /// <summary>
    /// Extracts the source variable name from an assertion expression string.
    /// </summary>
    /// <param name="expression">The expression string, e.g., "Assert.That(variableName).IsEquivalentTo(...)"</param>
    /// <returns>The variable name, or "value" if it cannot be extracted or is a lambda expression.</returns>
    /// <example>
    /// Input: "Assert.That(myObject).IsEquivalentTo(expected)"
    /// Output: "myObject"
    ///
    /// Input: "Assert.That(async () => GetValue()).IsEquivalentTo(expected)"
    /// Output: "value"
    /// </example>
    public static string ExtractSourceVariable(string expression)
    {
        // Extract variable name from "Assert.That(variableName)" or similar
        var thatIndex = expression.IndexOf(".That(", StringComparison.Ordinal);
        if (thatIndex >= 0)
        {
            var startIndex = thatIndex + 6; // Length of ".That("
            var endIndex = FindClosingBracket(expression, startIndex);
            if (endIndex > startIndex && endIndex < expression.Length)
            {
                var variable = expression.Substring(startIndex, endIndex - startIndex);
                // Handle lambda expressions like "async () => ..." by returning "value"
                if (variable.Contains("=>") || variable.StartsWith("()", StringComparison.Ordinal))
                {
                    return "value";
                }
                return variable;
            }
        }

        return "value";
    }

    // The index of the bracket that closes the one before start, or the length of the code. Brackets of nested calls, inside
    // strings and characters, and in the format of an interpolation, which is text, do not count.
    private static int FindClosingBracket(string code, int start, bool isInterpolation = false)
    {
        var depth = 0;
        for (var i = start; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    if (depth == 0)
                    {
                        return i;
                    }

                    depth--;
                    break;
                case '"' or '\'':
                    i = FindClosingQuote(code, i);
                    break;
                case ':' when isInterpolation && depth == 0:
                    var end = code.IndexOf('}', i);
                    return end < 0 ? code.Length : end;
            }
        }

        return code.Length;
    }

    // The index of the last quote of the string or character that starts at the given quote, or the length of the code.
    private static int FindClosingQuote(string code, int start)
    {
        var quote = code[start];
        var isVerbatim = HasPrefix('@');
        var isInterpolated = HasPrefix('$');

        if (!isVerbatim && string.CompareOrdinal(code, start, "\"\"\"", 0, 3) == 0)
        {
            return FindClosingRawQuotes(code, start);
        }

        for (var i = start + 1; i < code.Length; i++)
        {
            var isDoubled = i + 1 < code.Length && code[i + 1] == code[i];

            if (isVerbatim ? code[i] == quote && isDoubled : code[i] == '\\')
            {
                i++;
            }
            else if (code[i] == quote)
            {
                return i;
            }
            else if (isInterpolated && code[i] == '{')
            {
                i = isDoubled ? i + 1 : FindClosingBracket(code, i + 1, isInterpolation: true);
            }
        }

        return code.Length;

        // $@"..." and @$"..." have both
        bool HasPrefix(char prefix) =>
            start > 0 && code[start - 1] == prefix || (start > 1 && code[start - 1] is '@' or '$' && code[start - 2] == prefix);
    }

    // A raw string ends at as many quotes as it starts with. An interpolation in it starts with as many braces as the string
    // has $ in front; fewer braces are text.
    private static int FindClosingRawQuotes(string code, int start)
    {
        var quotes = CountRepeated(code, start);
        var dollars = 0;
        while (dollars < start && code[start - dollars - 1] == '$')
        {
            dollars++;
        }

        for (var i = start + quotes; i < code.Length;)
        {
            var count = CountRepeated(code, i);
            if (code[i] == '"' && count >= quotes)
            {
                return i + quotes - 1;
            }

            i = dollars > 0 && code[i] == '{' && count >= dollars
                ? FindClosingBracket(code, i + count, isInterpolation: true)
                : i + count;
        }

        return code.Length;
    }

    // How many times the character at start is repeated.
    private static int CountRepeated(string code, int start)
    {
        var end = start;
        while (end < code.Length && code[end] == code[start])
        {
            end++;
        }

        return end - start;
    }
}
