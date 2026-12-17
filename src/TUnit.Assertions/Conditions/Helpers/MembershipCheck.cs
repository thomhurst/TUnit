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
        => collection.Contains(value)
            ? AssertionResult.Passed
            : AssertionResult.Failed(Describe(value, "is not in", collection));

    internal static AssertionResult IsNotIn<T>(T value, IEnumerable<T> collection)
        => collection.Contains(value)
            ? AssertionResult.Failed(Describe(value, "is in", collection))
            : AssertionResult.Passed;

    private static string Describe<T>(T value, string relation, IEnumerable<T> collection)
    {
        int? knownCount = collection switch
        {
            ICollection<T> items => items.Count,
            IReadOnlyCollection<T> items => items.Count,
            _ => null,
        };

        // Any other sequence is not read again for the message: it may not give its items twice, or never end.
        if (knownCount is not { } count)
        {
            return $"found {MessageValue.Format(value)}";
        }

        var preview = MessageValue.FormatItems(collection.Take(PreviewMax));
        var more = count > PreviewMax ? $", and {count - PreviewMax} more..." : "";

        return $"{MessageValue.Format(value)} {relation} [{preview}{more}]";
    }
}
