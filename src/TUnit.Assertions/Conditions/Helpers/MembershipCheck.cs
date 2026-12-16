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

    internal static AssertionResult IsIn<T>(T value, IEnumerable<T> collection)
        => Contains(value, collection, out var firstItems, out var count)
            ? AssertionResult.Passed
            : AssertionResult.Failed($"{MessageValue.Format(value)} is not in [{Preview(firstItems, count)}]");

    internal static AssertionResult IsNotIn<T>(T value, IEnumerable<T> collection)
        => Contains(value, collection, out var firstItems, out var count)
            ? AssertionResult.Failed($"{MessageValue.Format(value)} is in [{Preview(firstItems, count)}]")
            : AssertionResult.Passed;

    // A collection decides itself, as it may have its own comparer. Any other sequence is read once, up to the value:
    // it may be endless, or not give its items a second time for the message. Only the items to show are kept.
    private static bool Contains<T>(T value, IEnumerable<T> collection, out IEnumerable<T> firstItems, out int count)
    {
        if (collection is ICollection<T> known)
        {
            firstItems = known;
            count = known.Count;
            return known.Contains(value);
        }

        var read = new List<T>();
        firstItems = read;
        count = 0;

        foreach (var item in collection ?? throw new ArgumentNullException(nameof(collection)))
        {
            count++;
            if (read.Count < PreviewMax)
            {
                read.Add(item);
            }

            if (EqualityComparer<T>.Default.Equals(item, value))
            {
                return true;
            }
        }

        return false;
    }

    private static string Preview<T>(IEnumerable<T> firstItems, int count)
    {
        var preview = MessageValue.FormatItems(firstItems.Take(PreviewMax));
        return count <= PreviewMax ? preview : $"{preview}, and {count - PreviewMax} more...";
    }
}
