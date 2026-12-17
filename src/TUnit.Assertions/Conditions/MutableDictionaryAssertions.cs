using TUnit.Assertions.Adapters;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that a mutable dictionary contains the specified key.
/// </summary>
public class MutableDictionaryContainsKeyAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly TKey _expectedKey;
    private IEqualityComparer<TKey>? _comparer;

    public MutableDictionaryContainsKeyAssertion(AssertionContext<TDictionary> context, TKey expectedKey, IEqualityComparer<TKey>? comparer = null)
        : base(context)
    {
        _expectedKey = expectedKey;
        _comparer = comparer;
    }

    public MutableDictionaryContainsKeyAssertion<TDictionary, TKey, TValue> Using(IEqualityComparer<TKey> comparer)
    {
        _comparer = comparer;
        return this;
    }

    public MutableDictionaryContainsKeyAssertion<TDictionary, TKey, TValue> Using(Func<TKey?, TKey?, bool> equalityPredicate)
    {
        _comparer = new FuncEqualityComparer<TKey>(equalityPredicate);
        return this;
    }

    /// <summary>
    /// Adds a custom message explaining why this assertion should pass.
    /// The chain keeps <c>And.Value</c> for the value stored at the asserted key.
    /// </summary>
    public new MutableDictionaryContainsKeyAssertion<TDictionary, TKey, TValue> Because(string message)
    {
        base.Because(message);
        return this;
    }

    /// <summary>
    /// Returns an And continuation that, in addition to the usual dictionary chaining, exposes
    /// <see cref="MutableDictionaryContainsKeyAndContinuation{TDictionary,TKey,TValue}.Value"/> to
    /// drill into the value stored at the asserted key.
    /// Example: <c>await Assert.That(dict).ContainsKey("key").And.Value.IsEqualTo(123);</c>
    /// </summary>
    public new MutableDictionaryContainsKeyAndContinuation<TDictionary, TKey, TValue> And
    {
        get
        {
            ThrowIfMixingCombiner<Chaining.OrAssertion<TDictionary>>();
            return new MutableDictionaryContainsKeyAndContinuation<TDictionary, TKey, TValue>(
                Context, InternalWrappedExecution ?? this, _expectedKey, _comparer);
        }
    }

    protected override string GetExpectation() => $"to contain key {MessageValue.Format(_expectedKey)}";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        bool found;
        if (_comparer != null)
        {
            found = metadata.Value.Keys.Any(k => _comparer.Equals(k, _expectedKey));
        }
        else
        {
            found = metadata.Value.ContainsKey(_expectedKey);
        }

        if (found)
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"key {MessageValue.Format(_expectedKey)} not found"));
    }
}

/// <summary>
/// Asserts that a mutable dictionary does not contain the specified key.
/// </summary>
public class MutableDictionaryDoesNotContainKeyAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly TKey _expectedKey;

    public MutableDictionaryDoesNotContainKeyAssertion(AssertionContext<TDictionary> context, TKey expectedKey)
        : base(context)
    {
        _expectedKey = expectedKey;
    }

    protected override string GetExpectation() => $"to not contain key {MessageValue.Format(_expectedKey)}";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        if (metadata.Value.ContainsKey(_expectedKey))
        {
            return Task.FromResult(AssertionResult.Failed($"key {MessageValue.Format(_expectedKey)} was found"));
        }

        return AssertionResult._passedTask;
    }
}

/// <summary>
/// Asserts that a mutable dictionary contains the specified value.
/// </summary>
public class MutableDictionaryContainsValueAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly TValue _expectedValue;

    public MutableDictionaryContainsValueAssertion(AssertionContext<TDictionary> context, TValue expectedValue)
        : base(context)
    {
        _expectedValue = expectedValue;
    }

    protected override string GetExpectation() => $"to contain value {MessageValue.Format(_expectedValue)}";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        var comparer = EqualityComparer<TValue>.Default;
        foreach (var v in metadata.Value.Values)
        {
            if (comparer.Equals(v, _expectedValue))
            {
                return AssertionResult._passedTask;
            }
        }

        return Task.FromResult(AssertionResult.Failed($"value {MessageValue.Format(_expectedValue)} not found"));
    }
}

