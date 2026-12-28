using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using TUnit.Assertions.Abstractions;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Collections;

/// <summary>
/// Single source of truth for all collection assertion logic.
/// All collection assertions delegate to these static methods.
/// </summary>
public static class CollectionChecks
{
    /// <summary>
    /// Checks if the collection is empty.
    /// The first item of a lazy sequence decides; when it exists, the sequence is read on to count up to 1000 items for
    /// the message.
    /// </summary>
    public static AssertionResult CheckIsEmpty<TItem>(ICollectionAdapter<TItem> adapter)
    {
        var counted = CountUpTo(adapter, limit: 1, failsAtLimit: true);
        if (counted.Count == 0)
        {
            return AssertionResult.Passed;
        }

        var (list, readError) = ListItems(adapter, counted);
        return AssertionResult.Failed($"collection contains items{list}", readError);
    }

    /// <summary>
    /// Checks if the collection is not empty.
    /// </summary>
    public static AssertionResult CheckIsNotEmpty<TItem>(ICollectionAdapter<TItem> adapter)
    {
        if (!adapter.IsEmpty)
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("received empty collection");
    }

    /// <summary>
    /// Checks if the collection contains the expected item.
    /// </summary>
    public static AssertionResult CheckContains<TItem>(
        ICollectionAdapter<TItem> adapter,
        TItem expected,
        IEqualityComparer<TItem>? comparer = null)
    {
        // Use optimized path if adapter supports IContainsCheck
        if (adapter is IContainsCheck<TItem> containsCheck)
        {
            if (containsCheck.Contains(expected, comparer))
            {
                return AssertionResult.Passed;
            }
        }
        else
        {
            comparer ??= EqualityComparer<TItem>.Default;
            foreach (var item in adapter.AsEnumerable())
            {
                if (comparer.Equals(item, expected))
                {
                    return AssertionResult.Passed;
                }
            }
        }

        return AssertionResult.Failed($"the item was not found in the collection");
    }

    /// <summary>
    /// Checks if the collection does not contain the expected item.
    /// </summary>
    public static AssertionResult CheckDoesNotContain<TItem>(
        ICollectionAdapter<TItem> adapter,
        TItem expected,
        IEqualityComparer<TItem>? comparer = null)
    {
        // Use optimized path if adapter supports IContainsCheck
        if (adapter is IContainsCheck<TItem> containsCheck)
        {
            if (!containsCheck.Contains(expected, comparer))
            {
                return AssertionResult.Passed;
            }
        }
        else
        {
            comparer ??= EqualityComparer<TItem>.Default;
            var found = false;
            foreach (var item in adapter.AsEnumerable())
            {
                if (comparer.Equals(item, expected))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return AssertionResult.Passed;
            }
        }

        return AssertionResult.Failed($"the item was found in the collection");
    }

