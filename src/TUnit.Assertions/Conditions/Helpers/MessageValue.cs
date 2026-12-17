namespace TUnit.Assertions.Conditions.Helpers;

internal static class MessageValue
{
    /// <summary>
    /// Formats a value for a failure message, where null and an empty or whitespace-only string would show as nothing.
    /// </summary>
    internal static string Format<T>(T value) => NullOrBlank(value) ?? $"{value}";

    // ToString() for the other items, as string.Join does: interpolation formats an IFormattable in another way.
    internal static string FormatItems<T>(IEnumerable<T> items)
        => string.Join(", ", items.Select(item => NullOrBlank(item) ?? item!.ToString()));

    private static string? NullOrBlank<T>(T value) => value switch
    {
        null => "null",
        string text when string.IsNullOrWhiteSpace(text) => $"\"{text}\"",
        _ => null,
    };
}
