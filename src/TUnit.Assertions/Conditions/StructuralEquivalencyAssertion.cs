using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that two objects are structurally equivalent by comparing their properties and fields.
/// Supports partial equivalency, member exclusion and per-type comparers.
/// </summary>
[RequiresUnreferencedCode("Uses reflection to compare object properties and fields.")]
public class StructuralEquivalencyAssertion<TValue> : Assertion<TValue>
{
    private readonly object? _expected;
    private readonly string? _expectedExpression;
    private bool _usePartialEquivalency;
    private readonly HashSet<string> _ignoredMembers = new();
    private readonly HashSet<Type> _ignoredTypes = new();

    // Left null until a comparer is registered, so an assertion that uses none pays a single
    // null check per leaf and allocates nothing extra.
    private Dictionary<Type, Func<object?, object?, bool>>? _comparers;

    public StructuralEquivalencyAssertion(
        AssertionContext<TValue> context,
        object? expected,
        string? expectedExpression = null)
        : base(context)
    {
        _expected = expected;
        _expectedExpression = expectedExpression;
    }

    /// <summary>
    /// Enables partial equivalency mode where only properties/fields present on the expected object are compared.
    /// </summary>
    public StructuralEquivalencyAssertion<TValue> WithPartialEquivalency()
    {
        _usePartialEquivalency = true;
        Context.ExpressionBuilder.Append(".WithPartialEquivalency()");
        return this;
    }

    /// <summary>
    /// Ignores a specific member path during equivalency comparison.
    /// </summary>
    public StructuralEquivalencyAssertion<TValue> IgnoringMember(string memberPath)
    {
        _ignoredMembers.Add(memberPath);
        Context.ExpressionBuilder.Append($".IgnoringMember(\"{memberPath}\")");
        return this;
    }

    /// <summary>
    /// Ignores all properties/fields of a specific type during equivalency comparison.
    /// </summary>
    public StructuralEquivalencyAssertion<TValue> IgnoringType<T>()
    {
        return IgnoringType(typeof(T));
    }

    /// <summary>
    /// Ignores all properties/fields of a specific type during equivalency comparison.
    /// </summary>
    public StructuralEquivalencyAssertion<TValue> IgnoringType(Type type)
    {
        _ignoredTypes.Add(type);
        Context.ExpressionBuilder.Append($".IgnoringType<{type.Name}>()");
        return this;
    }

    /// <summary>
    /// Compares every value whose declared type is <typeparamref name="T"/> with the given comparer
    /// instead of <see cref="object.Equals(object?, object?)"/>, wherever it appears in the graph.
    /// A type with a comparer is a leaf: the comparer decides, and the walk does not descend into
    /// its members.
    /// </summary>
    /// <remarks>
    /// The declared type is the property or field type for a member, the collection's declared
    /// element type for an item, and the asserted type at the root. Where that is
    /// <see cref="object"/>, or a collection declares no element type, the runtime type stands in
    /// when both sides share it. A type excluded with <c>IgnoringType</c> is never handed to its
    /// comparer. A nullable value type and its underlying type name the same comparer, so
    /// <c>Using&lt;DateTime?&gt;</c> and <c>Using&lt;DateTime&gt;</c> are interchangeable. A leaf whose two sides are not both of
    /// <typeparamref name="T"/> — the expected value at the root, or a member typed differently on
    /// each side — is compared as it would be with no comparer registered. The same instance on
    /// both sides is equivalent to itself without consulting the comparer, as an equality comparer
    /// must treat every value as equal to itself.
    /// </remarks>
    public StructuralEquivalencyAssertion<TValue> Using<T>(IEqualityComparer<T> comparer)
    {
        if (comparer == null)
        {
            throw new ArgumentNullException(nameof(comparer));
        }

        RegisterComparer(typeof(T), (actual, expected) => comparer.Equals((T)actual!, (T)expected!));
        Context.ExpressionBuilder.Append($".Using<{typeof(T).Name}>({comparer.GetType().Name})");
        return this;
    }

