using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that a value is equal to an expected value.
/// </summary>
// Generic implementation that works for all types.
[AssertionExtension("IsEqualTo")]
public class EqualsAssertion<TValue> : Assertion<TValue>
{
    private readonly TValue? _expected;
    private readonly IEqualityComparer<TValue>? _comparer;
    private HashSet<Type>? _ignoredTypes;
    private string? _cachedExpectedFormat;

    // Cache reflection results for better performance in deep comparison
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> FieldCache = new();

    /// <summary>
    /// Gets the expected value for this equality assertion.
    /// </summary>
    public TValue? Expected => _expected;

    /// <summary>
    /// The member types excluded via <see cref="IgnoringType{TIgnore}"/>, for assertions that delegate
    /// their comparison to another <see cref="EqualsAssertion{T}"/>.
    /// </summary>
    internal IReadOnlyCollection<Type> IgnoredTypes => _ignoredTypes ?? (IReadOnlyCollection<Type>)Array.Empty<Type>();

    // Constructor 1: Just expected value
    public EqualsAssertion(
        AssertionContext<TValue> context,
        TValue? expected)
        : base(context)
    {
        _expected = expected;
        _comparer = null;
    }

    // Constructor 2: Expected value with comparer
    public EqualsAssertion(
        AssertionContext<TValue> context,
        TValue? expected,
        IEqualityComparer<TValue> comparer)
        : base(context)
    {
        _expected = expected;
        _comparer = comparer;
    }

    /// <summary>
    /// Ignores properties/fields of the specified type during equivalence comparison.
    /// Performs deep object comparison while skipping members of the ignored type.
    /// </summary>
    public EqualsAssertion<TValue> IgnoringType<TIgnore>()
    {
        (_ignoredTypes ??= new()).Add(typeof(TIgnore));
        Context.ExpressionBuilder.Append($".IgnoringType<{typeof(TIgnore).Name}>()");
        return this;
    }