    /// <summary>
    /// Checks if the collection does not contain any item matching the predicate.
    /// </summary>
    public static AssertionResult CheckDoesNotContainPredicate<TItem>(
        ICollectionAdapter<TItem> adapter,
        Func<TItem, bool> predicate)
    {
        foreach (var item in adapter.AsEnumerable())
        {
            if (predicate(item))
            {
                return AssertionResult.Failed("received item matching predicate");
            }
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if the collection contains an item matching the predicate.
    /// Returns the found item via out parameter.
    /// </summary>
    public static AssertionResult CheckContainsPredicate<TItem>(
        ICollectionAdapter<TItem> adapter,
        Func<TItem, bool> predicate,
        out TItem? foundItem)
    {
        foreach (var item in adapter.AsEnumerable())
        {
            if (predicate(item))
            {
                foundItem = item;
                return AssertionResult.Passed;
            }
        }

        foundItem = default;
        return AssertionResult.Failed("no item matching predicate found in collection");
    }

    /// <summary>
    /// Checks if the collection has the expected count.
    /// A lazy sequence is read up to one item past the expected count; when that item exists, the sequence is read on to
    /// count up to 1000 items for the message.
    /// </summary>
    public static AssertionResult CheckCount<TItem>(ICollectionAdapter<TItem> adapter, int expected)
    {
        var counted = CountUpTo(adapter, OnePast(expected), failsAtLimit: true);
        if (counted.IsTotal && counted.Count == expected)
        {
            return AssertionResult.Passed;
        }

        return Failed("received", adapter, counted);
    }

    /// <summary>
    /// Checks if the collection has at least the specified minimum number of items.
    /// A lazy sequence is read up to the minimum.
    /// </summary>
    public static AssertionResult CheckHasAtLeast<TItem>(ICollectionAdapter<TItem> adapter, int minCount)
    {
        var counted = CountUpTo(adapter, minCount, failsAtLimit: false);
        if (counted.Count >= minCount)
        {
            return AssertionResult.Passed;
        }

        return Failed("found", adapter, counted);
    }

    /// <summary>
    /// Checks if the collection has at most the specified maximum number of items.
    /// A lazy sequence is read up to one item past the maximum; when that item exists, the sequence is read on to count
    /// up to 1000 items for the message.
    /// </summary>
    public static AssertionResult CheckHasAtMost<TItem>(ICollectionAdapter<TItem> adapter, int maxCount)
    {
        var counted = CountUpTo(adapter, OnePast(maxCount), failsAtLimit: true);
        if (counted.IsTotal && counted.Count <= maxCount)
        {
            return AssertionResult.Passed;
        }

        return Failed("found", adapter, counted);
    }

    /// <summary>
    /// Checks if the collection count is between the specified minimum and maximum (inclusive).
    /// A lazy sequence is read up to one item past the maximum; when that item exists, the sequence is read on to count
    /// up to 1000 items for the message.
    /// </summary>
    public static AssertionResult CheckHasCountBetween<TItem>(ICollectionAdapter<TItem> adapter, int min, int max)
    {
        var counted = CountUpTo(adapter, OnePast(max), failsAtLimit: true);
        if (counted.IsTotal && counted.Count >= min && counted.Count <= max)
        {
            return AssertionResult.Passed;
        }

        return Failed("found", adapter, counted);
    }

    /// <summary>
    /// Checks if the collection has exactly one item.
    /// </summary>
    public static AssertionResult CheckHasSingleItem<TItem>(ICollectionAdapter<TItem> adapter)
        => CheckHasSingleItem(adapter, out _);

    /// <summary>
    /// Checks if the collection has exactly one item.
    /// Returns the single item via out parameter, captured in the only enumeration pass.
    /// The second item of a lazy sequence decides; when it exists, the sequence is read on to count up to 1000 items for
    /// the message.
    /// </summary>
    public static AssertionResult CheckHasSingleItem<TItem>(ICollectionAdapter<TItem> adapter, out TItem? singleItem)
    {
        singleItem = default;
        var counted = CountUpTo(adapter, limit: 2, failsAtLimit: true, needsFirstItem: true);
        if (counted is { Count: 1, FirstItems: null })
        {
            // A collection that knows its count: only its item is still to be read.
            counted = ReadUpTo(UnreadItems(adapter, counted), limit: 1, failsAtLimit: false, needsFirstItem: true) with { IsTotal = true };
        }

        if (counted is not { IsTotal: true, Count: 1, FirstItems: [var item] })
        {
            return Failed("received", adapter, counted, " item(s)");
        }

        singleItem = item;
        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if exactly one item in the collection matches the predicate.
    /// Returns the matching item via out parameter.
    /// </summary>
    public static AssertionResult CheckHasSingleItemPredicate<TItem>(
        ICollectionAdapter<TItem> adapter,
        Func<TItem, bool> predicate,
        out TItem? matchingItem)
    {
        matchingItem = default;
        var matchCount = 0;

        foreach (var item in adapter.AsEnumerable())
        {
            if (predicate(item))
            {
                matchCount++;
                if (matchCount == 1)
                {
                    matchingItem = item;
                }
            }
        }

        if (matchCount == 1)
        {
            return AssertionResult.Passed;
        }

        matchingItem = default;
        return AssertionResult.Failed($"{matchCount} item(s) matched the predicate");
    }

    /// <summary>
    /// Checks if all items satisfy the predicate.
    /// </summary>
    public static AssertionResult CheckAll<TItem>(
        ICollectionAdapter<TItem> adapter,
        Func<TItem, bool> predicate,
        string predicateExpression)
    {
        var index = 0;
        foreach (var item in adapter.AsEnumerable())
        {
            if (!predicate(item))
            {
                return AssertionResult.Failed($"item at index {index} with value [{item}] does not satisfy predicate");
            }
            index++;
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if any item satisfies the predicate.
    /// </summary>
    public static AssertionResult CheckAny<TItem>(
        ICollectionAdapter<TItem> adapter,
        Func<TItem, bool> predicate)
    {
        foreach (var item in adapter.AsEnumerable())
        {
            if (predicate(item))
            {
                return AssertionResult.Passed;
            }
        }

        return AssertionResult.Failed("no item satisfied the condition");
    }

    /// <summary>
    /// Checks if the collection is in ascending order.
    /// </summary>
    public static AssertionResult CheckIsInOrder<TItem>(
        ICollectionAdapter<TItem> adapter,
        IComparer<TItem>? comparer = null)
    {
        comparer ??= Comparer<TItem>.Default;

        using var enumerator = adapter.AsEnumerable().GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return AssertionResult.Passed; // Empty collection is ordered
        }

        var previous = enumerator.Current;
        var index = 1;

        while (enumerator.MoveNext())
        {
            var current = enumerator.Current;
            if (comparer.Compare(previous, current) > 0)
            {
                return AssertionResult.Failed(
                    $"item at index {index} ({MessageValue.Format(current)}) was less than previous item ({MessageValue.Format(previous)})");
            }
            previous = current;
            index++;
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if the collection is in descending order.
    /// </summary>
    public static AssertionResult CheckIsInDescendingOrder<TItem>(
        ICollectionAdapter<TItem> adapter,
        IComparer<TItem>? comparer = null)
    {
        comparer ??= Comparer<TItem>.Default;

        using var enumerator = adapter.AsEnumerable().GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return AssertionResult.Passed; // Empty collection is ordered
        }

        var previous = enumerator.Current;
        var index = 1;

        while (enumerator.MoveNext())
        {
            var current = enumerator.Current;
            if (comparer.Compare(previous, current) < 0)
            {
                return AssertionResult.Failed(
                    $"item at index {index} ({MessageValue.Format(current)}) was greater than previous item ({MessageValue.Format(previous)})");
            }
            previous = current;
            index++;
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if all items in the collection are distinct.
    /// </summary>
    public static AssertionResult CheckHasDistinctItems<TItem>(
        ICollectionAdapter<TItem> adapter,
        IEqualityComparer<TItem>? comparer = null)
    {
        comparer ??= EqualityComparer<TItem>.Default;
        var seen = new HashSet<TItem>(comparer);
        var index = 0;

        foreach (var item in adapter.AsEnumerable())
        {
            if (!seen.Add(item))
            {
                return AssertionResult.Failed($"duplicate item found at index {index}: {MessageValue.Format(item)}");
            }
            index++;
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// The number of items a failure message shows.
    /// </summary>
    private const int PreviewItems = 10;

    /// <summary>
    /// The most items of a lazy sequence that a failing assertion counts for its message: a sequence that ends within it
    /// gets its exact number, a longer one "more than 1000", so that an endless sequence still ends. An assertion with a
    /// higher limit (<c>HasAtMost(2000)</c>) reads as far as that limit.
    /// </summary>
    private const int CountedForMessage = 1000;

    /// <summary>
    /// Gets the count of a collection that knows it without reading its items: an in-memory collection,
    /// and on .NET a query with a cheap count. The adapter's own <see cref="ICountable.Count"/> is not used, as it may
    /// read the sequence; an adapter with an index knows its length. The sequence is taken from the adapter once, as an
    /// adapter may open a new one each time, and not at all from an adapter with an index, as that may copy its items.
    /// </summary>
    private static bool TryGetCount<TItem>(ICollectionAdapter<TItem> adapter, out int count, [NotNullWhen(false)] out IEnumerable<TItem>? source)
    {
        if (adapter is IIndexable<TItem> indexable)
        {
            count = indexable.Length;
            source = null;
            return true;
        }

        source = adapter.AsEnumerable();
        switch (source)
        {
            case ICollection<TItem> collection:
                count = collection.Count;
                return true;
            case IReadOnlyCollection<TItem> readOnlyCollection:
                count = readOnlyCollection.Count;
                return true;
            case ICollection nonGenericCollection:
                count = nonGenericCollection.Count;
                return true;
        }

#if NET8_0_OR_GREATER
        try
        {
            return source.TryGetNonEnumeratedCount(out count);
        }
        catch (OverflowException)
        {
            // Two long ranges concatenated: more items than an int can count, so the sequence is read.
            count = 0;
            return false;
        }
#else
        count = 0;
        return false;
#endif
    }

    /// <summary>
    /// The read limit one item past <paramref name="count"/>, at least one item: that item decides that there are more.
    /// </summary>
    private static long OnePast(int count) => Math.Max(count + 1L, 1L);

    /// <summary>
    /// Counts the items of a collection: with its own count when it knows it, otherwise with
    /// <see cref="ReadUpTo{TItem}"/>.
    /// </summary>
    private static CountedItems<TItem> CountUpTo<TItem>(
        ICollectionAdapter<TItem> adapter, long limit, bool failsAtLimit, bool needsFirstItem = false)
        => TryGetCount(adapter, out var count, out var source)
            ? new CountedItems<TItem>(count, IsTotal: true, source)
            : ReadUpTo(source, limit, failsAtLimit, needsFirstItem);

    /// <summary>
    /// The items of a collection that knows its count, of which none is read yet.
    /// </summary>
    private static IEnumerable<TItem> UnreadItems<TItem>(ICollectionAdapter<TItem> adapter, CountedItems<TItem> counted)
    {
        return counted.Source ?? ByIndex((IIndexable<TItem>) adapter);

        static IEnumerable<TItem> ByIndex(IIndexable<TItem> items)
        {
            for (var index = 0; index < items.Length; index++)
            {
                yield return items[index];
            }
        }
    }

    /// <summary>
    /// Counts the items of a sequence in one pass, up to <paramref name="limit"/> items. When reaching the limit fails the
    /// assertion, it reads on to count the items for the message, up to <see cref="CountedForMessage"/> and one more that
    /// shows that the sequence goes on. From the limit on, the assertion has failed already, so an exception of the sequence
    /// is for the message. Before it, and in an assertion that passes at the limit, the count is not known: it throws.
    /// </summary>
    private static CountedItems<TItem> ReadUpTo<TItem>(IEnumerable<TItem> source, long limit, bool failsAtLimit, bool needsFirstItem = false)
    {
        if (limit <= 0)
        {
            return new CountedItems<TItem>(0, IsTotal: false);
        }

        var readLimit = failsAtLimit ? Math.Max(limit, CountedForMessage + 1) : limit;
        var (counted, thrown) = Read(source, limit, readLimit, needsFirstItem);

        if (thrown is not null && (!failsAtLimit || counted.Count < limit))
        {
            ExceptionDispatchInfo.Capture(thrown).Throw();
        }

        return counted;
    }

    /// <summary>
    /// Reads a sequence up to <paramref name="readLimit"/> items and disposes its enumerator. The first items are kept for
    /// the message; the others are only counted, without reading <c>Current</c>. A count does not need <c>Current</c>, so
    /// when it throws, the list ends there and the count goes on to <paramref name="limit"/>. Past the limit, items are only
    /// read for the message, so that ends as well. An exception of the sequence itself is returned, not thrown.
    /// </summary>
    /// <param name="source">The sequence.</param>
    /// <param name="limit">The number of items that decides the assertion.</param>
    /// <param name="readLimit">The number of items to read at most.</param>
    /// <param name="needsFirstItem">Whether the assertion returns the first item: then its <c>Current</c> is part of the sequence.</param>
    private static (CountedItems<TItem> Counted, Exception? Thrown) Read<TItem>(
        IEnumerable<TItem> source, long limit, long readLimit, bool needsFirstItem = false)
    {
        IEnumerator<TItem>? enumerator = null;
        List<TItem>? firstItems = null;
        Exception? itemError = null;
        Exception? thrown = null;
        var read = 0L;
        var isTotal = false;

        try
        {
            enumerator = source.GetEnumerator();
            while (read < readLimit && (itemError is null || read < limit))
            {
                if (!enumerator.MoveNext())
                {
                    isTotal = true;
                    break;
                }

                if (read < PreviewItems && itemError is null)
                {
                    firstItems ??= new List<TItem>((int) Math.Min(limit, PreviewItems));
                    itemError = AddCurrent(enumerator, firstItems);
                    if (itemError is not null && needsFirstItem && read == 0)
                    {
                        thrown = itemError;
                        break;
                    }
                }

                read++;
            }
        }
        catch (Exception exception)
        {
            thrown = exception;
            isTotal = true;
        }

        try
        {
            // A using would replace an exception of the read, also a cancellation, by one of the disposal.
            enumerator?.Dispose();
        }
        catch (Exception exception)
        {
            thrown = CancellationOrFirst(thrown, exception);
        }

        return (new CountedItems<TItem>(read, isTotal, source, firstItems, CancellationOrFirst(itemError, thrown)), thrown);
    }

    /// <summary>
    /// Adds the current item to the items for the message, or returns the exception: counting does not need the item.
    /// </summary>
    private static Exception? AddCurrent<TItem>(IEnumerator<TItem> enumerator, List<TItem> items)
    {
        try
        {
            items.Add(enumerator.Current);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    /// <summary>
    /// Of two exceptions, the one that counts: a cancellation, otherwise the first.
    /// </summary>
    private static Exception? CancellationOrFirst(Exception? first, Exception? second)
        => second is OperationCanceledException ? second : first ?? second;

    /// <summary>
    /// The failure of a count check: "found 0", "received 3 item(s): [a, b, c]", "found 15: [1, ..., 10, and 5 more...]",
    /// or "found more than 1000: [1, ..., 10, ...]" when a lazy sequence was not read to its end.
    /// </summary>
    private static AssertionResult Failed<TItem>(string verb, ICollectionAdapter<TItem> adapter, CountedItems<TItem> counted, string unit = "")
    {
        var number = counted.IsTotal ? $"{counted.Count}" : $"more than {counted.Count - 1}";
        var (list, readError) = ListItems(adapter, counted);
        return AssertionResult.Failed($"{verb} {number}{unit}{list}", readError);
    }

    /// <summary>
    /// The end of a failure message, ": [a, b, c]": up to ten items, and how many there are more. A sequence that threw
    /// while it was read for the message ends the list there; the message names the exception, which is also returned. A
    /// cancellation is thrown: a canceled test did not fail.
    /// </summary>
    private static (string List, Exception? ReadError) ListItems<TItem>(ICollectionAdapter<TItem> adapter, CountedItems<TItem> counted)
    {
        if (counted.Count == 0)
        {
            return ("", null);
        }

        var read = counted;
        if (counted.FirstItems is null)
        {
            // Not more items than the count: another thread may have added some since.
            var listed = Math.Min(counted.Count, PreviewItems);
            read = Read(UnreadItems(adapter, counted), limit: 0, readLimit: listed).Counted with { Count = counted.Count, IsTotal = true };
        }

        if (read.ReadError is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(read.ReadError).Throw();
        }

        var items = read.FirstItems ?? [];
        var rest = read.ReadError is not null && items.Count < PreviewItems ? ""
            : !read.IsTotal ? ", ..."
            : read.Count > items.Count ? $", and {read.Count - items.Count} more..."
            : "";
        var list = items.Count == 0 ? "" : ListOrNothing(() => MessageValue.FormatItems(items) + rest);
        var threw = read.ReadError is null ? "" : $", then the sequence threw {read.ReadError.GetType().Name}";
        return (list + threw, read.ReadError);
    }

    /// <summary>
    /// The list of items for a failure message, as ": [...]". The assertion fails also when an item throws in ToString():
    /// only the list is left out. Formatting is not reading, so a cancellation thrown there is left out too.
    /// </summary>
    private static string ListOrNothing(Func<string> list)
    {
        try
        {
            return $": [{list()}]";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// The number of items counted, and what was read of a sequence for a failure message.
    /// </summary>
    /// <param name="Count">The number of items counted.</param>
    /// <param name="IsTotal">Whether <paramref name="Count"/> is the number of all items, not only of the items read.</param>
    /// <param name="Source">The sequence taken from the adapter; null for an adapter with an index.</param>
    /// <param name="FirstItems">The first items read, at most <see cref="PreviewItems"/>; null when no item was read.</param>
    /// <param name="ReadError">The exception that counts of those thrown while reading, also by <c>Current</c>.</param>
    private readonly record struct CountedItems<TItem>(
        long Count, bool IsTotal, IEnumerable<TItem>? Source = null, List<TItem>? FirstItems = null, Exception? ReadError = null);

    // ========================================
    // Dictionary-specific checks
    // ========================================

    /// <summary>
    /// Checks if the dictionary contains the specified key.
    /// </summary>
    public static AssertionResult CheckContainsKey<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        TKey key)
    {
        if (adapter.ContainsKey(key))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed($"the key [{key}] was not found in the dictionary");
    }

    /// <summary>
    /// Checks if the dictionary does not contain the specified key.
    /// </summary>
    public static AssertionResult CheckDoesNotContainKey<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        TKey key)
    {
        if (!adapter.ContainsKey(key))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed($"the key [{key}] was found in the dictionary");
    }

    /// <summary>
    /// Checks if the dictionary contains the specified value.
    /// </summary>
    public static AssertionResult CheckContainsValue<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        TValue value,
        IEqualityComparer<TValue>? comparer = null)
    {
        if (adapter.ContainsValue(value, comparer))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed($"the value [{value}] was not found in the dictionary");
    }

    /// <summary>
    /// Checks if the dictionary does not contain the specified value.
    /// </summary>
    public static AssertionResult CheckDoesNotContainValue<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        TValue value,
        IEqualityComparer<TValue>? comparer = null)
    {
        if (!adapter.ContainsValue(value, comparer))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed($"the value [{value}] was found in the dictionary");
    }

    /// <summary>
    /// Checks if the dictionary contains the specified key with the specified value.
    /// </summary>
    public static AssertionResult CheckContainsKeyWithValue<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        TKey key,
        TValue expectedValue,
        IEqualityComparer<TValue>? comparer = null)
    {
        if (!adapter.TryGetValue(key, out var actualValue))
        {
            return AssertionResult.Failed($"the key [{key}] was not found in the dictionary");
        }

        comparer ??= EqualityComparer<TValue>.Default;
        if (comparer.Equals(actualValue!, expectedValue))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed($"the key [{key}] had value [{actualValue}] instead of [{expectedValue}]");
    }

    /// <summary>
    /// Checks if all keys in the dictionary satisfy the predicate.
    /// </summary>
    public static AssertionResult CheckAllKeys<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        Func<TKey, bool> predicate)
    {
        foreach (var key in adapter.Keys)
        {
            if (!predicate(key))
            {
                return AssertionResult.Failed($"key [{key}] does not satisfy the predicate");
            }
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if all values in the dictionary satisfy the predicate.
    /// </summary>
    public static AssertionResult CheckAllValues<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        Func<TValue, bool> predicate)
    {
        foreach (var value in adapter.Values)
        {
            if (!predicate(value))
            {
                return AssertionResult.Failed($"value [{value}] does not satisfy the predicate");
            }
        }

        return AssertionResult.Passed;
    }

    /// <summary>
    /// Checks if any key in the dictionary satisfies the predicate.
    /// </summary>
    public static AssertionResult CheckAnyKey<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        Func<TKey, bool> predicate)
    {
        foreach (var key in adapter.Keys)
        {
            if (predicate(key))
            {
                return AssertionResult.Passed;
            }
        }

        return AssertionResult.Failed("no key satisfied the predicate");
    }

    /// <summary>
    /// Checks if any value in the dictionary satisfies the predicate.
    /// </summary>
    public static AssertionResult CheckAnyValue<TKey, TValue>(
        IDictionaryAdapter<TKey, TValue> adapter,
        Func<TValue, bool> predicate)
    {
        foreach (var value in adapter.Values)
        {
            if (predicate(value))
            {
                return AssertionResult.Passed;
            }
        }

        return AssertionResult.Failed("no value satisfied the predicate");
    }

    // ========================================
    // Set-specific checks
    // ========================================

    /// <summary>
    /// Checks if the set is a subset of the specified collection.
    /// </summary>
    public static AssertionResult CheckIsSubsetOf<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (adapter.IsSubsetOf(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("the set is not a subset of the specified collection");
    }

    /// <summary>
    /// Checks if the set is a superset of the specified collection.
    /// </summary>
    public static AssertionResult CheckIsSupersetOf<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (adapter.IsSupersetOf(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("the set is not a superset of the specified collection");
    }

    /// <summary>
    /// Checks if the set is a proper subset of the specified collection.
    /// </summary>
    public static AssertionResult CheckIsProperSubsetOf<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (adapter.IsProperSubsetOf(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("the set is not a proper subset of the specified collection");
    }

    /// <summary>
    /// Checks if the set is a proper superset of the specified collection.
    /// </summary>
    public static AssertionResult CheckIsProperSupersetOf<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (adapter.IsProperSupersetOf(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("the set is not a proper superset of the specified collection");
    }

    /// <summary>
    /// Checks if the set overlaps with the specified collection.
    /// </summary>
    public static AssertionResult CheckOverlaps<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (adapter.Overlaps(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("the set does not overlap with the specified collection");
    }

    /// <summary>
    /// Checks if the set does not overlap with the specified collection.
    /// </summary>
    public static AssertionResult CheckDoesNotOverlap<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (!adapter.Overlaps(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("the set overlaps with the specified collection");
    }

    /// <summary>
    /// Checks if the set equals the specified collection (same elements, regardless of order).
    /// </summary>
    public static AssertionResult CheckSetEquals<TItem>(
        ISetAdapter<TItem> adapter,
        IEnumerable<TItem> other)
    {
        if (adapter.SetEquals(other))
        {
            return AssertionResult.Passed;
        }

        return AssertionResult.Failed("received set does not equal the specified collection");
    }
}