    /// <summary>
    /// Compares every value whose declared type is <typeparamref name="T"/> with the given predicate
    /// instead of <see cref="object.Equals(object?, object?)"/>, wherever it appears in the graph.
    /// A type with a comparer is a leaf: the predicate decides, and the walk does not descend into
    /// its members.
    /// </summary>
    /// <remarks>
    /// The declared type is the property or field type for a member, the collection's declared
    /// element type for an item, and the asserted type at the root. Where that is
    /// <see cref="object"/>, or a collection declares no element type, the runtime type stands in
    /// when both sides share it. A type excluded with <c>IgnoringType</c> is never handed to its
    /// comparer. A nullable value type and its underlying type name the same comparer, so
    /// <c>Using&lt;DateTime?&gt;</c> and <c>Using&lt;DateTime&gt;</c> are interchangeable. A leaf whose two sides are not both of
    /// <typeparamref name="T"/> — the expected value at the root, or a member typed differently on
    /// each side — is compared as it would be with no comparer registered. The same instance on
    /// both sides is equivalent to itself without consulting the comparer, as an equality comparer
    /// must treat every value as equal to itself.
    /// </remarks>
    public StructuralEquivalencyAssertion<TValue> Using<T>(Func<T?, T?, bool> equalityPredicate)
    {
        if (equalityPredicate == null)
        {
            throw new ArgumentNullException(nameof(equalityPredicate));
        }

        RegisterComparer(typeof(T), (actual, expected) => equalityPredicate((T)actual!, (T)expected!));
        Context.ExpressionBuilder.Append($".Using<{typeof(T).Name}>(predicate)");
        return this;
    }

    /// <summary>
    /// Compares every <see cref="DateTime"/> in the graph with the given tolerance. Shorthand for
    /// <see cref="Using{T}(Func{T, T, bool})"/> with a <see cref="DateTime"/> predicate; it does not
    /// affect <see cref="DateTimeOffset"/>, <see cref="TimeSpan"/> or floating point members, which
    /// each need their own comparer.
    /// </summary>
    /// <remarks>
    /// It reaches a <see cref="DateTime"/> and a <c>DateTime?</c> alike, and the items of a
    /// collection whose declared element type is either of those. A <see cref="DateTime"/> held
    /// where the declared type is <see cref="object"/>, or in a collection that declares no
    /// element type, is reached through its runtime type. A leaf whose two sides are not
    /// both <see cref="DateTime"/> is compared as it would be with no tolerance given.
    /// </remarks>
    public StructuralEquivalencyAssertion<TValue> WithTolerance(TimeSpan tolerance)
    {
        if (tolerance < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Tolerance cannot be negative.");
        }

        RegisterComparer(typeof(DateTime), (actual, expected) =>
            ((DateTime)actual! - (DateTime)expected!).Duration() <= tolerance);
        Context.ExpressionBuilder.Append($".WithTolerance({tolerance})");
        return this;
    }

    /// <summary>
    /// Stores a comparer against a type. A second registration for the same type replaces the first,
    /// which keeps every fluent configuration method on this class free of configuration-time
    /// failures.
    /// </summary>
    /// <remarks>
    /// The key is normalised to the underlying type of a nullable value type, which is the key
    /// <see cref="TryGetComparer"/> looks up. Without it, <c>Using&lt;DateTime?&gt;</c> would
    /// register under <c>DateTime?</c> while every member of that type looks up <c>DateTime</c>,
    /// and the comparer would silently never run.
    /// </remarks>
    private void RegisterComparer(Type type, Func<object?, object?, bool> comparer)
    {
        _comparers ??= new Dictionary<Type, Func<object?, object?, bool>>();
        _comparers[NormalizeComparerType(type)] = comparer;
    }