    /// <summary>
    /// Ignores properties/fields of the specified type during equivalence comparison.
    /// Non-generic version for runtime type specification.
    /// </summary>
    public EqualsAssertion<TValue> IgnoringType(Type type)
    {
        (_ignoredTypes ??= new()).Add(type);
        Context.ExpressionBuilder.Append($".IgnoringType(typeof({type.Name}))");
        return this;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TValue> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        // Deep comparison with ignored types.
        // Intentionally skips the TryFormatObjectDiff path below: StructuralDiffHelper has no
        // knowledge of the ignored-type set, so any "differs at member X" hint it produced
        // could falsely flag a member the user explicitly opted out of comparing. DeepEquals
        // already produces a member-aware failure message that respects _ignoredTypes.
        if (_ignoredTypes is { Count: > 0 })
        {
            // Use reference-based tracking to detect cycles
            var visited = new HashSet<object>(ReferenceEqualityComparer<object>.Instance);
            var result = DeepEquals(value, _expected, _ignoredTypes, visited);
            if (result.IsSuccess)
            {
                return AssertionResult._passedTask;
            }

            return Task.FromResult(AssertionResult.Failed(result.Message ?? $"received {MessageValue.Format(value)}"));
        }

        // Standard equality comparison
        var comparer = _comparer ?? EqualityComparer<TValue>.Default;

        if (comparer.Equals(value!, _expected!))
        {
            return AssertionResult._passedTask;
        }

        // Render collections with element contents so failure messages aren't "System.Int32[]".
        // Arrays and most collections use reference equality via EqualityComparer<T>.Default —
        // when references differ but contents match, surface IsEquivalentTo to the user.
        if (_comparer is null && IsFormattableCollection(value) && IsFormattableCollection(_expected))
        {
            // Materialize both once — non-replayable sequences (yield, LINQ, File.ReadLines)
            // would otherwise be exhausted by the first enumeration.
            var actualItems = Materialize((IEnumerable)value!);
            var expectedItems = Materialize((IEnumerable)_expected!);
            var actualPreview = FormatItems(actualItems);
            _cachedExpectedFormat = FormatItems(expectedItems);

            if (SequenceEqualsLists(actualItems, expectedItems))
            {
                return Task.FromResult(AssertionResult.Failed(
                    $"received {actualPreview} (same contents, different reference — use IsEquivalentTo to compare by contents)"));
            }

            return Task.FromResult(AssertionResult.Failed($"received {actualPreview}"));
        }

        // For non-primitive reference objects, surface a focused diff pointing to the first
        // differing member instead of dumping the entire serialized object. Falls through to the
        // generic "received {value}" message if no structural diff is available.
        if (_comparer is null && TryFormatObjectDiff(value, _expected, out var diffMessage))
        {
            return Task.FromResult(AssertionResult.Failed(diffMessage));
        }

        return Task.FromResult(AssertionResult.Failed($"received {MessageValue.Format(value)}"));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Structural diff is best-effort; gracefully degrades when reflection is unavailable")]
    private static bool TryFormatObjectDiff(object? actual, object? expected, out string message)
    {
        message = string.Empty;

        if (actual is null || expected is null)
        {
            return false;
        }

        var type = actual.GetType();
        // Primitives, strings, and well-known immutable types already produce useful messages
        // via the standard "received {value}" path — no need for structural inspection.
        if (TypeHelper.IsPrimitiveOrWellKnownType(type))
        {
            return false;
        }

        var diff = StructuralDiffHelper.FindFirstDifference(actual, expected);
        var formatted = StructuralDiffHelper.FormatDiff(diff);
        if (formatted is null)
        {
            return false;
        }

        message = $"received {MessageValue.Format(actual)} ({formatted})";
        return true;
    }

    private const int CollectionPreviewMax = 10;

    private static bool IsFormattableCollection(object? value)
        => value is IEnumerable && value is not string;

    // Fallback formatter used by GetExpectation when the failure path did not run
    // (e.g. when a custom comparer was supplied, or the receiver is not a collection).
    // The hot collection path in CheckAsync materializes once and calls FormatItems directly.
    private static string FormatValue(object? value) => FormatItem(value);

    private static string FormatItem(object? value)
    {
        if (value is null)
        {
            return "null";
        }

        if (value is string s)
        {
            return $"\"{s}\"";
        }

        if (value is IEnumerable enumerable)
        {
            return FormatItems(Materialize(enumerable));
        }

        return value.ToString() ?? "null";
    }

    private static List<object?> Materialize(IEnumerable source)
    {
        var list = new List<object?>();
        foreach (var item in source)
        {
            list.Add(item);
        }
        return list;
    }

    private static string FormatItems(List<object?> items)
    {
        var take = Math.Min(items.Count, CollectionPreviewMax);
        var parts = new string[take];
        for (var i = 0; i < take; i++)
        {
            parts[i] = FormatItem(items[i]);
        }

        var preview = string.Join(", ", parts);
        if (items.Count > CollectionPreviewMax)
        {
            preview += $", and {items.Count - CollectionPreviewMax} more...";
        }

        return $"[{preview}]";
    }

    private static bool SequenceEqualsLists(List<object?> actual, List<object?> expected)
    {
        if (actual.Count != expected.Count)
        {
            return false;
        }

        for (var i = 0; i < actual.Count; i++)
        {
            if (!Equals(actual[i], expected[i]))
            {
                return false;
            }
        }

        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Deep comparison requires reflection access to all public properties and fields of runtime types")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Deep comparison requires reflection access to all public properties and fields of runtime types")]
    private static (bool IsSuccess, string? Message) DeepEquals(object? actual, object? expected, HashSet<Type> ignoredTypes, HashSet<object> visited)
    {
        // Handle nulls
        if (actual == null && expected == null)
        {
            return (true, null);
        }

        if (actual == null || expected == null)
        {
            return (false, $"one value is null: actual={MessageValue.Format(actual)}, expected={MessageValue.Format(expected)}");
        }

        var type = actual.GetType();
        if (type != expected.GetType())
        {
            return (false, $"types differ: {actual.GetType().Name} vs {expected.GetType().Name}");
        }

        // Cycle detection - if we've already visited this object, assume equal to avoid infinite recursion
        if (!visited.Add(actual))
        {
            return (true, null);
        }

        // For value types and strings, use standard equality
        if (type.IsValueType || type == typeof(string))
        {
            if (!Equals(actual, expected))
            {
                return (false, $"values differ: {MessageValue.Format(actual)} vs {MessageValue.Format(expected)}");
            }

            return (true, null);
        }

        // Get all public properties (cached for performance)
        var properties = PropertyCache.GetOrAdd(type, t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance));
        foreach (var prop in properties)
        {
            // Skip if property type should be ignored
            var propType = prop.PropertyType;
            var underlyingType = Nullable.GetUnderlyingType(propType) ?? propType;
            if (ignoredTypes.Contains(underlyingType))
            {
                continue;
            }

            var actualValue = prop.GetValue(actual);
            var expectedValue = prop.GetValue(expected);

            // Recursively compare complex objects
            if (actualValue != null && !actualValue.GetType().IsValueType && actualValue.GetType() != typeof(string))
            {
                var nestedResult = DeepEquals(actualValue, expectedValue, ignoredTypes, visited);
                if (!nestedResult.IsSuccess)
                {
                    return (false, $"property {prop.Name} differs: {nestedResult.Message}");
                }
            }
            else
            {
                if (!Equals(actualValue, expectedValue))
                {
                    return (false, $"property {prop.Name} differs: {MessageValue.Format(actualValue)} vs {MessageValue.Format(expectedValue)}");
                }
            }
        }

        // Get all public fields (cached for performance)
        var fields = FieldCache.GetOrAdd(type, t => t.GetFields(BindingFlags.Public | BindingFlags.Instance));
        foreach (var field in fields)
        {
            // Skip if field type should be ignored
            var fieldType = field.FieldType;
            var underlyingType = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
            if (ignoredTypes.Contains(underlyingType))
            {
                continue;
            }

            var actualValue = field.GetValue(actual);
            var expectedValue = field.GetValue(expected);

            // Recursively compare complex objects
            if (actualValue != null && !actualValue.GetType().IsValueType && actualValue.GetType() != typeof(string))
            {
                var nestedResult = DeepEquals(actualValue, expectedValue, ignoredTypes, visited);
                if (!nestedResult.IsSuccess)
                {
                    return (false, $"field {field.Name} differs: {nestedResult.Message}");
                }
            }
            else
            {
                if (!Equals(actualValue, expectedValue))
                {
                    return (false, $"field {field.Name} differs: {MessageValue.Format(actualValue)} vs {MessageValue.Format(expectedValue)}");
                }
            }
        }

        return (true, null);
    }

    protected override string GetExpectation() => $"to be equal to {_cachedExpectedFormat ?? FormatValue(_expected)}";
}
