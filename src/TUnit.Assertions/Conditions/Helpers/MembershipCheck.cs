using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions.Helpers;

internal static class MembershipCheck
{
    private const int PreviewMax = 10;

    // A null array holds nothing, as when it is read as a span. Any other null collection throws.
    internal static AssertionResult IsIn<T>(T value, T[]? collection)
        => IsIn(value, (IEnumerable<T>) (collection ?? []));

    internal static AssertionResult IsNotIn<T>(T value, T[]? collection)
        => IsNotIn(value, (IEnumerable<T>) (collection ?? []));

    // Contains decides: a set has its own comparer, and a query over a set can use it too.
    internal static AssertionResult IsIn<T>(T value, IEnumerable<T> collection)
    {
        if (collection.Contains(value))
        {
            return AssertionResult.Passed;
        }

        // The collection was read to its end, so it can be read once more for the message.
        return AssertionResult.Failed(ListItems(collection) is { } items
            ? $"{MessageValue.Format(value)} is not in [{items}]"
            : $"found {MessageValue.Format(value)}");
    }

    internal static AssertionResult IsNotIn<T>(T value, IEnumerable<T> collection)
    {
        if (!collection.Contains(value))
        {
            return AssertionResult.Passed;
        }

        // A lazy sequence is not read past the value: it may wait for its next item, or never end.
        var isInMemory = collection is ICollection<T> or System.Collections.ICollection;

        return AssertionResult.Failed(isInMemory && ListItems(collection) is { } items
            ? $"{MessageValue.Format(value)} is in [{items}]"
            : $"found {MessageValue.Format(value)}");
    }

    private static string? ListItems<T>(IEnumerable<T> collection)
    {
        try
        {
            var items = collection as ICollection<T> ?? collection.ToList();
            var preview = MessageValue.FormatItems(items.Take(PreviewMax));

            return items.Count > PreviewMax ? $"{preview}, and {items.Count - PreviewMax} more..." : preview;
        }
        catch (Exception)
        {
            // Not every sequence gives its items twice. The assertion failed already, so only the list is left out.
            return null;
        }
    }
}