    /// <summary>
    /// Reduces a nullable value type to the type a comparer is keyed by, so that registration and
    /// lookup agree whichever side spelled the type as nullable.
    /// </summary>
    private static Type NormalizeComparerType(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    /// <summary>
    /// Finds the comparer registered for a declared type. The match is exact — a comparer registered
    /// for a derived type is not used for a member declared as its base, and vice versa — so the
    /// member's declared type alone tells a reader which comparer runs. A nullable value type
    /// resolves to the comparer of its underlying type, as <see cref="ShouldIgnoreType"/> does.
    /// </summary>
    /// <param name="declaredType">
    /// The static type the two values were read through, or the runtime type that stands in for it
    /// (see <see cref="GetComparerLookupType"/>).
    /// </param>
    /// <param name="comparer">The comparer registered for that type, when there is one.</param>
    /// <param name="comparerType">
    /// The type the comparer was registered for, which is also the type its delegate casts its
    /// arguments to. The caller checks both values against it before invoking the comparer.
    /// </param>
    private bool TryGetComparer(
        [NotNullWhen(true)] Type? declaredType,
        [NotNullWhen(true)] out Func<object?, object?, bool>? comparer,
        [NotNullWhen(true)] out Type? comparerType)
    {
        if (_comparers == null || declaredType == null)
        {
            comparer = null;
            comparerType = null;
            return false;
        }

        comparerType = NormalizeComparerType(declaredType);
        if (_comparers.TryGetValue(comparerType, out comparer))
        {
            return true;
        }

        comparerType = null;
        return false;
    }

    /// <summary>
    /// Picks the type a comparer is looked up by. That is the declared type, except where the
    /// declared type says nothing about the value: <see cref="object"/>, or no declared type at all,
    /// as for the items of a non-generic enumerable. There the runtime type stands in, when both
    /// sides share it, so a comparer still reaches a <see cref="DateTime"/> held in an
    /// <c>object</c> member or in a <c>Dictionary&lt;string, object&gt;</c>.
    /// </summary>
    private static Type? GetComparerLookupType(Type? declaredType, object actual, object expected)
    {
        if (declaredType != null && declaredType != typeof(object))
        {
            return declaredType;
        }

        var runtimeType = actual.GetType();
        return runtimeType == expected.GetType() ? runtimeType : null;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TValue> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}: {exception.Message}", exception));
        }

