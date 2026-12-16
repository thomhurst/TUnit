namespace TUnit.Assertions.Conditions.Helpers;

internal static class MessageValue
{
    /// <summary>
    /// Formats a value for a failure message, where null and an empty or whitespace-only string would show as nothing.
    /// </summary>
    internal static string Format<T>(T value) => value switch
    {
        null => "null",
        string text when string.IsNullOrWhiteSpace(text) => $"\"{text}\"",
        _ => $"{value}",
    };

    internal static string FormatItems<T>(IEnumerable<T> items) => string.Join(", ", items.Select(Format));
}
