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
        => ListItems(collection, read, readCount) is { } items
            ? $"{MessageValue.Format(value)} {relation} [{items}]"
            : $"found {MessageValue.Format(value)}";

    private static string? ListItems<T>(IEnumerable<T> collection, List<T>? read, int? readCount)
    {
        try
        {
            // What was read here is not read again. Any other collection is in memory and compared by itself.
            var items = read ?? collection as ICollection<T>;

            if (items is null)
            {
                return null;
            }

            var count = read is null ? items.Count : readCount ?? (collection as System.Collections.ICollection)?.Count;
            var rest = (count - Math.Min(items.Count, PreviewMax)) switch
            {
                null => ", ...",
                > 0 and var more => $", and {more} more...",
                _ => "",
            };

            return MessageValue.FormatItems(items.Take(PreviewMax)) + rest;
        }
        catch (Exception)
        {
            // The assertion failed, also when an item throws in ToString(). Only the list is left out.
            return null;
        }
    }
}