/// <summary>
/// Asserts that a mutable dictionary does not contain the specified value.
/// </summary>
public class MutableDictionaryDoesNotContainValueAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly TValue _expectedValue;

    public MutableDictionaryDoesNotContainValueAssertion(AssertionContext<TDictionary> context, TValue expectedValue)
        : base(context)
    {
        _expectedValue = expectedValue;
    }

    protected override string GetExpectation() => $"to not contain value {MessageValue.Format(_expectedValue)}";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        var comparer = EqualityComparer<TValue>.Default;
        foreach (var v in metadata.Value.Values)
        {
            if (comparer.Equals(v, _expectedValue))
            {
                return Task.FromResult(AssertionResult.Failed($"value {MessageValue.Format(_expectedValue)} was found"));
            }
        }

        return AssertionResult._passedTask;
    }
}

/// <summary>
/// Asserts that a mutable dictionary contains the specified key with the specified value.
/// </summary>
public class MutableDictionaryContainsKeyWithValueAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly TKey _expectedKey;
    private readonly TValue _expectedValue;

    public MutableDictionaryContainsKeyWithValueAssertion(AssertionContext<TDictionary> context, TKey expectedKey, TValue expectedValue)
        : base(context)
    {
        _expectedKey = expectedKey;
        _expectedValue = expectedValue;
    }

    protected override string GetExpectation() => $"to contain key {MessageValue.Format(_expectedKey)} with value {MessageValue.Format(_expectedValue)}";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        if (!metadata.Value.TryGetValue(_expectedKey, out var actualValue))
        {
            return Task.FromResult(AssertionResult.Failed($"key {MessageValue.Format(_expectedKey)} not found"));
        }

        var comparer = EqualityComparer<TValue>.Default;
        if (comparer.Equals(actualValue, _expectedValue))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"key {MessageValue.Format(_expectedKey)} has value {MessageValue.Format(actualValue)}, not {MessageValue.Format(_expectedValue)}"));
    }
}

/// <summary>
/// Asserts that all keys in a mutable dictionary satisfy the predicate.
/// </summary>
public class MutableDictionaryAllKeysAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly Func<TKey, bool> _predicate;

    public MutableDictionaryAllKeysAssertion(AssertionContext<TDictionary> context, Func<TKey, bool> predicate)
        : base(context)
    {
        _predicate = predicate;
    }

    protected override string GetExpectation() => "all keys to satisfy the predicate";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        foreach (var key in metadata.Value.Keys)
        {
            if (!_predicate(key))
            {
                return Task.FromResult(AssertionResult.Failed($"key {MessageValue.Format(key)} did not satisfy the predicate"));
            }
        }

        return AssertionResult._passedTask;
    }
}

/// <summary>
/// Asserts that all values in a mutable dictionary satisfy the predicate.
/// </summary>
public class MutableDictionaryAllValuesAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly Func<TValue, bool> _predicate;

    public MutableDictionaryAllValuesAssertion(AssertionContext<TDictionary> context, Func<TValue, bool> predicate)
        : base(context)
    {
        _predicate = predicate;
    }

    protected override string GetExpectation() => "all values to satisfy the predicate";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        foreach (var value in metadata.Value.Values)
        {
            if (!_predicate(value))
            {
                return Task.FromResult(AssertionResult.Failed($"value {MessageValue.Format(value)} did not satisfy the predicate"));
            }
        }

        return AssertionResult._passedTask;
    }
}

/// <summary>
/// Asserts that any key in a mutable dictionary satisfies the predicate.
/// </summary>
public class MutableDictionaryAnyKeyAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly Func<TKey, bool> _predicate;

    public MutableDictionaryAnyKeyAssertion(AssertionContext<TDictionary> context, Func<TKey, bool> predicate)
        : base(context)
    {
        _predicate = predicate;
    }

    protected override string GetExpectation() => "any key to satisfy the predicate";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        foreach (var key in metadata.Value.Keys)
        {
            if (_predicate(key))
            {
                return AssertionResult._passedTask;
            }
        }

        return Task.FromResult(AssertionResult.Failed("no key satisfied the predicate"));
    }
}

/// <summary>
/// Asserts that any value in a mutable dictionary satisfies the predicate.
/// </summary>
public class MutableDictionaryAnyValueAssertion<TDictionary, TKey, TValue> : MutableDictionaryConditionBase<TDictionary, TKey, TValue>
    where TDictionary : IDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly Func<TValue, bool> _predicate;

    public MutableDictionaryAnyValueAssertion(AssertionContext<TDictionary> context, Func<TValue, bool> predicate)
        : base(context)
    {
        _predicate = predicate;
    }

    protected override string GetExpectation() => "any value to satisfy the predicate";

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TDictionary> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("dictionary was null"));
        }

        foreach (var value in metadata.Value.Values)
        {
            if (_predicate(value))
            {
                return AssertionResult._passedTask;
            }
        }

        return Task.FromResult(AssertionResult.Failed("no value satisfied the predicate"));
    }
}
