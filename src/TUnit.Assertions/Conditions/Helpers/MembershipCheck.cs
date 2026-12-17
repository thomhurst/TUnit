using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions.Helpers;

/// <summary>
/// Decides as <see cref="Enumerable.Contains{TSource}(IEnumerable{TSource}, TSource)"/> does, and lists the items that were
/// compared. A lazy sequence is read once, up to the value: it may give other items the next time, wait, or never end.
/// </summary>
internal static class MembershipCheck
{
    private const int PreviewMax = 10;

    internal static AssertionResult IsIn<T>(T value, T[]? collection) => IsIn(value, NullAsBefore(collection));

    internal static AssertionResult IsNotIn<T>(T value, T[]? collection) => IsNotIn(value, NullAsBefore(collection));

    internal static AssertionResult IsIn<T>(T value, IEnumerable<T> collection)
        => Contains(value, collection, out var read, out var readCount)
            ? AssertionResult.Passed
            : AssertionResult.Failed(Describe(value, "is not in", collection, read, readCount));

    internal static AssertionResult IsNotIn<T>(T value, IEnumerable<T> collection)
        => Contains(value, collection, out var read, out var readCount)
            ? AssertionResult.Failed(Describe(value, "is in", collection, read, readCount))
            : AssertionResult.Passed;

    // A null array is an empty span where the compiler reads an array as a span. Any other null collection throws.
    private static IEnumerable<T> NullAsBefore<T>(T[]? collection)
#if NET
        => collection ?? [];
#else
        => collection!;
#endif

    /// <param name="read">The first items of a sequence that was read here, for the message.</param>
    /// <param name="readCount">How many items it has, or null when the value was found before its end.</param>
    private static bool Contains<T>(T value, IEnumerable<T> collection, out List<T>? read, out int? readCount)
    {
        read = null;
        readCount = null;

        if (collection is ICollection<T> known)
        {
            return known.Contains(value);
        }

        if (collection is null || OnlyContainsCanDecide(collection))
        {
            return collection!.Contains(value);
        }

        // What Enumerable.Contains does for any other sequence, keeping the first items.
        read = [];
        var count = 0;

        foreach (var item in collection)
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

        readCount = count;

        return false;
    }

    // Since .NET 10 some LINQ queries, such as OrderBy, Distinct and SelectMany, ask the collections behind them, which can have
    // a comparer. Select and Where compare item by item, as the loop above. They are known by name only, and the tests compare
    // each kind of query with Contains. An unknown query costs the list, not the result.
    private static bool OnlyContainsCanDecide<T>(IEnumerable<T> sequence)
    {
        var type = sequence.GetType();

        if (type.Assembly != typeof(Enumerable).Assembly)
        {
            return false;
        }

        return type.Name.Contains("SelectMany")
            || !(type.Name.Contains("Select") || type.Name.Contains("Where"));
    }

    private static string Describe<T>(T value, string relation, IEnumerable<T> collection, List<T>? read, int? readCount)
    {
        (IEnumerable<T>? Items, int? Count) shown = collection switch
        {
            ICollection<T> known => (known, known.Count),
            System.Collections.ICollection known => (collection, known.Count),
            _ => (read, readCount),
        };

        if (shown.Items is null)
        {
            return $"found {MessageValue.Format(value)}";
        }

        var rest = shown.Count switch
        {
            null => ", ...",
            > PreviewMax => $", and {shown.Count - PreviewMax} more...",
            _ => "",
        };

        return $"{MessageValue.Format(value)} {relation} [{MessageValue.FormatItems(shown.Items.Take(PreviewMax))}{rest}]";
    }
}