        var result = CompareObjects(
            value,
            _expected,
            "",
            new HashSet<object>(ReferenceEqualityComparer<object>.Instance),
            new HashSet<object>(ReferenceEqualityComparer<object>.Instance),
            typeof(TValue));
        return Task.FromResult(result);
    }

    /// <param name="declaredType">
    /// The static type the two values were read through: the asserted type at the root, the
    /// property or field type for a member, the element type for a collection item. Null where
    /// there is none, such as the items of a non-generic enumerable. Only used to resolve a
    /// registered comparer.
    /// </param>
    internal AssertionResult CompareObjects(
        object? actual,
        object? expected,
        string path,
        HashSet<object> visitedActual,
        HashSet<object>? visitedExpected = null,
        Type? declaredType = null)
    {
        // Check for ignored paths
        if (_ignoredMembers.Contains(path))
        {
            return AssertionResult.Passed;
        }

        // The same instance (or both null) is equivalent to itself. Reading its members twice could
        // disagree when a getter is not stable between reads.
        if (ReferenceEquals(actual, expected))
        {
            return AssertionResult.Passed;
        }

        if (actual == null)
        {
            return AssertionResult.Failed($"Property {path} did not match{Environment.NewLine}Expected: {expected}{Environment.NewLine}Received: null");
        }

        if (expected == null)
        {
            return AssertionResult.Failed($"Property {path} did not match{Environment.NewLine}Expected: null{Environment.NewLine}Received: {actual.GetType().Name}");
        }

        // A registered comparer replaces the comparison for this value entirely: it runs before
        // the Equals path below, which is what lets a tolerance reach a DateTime nested anywhere
        // in the graph, and it ends the walk here. Descending as well would run two comparisons
        // over the same value that are free to disagree.
        //
        // Both sides are known non-null by this point. A leaf with a null on one side only is
        // already a mismatch, and handing that null to a comparer written for a non-null value —
        // every comparer for a value type, and most for a reference type — would turn a readable
        // failure into an exception from inside user code.
        //
        // The declared type resolves the comparer, but it does not guarantee that both values are
        // of it. At the root the declared type describes the asserted value only, and the expected
        // side is an unconstrained object; for a member it is read from the expected type while the
        // value on the actual side comes from a same-named member that may be typed differently.
        // A value that is not of the comparer's type is not that comparer's to judge, so the walk
        // falls through to the ordinary comparison and reports a mismatch, rather than throwing an
        // InvalidCastException out of the adapter's unboxing cast.
        //
        // A type excluded with IgnoringType keeps its comparer from running too, so ignoring wins
        // wherever the value sits. A member of that type never gets here; an item or the root does,
        // and is compared as it would be with no comparer registered.
        var comparerLookupType = _comparers == null ? null : GetComparerLookupType(declaredType, actual, expected);
        if (TryGetComparer(comparerLookupType, out var registeredComparer, out var comparerType)
            && !ShouldIgnoreType(comparerLookupType)
            && comparerType.IsInstanceOfType(actual)
            && comparerType.IsInstanceOfType(expected))
        {
            if (!registeredComparer(actual, expected))
            {
                var label = string.IsNullOrEmpty(path) ? "Objects" : $"Property {path}";
                return AssertionResult.Failed($"{label} did not match{Environment.NewLine}Expected: {FormatValue(expected)}{Environment.NewLine}Received: {FormatValue(actual)}");
            }

            return AssertionResult.Passed;
        }

        var actualType = actual.GetType();
        var expectedType = expected.GetType();

        // Handle primitive types and strings
        // But don't treat generic value types as primitive if they contain ignored types
        if (TypeHelper.IsPrimitiveOrWellKnownType(actualType) && !ContainsIgnoredGenericArgument(actualType))
        {
            if (!Equals(actual, expected))
            {
                return AssertionResult.Failed($"Property {path} did not match{Environment.NewLine}Expected: {FormatValue(expected)}{Environment.NewLine}Received: {FormatValue(actual)}");
            }
            return AssertionResult.Passed;
        }

        // Handle cycles - check both actual and expected to prevent infinite recursion
        // from cycles in either object graph
        if (visitedActual.Contains(actual))
        {
            return AssertionResult.Passed;
        }

        visitedActual.Add(actual);

        // Also track expected objects to handle cycles in the expected graph
        if (visitedExpected != null)
        {
            if (visitedExpected.Contains(expected))
            {
                return AssertionResult.Passed;
            }

            visitedExpected.Add(expected);
        }

        // Handle enumerables
        if (actual is IEnumerable actualEnumerable && expected is IEnumerable expectedEnumerable
            && !(actual is string) && !(expected is string))
        {
            var actualList = actualEnumerable.Cast<object?>().ToList();
            var expectedList = expectedEnumerable.Cast<object?>().ToList();

            // Items have no member of their own to read a declared type from, so the collection's
            // element type stands in for one. That is what lets a comparer reach a DateTime in a
            // List<DateTime> or the value side of a Dictionary<string, DateTime>. Resolving a
            // comparer is all it feeds, so it is skipped when there are none.
            //
            // It comes from the collection's declared type, not from the runtime type of the
            // instance, so that items follow the same rule as members: a member declared
            // IEnumerable<Animal> holding a List<Dog> gives its items the declared type Animal
            // whatever the list is made of. Taking the runtime type instead would make the
            // comparer that runs depend on what the code under test happened to allocate. Only
            // where there is no declared element type, or it is object, does each item fall back
            // to its own runtime type, in GetComparerLookupType.
            var elementType = _comparers == null || declaredType == null
                ? null
                : ReflectionHelper.GetEnumerableElementType(declaredType);

            var maxCount = Math.Max(actualList.Count, expectedList.Count);

            for (int i = 0; i < maxCount; i++)
            {
                var itemPath = $"{path}.[{i}]";

                // Skip if this index is ignored
                if (_ignoredMembers.Contains(itemPath))
                {
                    continue;
                }

                // Check for size mismatch at this index
                if (i >= actualList.Count)
                {
                    return AssertionResult.Failed($"{itemPath} did not match{Environment.NewLine}Expected: {FormatValue(expectedList[i])}{Environment.NewLine}Received: null");
                }

                if (i >= expectedList.Count)
                {
                    return AssertionResult.Failed($"{itemPath} did not match{Environment.NewLine}Expected: null{Environment.NewLine}Received: {FormatValue(actualList[i])}");
                }

                var result = CompareObjects(actualList[i], expectedList[i], itemPath, visitedActual, visitedExpected, elementType);
                if (!result.IsPassed)
                {
                    return result;
                }
            }

            return AssertionResult.Passed;
        }

        // Compare properties and fields
        var expectedMembers = ReflectionHelper.GetMembersToCompare(expectedType);

        // When there are no public members to compare structurally (e.g., types with only
        // private state), fall back to Equals(). This respects IEquatable<T> implementations
        // and avoids false positives from empty member lists.
        if (expectedMembers.Length == 0)
        {
            if (!Equals(actual, expected))
            {
                var label = string.IsNullOrEmpty(path) ? "Objects" : $"Property {path}";
                return AssertionResult.Failed($"{label} did not match{Environment.NewLine}Expected: {FormatValue(expected)}{Environment.NewLine}Received: {FormatValue(actual)}");
            }
            return AssertionResult.Passed;
        }

        foreach (var member in expectedMembers)
        {
            var memberPath = string.IsNullOrEmpty(path) ? member.Name : $"{path}.{member.Name}";

            if (_ignoredMembers.Contains(memberPath))
            {
                continue;
            }

            var expectedValue = ReflectionHelper.GetMemberValue(expected, member);

            // Check if this member's type should be ignored
            var memberType = member switch
            {
                PropertyInfo prop => prop.PropertyType,
                FieldInfo field => field.FieldType,
                _ => null
            };

            if (memberType != null && ShouldIgnoreType(memberType))
            {
                continue;
            }

            object? actualValue;

            // In partial equivalency mode, skip members that don't exist on actual
            if (_usePartialEquivalency)
            {
                var actualMember = ReflectionHelper.GetMemberInfo(actualType, member.Name);
                if (actualMember == null)
                {
                    continue;
                }

                actualValue = ReflectionHelper.GetMemberValue(actual, actualMember);
            }
            else
            {
                var actualMember = ReflectionHelper.GetMemberInfo(actualType, member.Name);
                if (actualMember == null)
                {
                    return AssertionResult.Failed($"Property {memberPath} did not match{Environment.NewLine}Expected: {FormatValue(expectedValue)}{Environment.NewLine}Received: null");
                }
                actualValue = ReflectionHelper.GetMemberValue(actual, actualMember);
            }

            var result = CompareObjects(actualValue, expectedValue, memberPath, visitedActual, visitedExpected, memberType);
            if (!result.IsPassed)
            {
                return result;
            }
        }

        // In non-partial mode, check for extra properties on actual
        if (!_usePartialEquivalency)
        {
            var actualMembers = ReflectionHelper.GetMembersToCompare(actualType);
            var expectedMemberNames = new HashSet<string>(expectedMembers.Select(m => m.Name));

            foreach (var member in actualMembers)
            {
                if (!expectedMemberNames.Contains(member.Name))
                {
                    // Check if this member's type should be ignored
                    var memberType = member switch
                    {
                        PropertyInfo prop => prop.PropertyType,
                        FieldInfo field => field.FieldType,
                        _ => null
                    };

                    if (memberType != null && ShouldIgnoreType(memberType))
                    {
                        continue;
                    }

                    var memberPath = string.IsNullOrEmpty(path) ? member.Name : $"{path}.{member.Name}";
                    var actualValue = ReflectionHelper.GetMemberValue(actual, member);

                    // Skip properties with null values - they're equivalent to not having the property
                    if (actualValue == null)
                    {
                        continue;
                    }

                    return AssertionResult.Failed($"Property {memberPath} did not match{Environment.NewLine}Expected: null{Environment.NewLine}Received: {actualValue.GetType().Name}");
                }
            }
        }

        return AssertionResult.Passed;
    }

    private bool ShouldIgnoreType(Type type)
    {
        // Check if the type itself should be ignored
        if (_ignoredTypes.Contains(type))
        {
            return true;
        }

        // Check if the type is a nullable value type and its underlying type should be ignored
        var underlyingType = Nullable.GetUnderlyingType(type);
        if (underlyingType != null && _ignoredTypes.Contains(underlyingType))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Checks if a generic type (like ValueTuple) contains any ignored types as generic arguments.
    /// This prevents tuples containing ignored types from being compared as primitive values.
    /// </summary>
    private bool ContainsIgnoredGenericArgument(Type type)
    {
        if (!type.IsGenericType || _ignoredTypes.Count == 0)
        {
            return false;
        }

        foreach (var genericArg in type.GetGenericArguments())
        {
            if (_ignoredTypes.Contains(genericArg))
            {
                return true;
            }

            // Recursively check nested generic types (e.g., Tuple<Tuple<IgnoreMe, int>, string>)
            if (ContainsIgnoredGenericArgument(genericArg))
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatValue(object? value)
    {
        if (value == null)
        {
            return "null";
        }

        if (value is string s)
        {
            return $"\"{s}\"";
        }

        return value.ToString() ?? "null";
    }

    protected override string GetExpectation()
    {
        // Extract the source variable name from the expression builder
        // Format: "Assert.That(variableName).IsEquivalentTo(...)"
        var expressionString = Context.ExpressionBuilder.ToString();
        var sourceVariable = ExpressionHelper.ExtractSourceVariable(expressionString);
        var expectedDesc = _expectedExpression ?? "expected value";

        return $"{sourceVariable} to be equivalent to {expectedDesc}";
    }
}
