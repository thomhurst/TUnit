using System.Runtime.CompilerServices;
using System.Text;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that the item at the specified index equals the expected value.
/// </summary>
public class ReadOnlyListHasItemAtAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly int _index;
    private readonly TItem _expected;
    private readonly IEqualityComparer<TItem>? _comparer;

    public ReadOnlyListHasItemAtAssertion(
        AssertionContext<TList> context,
        int index,
        TItem expected,
        IEqualityComparer<TItem>? comparer)
        : base(context)
    {
        _index = index;
        _expected = expected;
        _comparer = comparer;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("list was null"));
        }

        if (_index < 0 || _index >= metadata.Value.Count)
        {
            return Task.FromResult(AssertionResult.Failed(
                $"index {_index} is out of range (list has {metadata.Value.Count} items)"));
        }

        var actualItem = metadata.Value[_index];
        var comparer = _comparer ?? EqualityComparer<TItem>.Default;

        if (comparer.Equals(actualItem, _expected))
        {
            return AssertionResult._passedTask;
        }

        return Task.FromResult(AssertionResult.Failed($"item at index {_index} was {MessageValue.Format(actualItem)}"));
    }

    protected override string GetExpectation() => $"to have item {MessageValue.Format(_expected)} at index {_index}";
}

/// <summary>
/// Source for asserting on the item at a specific index in a read-only list.
/// This enables patterns like: Assert.That(list).ItemAt(0).IsEqualTo(expected)
/// </summary>
public class ReadOnlyListItemAtSource<TList, TItem> : IAssertionSource<TItem>
#if !NETSTANDARD2_0
    , IItemSatisfiesSource<TItem, ReadOnlyListItemAtSatisfiesAssertion<TList, TItem>>
#endif
    where TList : IReadOnlyList<TItem>
{
    private readonly AssertionContext<TList> _listContext;
    private readonly int _index;

    public AssertionContext<TItem> Context { get; }

    public ReadOnlyListItemAtSource(AssertionContext<TList> listContext, int index)
    {
        _listContext = listContext;
        _index = index;

        // Create a derived context for the item
        var expressionBuilder = new StringBuilder();
        expressionBuilder.Append(_listContext.ExpressionBuilder.ToString());
        Context = new AssertionContext<TItem>((TItem?)default, expressionBuilder);
    }

    /// <summary>
    /// Asserts that the item at the index equals the expected value.
    /// </summary>
    public ReadOnlyListItemAtEqualsAssertion<TList, TItem> IsEqualTo(
        TItem expected,
        [CallerArgumentExpression(nameof(expected))] string? expression = null)
    {
        _listContext.ExpressionBuilder.Append($".IsEqualTo({expression})");
        return new ReadOnlyListItemAtEqualsAssertion<TList, TItem>(_listContext, _index, expected, negate: false);
    }

    /// <summary>
    /// Asserts that the item at the index does not equal the expected value.
    /// </summary>
    public ReadOnlyListItemAtEqualsAssertion<TList, TItem> IsNotEqualTo(
        TItem expected,
        [CallerArgumentExpression(nameof(expected))] string? expression = null)
    {
        _listContext.ExpressionBuilder.Append($".IsNotEqualTo({expression})");
        return new ReadOnlyListItemAtEqualsAssertion<TList, TItem>(_listContext, _index, expected, negate: true);
    }

    /// <summary>
    /// Asserts that the item at the index is null.
    /// </summary>
    public ReadOnlyListItemAtNullAssertion<TList, TItem> IsNull()
    {
        _listContext.ExpressionBuilder.Append(".IsNull()");
        return new ReadOnlyListItemAtNullAssertion<TList, TItem>(_listContext, _index, expectNull: true);
    }

    /// <summary>
    /// Asserts that the item at the index is not null.
    /// </summary>
    public ReadOnlyListItemAtNullAssertion<TList, TItem> IsNotNull()
    {
        _listContext.ExpressionBuilder.Append(".IsNotNull()");
        return new ReadOnlyListItemAtNullAssertion<TList, TItem>(_listContext, _index, expectNull: false);
    }

    /// <summary>
    /// Asserts that the item at the index satisfies the given assertion.
    /// </summary>
    public ReadOnlyListItemAtSatisfiesAssertion<TList, TItem> Satisfies(
        Func<IAssertionSource<TItem>, Assertion<TItem>?> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? expression = null)
    {
        return CreateSatisfiesAssertion(
            (item, index) => assertion(new ValueAssertion<TItem>(item, $"item[{index}]")),
            expression);
    }

#if !NETSTANDARD2_0
    /// <summary>
    /// Asserts that the item at the index satisfies the given assertion expressed against
    /// a specialised assertion source <typeparamref name="TSource"/>. The source is constructed
    /// per-item via its static <see cref="IAssertionSourceFor{TItem,TSelf}.Create"/> factory.
    /// Specify <typeparamref name="TSource"/> explicitly or via a typed lambda parameter.
    /// </summary>
    public ReadOnlyListItemAtSatisfiesAssertion<TList, TItem> Satisfies<TSource>(
        Func<TSource, IAssertion?> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? expression = null)
        where TSource : IAssertionSourceFor<TItem, TSource>
    {
        return CreateSatisfiesAssertion(
            (item, index) => assertion(TSource.Create(item, $"item[{index}]")),
            expression);
    }
#endif

    internal ReadOnlyListItemAtSatisfiesAssertion<TList, TItem> CreateSatisfiesAssertion(
        Func<TItem, int, IAssertion?> assertion,
        string? expression)
    {
        _listContext.ExpressionBuilder.Append($".Satisfies({expression})");
        return new ReadOnlyListItemAtSatisfiesAssertion<TList, TItem>(_listContext, _index, assertion);
    }

    /// <inheritdoc />
    public TypeOfAssertion<TItem, TExpected> IsTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsTypeOf<{typeof(TExpected).Name}>()");
        return new TypeOfAssertion<TItem, TExpected>(Context);
    }

    /// <inheritdoc />
    public IsNotTypeOfAssertion<TItem, TExpected> IsNotTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotTypeOf<{typeof(TExpected).Name}>()");
        return new IsNotTypeOfAssertion<TItem, TExpected>(Context);
    }

    /// <inheritdoc />
    public IsAssignableToAssertion<TExpected, TItem> IsAssignableTo<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableTo<{typeof(TExpected).Name}>()");
        return new IsAssignableToAssertion<TExpected, TItem>(Context);
    }

    /// <inheritdoc />
    public IsNotAssignableToAssertion<TExpected, TItem> IsNotAssignableTo<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableTo<{typeof(TExpected).Name}>()");
        return new IsNotAssignableToAssertion<TExpected, TItem>(Context);
    }

    /// <inheritdoc />
    public IsAssignableFromAssertion<TExpected, TItem> IsAssignableFrom<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableFrom<{typeof(TExpected).Name}>()");
        return new IsAssignableFromAssertion<TExpected, TItem>(Context);
    }

    /// <inheritdoc />
    public IsNotAssignableFromAssertion<TExpected, TItem> IsNotAssignableFrom<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableFrom<{typeof(TExpected).Name}>()");
        return new IsNotAssignableFromAssertion<TExpected, TItem>(Context);
    }
}

/// <summary>
/// Source for asserting on the last item in a read-only list.
/// This enables patterns like: Assert.That(list).LastItem().IsEqualTo(expected)
/// </summary>
public class ReadOnlyListLastItemSource<TList, TItem> : IAssertionSource<TItem>
#if !NETSTANDARD2_0
    , IItemSatisfiesSource<TItem, ReadOnlyListLastItemSatisfiesAssertion<TList, TItem>>
#endif
    where TList : IReadOnlyList<TItem>
{
    private readonly AssertionContext<TList> _listContext;

    public AssertionContext<TItem> Context { get; }

    public ReadOnlyListLastItemSource(AssertionContext<TList> listContext)
    {
        _listContext = listContext;

        // Create a derived context for the item
        var expressionBuilder = new StringBuilder();
        expressionBuilder.Append(_listContext.ExpressionBuilder.ToString());
        Context = new AssertionContext<TItem>((TItem?)default, expressionBuilder);
    }

    /// <summary>
    /// Asserts that the last item equals the expected value.
    /// </summary>
    public ReadOnlyListLastItemEqualsAssertion<TList, TItem> IsEqualTo(
        TItem expected,
        [CallerArgumentExpression(nameof(expected))] string? expression = null)
    {
        _listContext.ExpressionBuilder.Append($".IsEqualTo({expression})");
        return new ReadOnlyListLastItemEqualsAssertion<TList, TItem>(_listContext, expected, negate: false);
    }

    /// <summary>
    /// Asserts that the last item does not equal the expected value.
    /// </summary>
    public ReadOnlyListLastItemEqualsAssertion<TList, TItem> IsNotEqualTo(
        TItem expected,
        [CallerArgumentExpression(nameof(expected))] string? expression = null)
    {
        _listContext.ExpressionBuilder.Append($".IsNotEqualTo({expression})");
        return new ReadOnlyListLastItemEqualsAssertion<TList, TItem>(_listContext, expected, negate: true);
    }

    /// <summary>
    /// Asserts that the last item is null.
    /// </summary>
    public ReadOnlyListLastItemNullAssertion<TList, TItem> IsNull()
    {
        _listContext.ExpressionBuilder.Append(".IsNull()");
        return new ReadOnlyListLastItemNullAssertion<TList, TItem>(_listContext, expectNull: true);
    }

    /// <summary>
    /// Asserts that the last item is not null.
    /// </summary>
    public ReadOnlyListLastItemNullAssertion<TList, TItem> IsNotNull()
    {
        _listContext.ExpressionBuilder.Append(".IsNotNull()");
        return new ReadOnlyListLastItemNullAssertion<TList, TItem>(_listContext, expectNull: false);
    }

    /// <summary>
    /// Asserts that the last item satisfies the given assertion.
    /// </summary>
    public ReadOnlyListLastItemSatisfiesAssertion<TList, TItem> Satisfies(
        Func<IAssertionSource<TItem>, Assertion<TItem>?> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? expression = null)
    {
        return CreateSatisfiesAssertion(
            item => assertion(new ValueAssertion<TItem>(item, "lastItem")),
            expression);
    }

#if !NETSTANDARD2_0
    /// <summary>
    /// Asserts that the last item satisfies the given assertion expressed against
    /// a specialised assertion source <typeparamref name="TSource"/>. The source is constructed
    /// from the last item via its static <see cref="IAssertionSourceFor{TItem,TSelf}.Create"/> factory.
    /// Specify <typeparamref name="TSource"/> explicitly or via a typed lambda parameter.
    /// </summary>
    public ReadOnlyListLastItemSatisfiesAssertion<TList, TItem> Satisfies<TSource>(
        Func<TSource, IAssertion?> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? expression = null)
        where TSource : IAssertionSourceFor<TItem, TSource>
    {
        return CreateSatisfiesAssertion(
            item => assertion(TSource.Create(item, "lastItem")),
            expression);
    }
#endif

    internal ReadOnlyListLastItemSatisfiesAssertion<TList, TItem> CreateSatisfiesAssertion(
        Func<TItem, IAssertion?> assertion,
        string? expression)
    {
        _listContext.ExpressionBuilder.Append($".Satisfies({expression})");
        return new ReadOnlyListLastItemSatisfiesAssertion<TList, TItem>(_listContext, assertion);
    }

    /// <inheritdoc />
    public TypeOfAssertion<TItem, TExpected> IsTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsTypeOf<{typeof(TExpected).Name}>()");
        return new TypeOfAssertion<TItem, TExpected>(Context);
    }

    /// <inheritdoc />
    public IsNotTypeOfAssertion<TItem, TExpected> IsNotTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotTypeOf<{typeof(TExpected).Name}>()");
        return new IsNotTypeOfAssertion<TItem, TExpected>(Context);
    }

    /// <inheritdoc />
    public IsAssignableToAssertion<TExpected, TItem> IsAssignableTo<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableTo<{typeof(TExpected).Name}>()");
        return new IsAssignableToAssertion<TExpected, TItem>(Context);
    }

    /// <inheritdoc />
    public IsNotAssignableToAssertion<TExpected, TItem> IsNotAssignableTo<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableTo<{typeof(TExpected).Name}>()");
        return new IsNotAssignableToAssertion<TExpected, TItem>(Context);
    }

    /// <inheritdoc />
    public IsAssignableFromAssertion<TExpected, TItem> IsAssignableFrom<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableFrom<{typeof(TExpected).Name}>()");
        return new IsAssignableFromAssertion<TExpected, TItem>(Context);
    }

    /// <inheritdoc />
    public IsNotAssignableFromAssertion<TExpected, TItem> IsNotAssignableFrom<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableFrom<{typeof(TExpected).Name}>()");
        return new IsNotAssignableFromAssertion<TExpected, TItem>(Context);
    }
}

/// <summary>
/// Asserts that the item at a specific index equals the expected value.
/// </summary>
public class ReadOnlyListItemAtEqualsAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly int _index;
    private readonly TItem _expected;
    private readonly bool _negate;

    public ReadOnlyListItemAtEqualsAssertion(
        AssertionContext<TList> context,
        int index,
        TItem expected,
        bool negate)
        : base(context)
    {
        _index = index;
        _expected = expected;
        _negate = negate;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("list was null"));
        }

        if (_index < 0 || _index >= metadata.Value.Count)
        {
            return Task.FromResult(AssertionResult.Failed(
                $"index {_index} is out of range (list has {metadata.Value.Count} items)"));
        }

        var actualItem = metadata.Value[_index];
        var comparer = EqualityComparer<TItem>.Default;
        var areEqual = comparer.Equals(actualItem, _expected);

        if (_negate)
        {
            return areEqual
                ? Task.FromResult(AssertionResult.Failed($"item at index {_index} was {MessageValue.Format(actualItem)}"))
                : AssertionResult._passedTask;
        }
        else
        {
            return areEqual
                ? AssertionResult._passedTask
                : Task.FromResult(AssertionResult.Failed($"item at index {_index} was {MessageValue.Format(actualItem)}"));
        }
    }

    protected override string GetExpectation() =>
        _negate
            ? $"item at index {_index} to not be {MessageValue.Format(_expected)}"
            : $"item at index {_index} to be {MessageValue.Format(_expected)}";
}

/// <summary>
/// Asserts that the item at a specific index is null or not null.
/// </summary>
public class ReadOnlyListItemAtNullAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly int _index;
    private readonly bool _expectNull;

    public ReadOnlyListItemAtNullAssertion(
        AssertionContext<TList> context,
        int index,
        bool expectNull)
        : base(context)
    {
        _index = index;
        _expectNull = expectNull;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("list was null"));
        }

        if (_index < 0 || _index >= metadata.Value.Count)
        {
            return Task.FromResult(AssertionResult.Failed(
                $"index {_index} is out of range (list has {metadata.Value.Count} items)"));
        }

        var actualItem = metadata.Value[_index];
        var isNull = actualItem is null;

        if (_expectNull)
        {
            return isNull
                ? AssertionResult._passedTask
                : Task.FromResult(AssertionResult.Failed($"item at index {_index} was {MessageValue.Format(actualItem)}"));
        }
        else
        {
            return isNull
                ? Task.FromResult(AssertionResult.Failed($"item at index {_index} was null"))
                : AssertionResult._passedTask;
        }
    }

    protected override string GetExpectation() =>
        _expectNull
            ? $"item at index {_index} to be null"
            : $"item at index {_index} to not be null";
}

/// <summary>
/// Asserts that the item at a specific index satisfies a custom assertion.
/// </summary>
public class ReadOnlyListItemAtSatisfiesAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly int _index;
    private readonly Func<TItem, int, IAssertion?> _assertion;

    /// <summary>
    /// Backward-compatible constructor preserved for direct consumers from before the
    /// internal refactor to a raw-item delegate. Wraps the supplied factory in a
    /// <see cref="ValueAssertion{TItem}"/> — the unspecialised path. Internal callers should
    /// use the <see cref="ReadOnlyListItemAtSource{TList,TItem}.Satisfies{TSource}"/> entry
    /// point to get specialised assertion sources.
    /// </summary>
    public ReadOnlyListItemAtSatisfiesAssertion(
        AssertionContext<TList> context,
        int index,
        Func<IAssertionSource<TItem>, Assertion<TItem>?> assertion)
        : this(
            context,
            index,
            (item, itemIndex) => assertion(new ValueAssertion<TItem>(item, $"item[{itemIndex}]")))
    {
    }

    internal ReadOnlyListItemAtSatisfiesAssertion(
        AssertionContext<TList> context,
        int index,
        Func<TItem, int, IAssertion?> assertion)
        : base(context)
    {
        _index = index;
        _assertion = assertion;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception);
        }

        if (metadata.Value == null)
        {
            return AssertionResult.Failed("list was null");
        }

        if (_index < 0 || _index >= metadata.Value.Count)
        {
            return AssertionResult.Failed(
                $"index {_index} is out of range (list has {metadata.Value.Count} items)");
        }

        var actualItem = metadata.Value[_index];
        var resultingAssertion = _assertion(actualItem, _index);

        if (resultingAssertion != null)
        {
            try
            {
                await resultingAssertion.AssertAsync();
                return AssertionResult.Passed;
            }
            catch (Exception ex)
            {
                return AssertionResult.Failed($"item at index {_index} did not satisfy assertion: {ex.Message}", ex);
            }
        }

        return AssertionResult.Passed;
    }

    protected override string GetExpectation() => $"item at index {_index} to satisfy assertion";
}

/// <summary>
/// Asserts that the last item equals the expected value.
/// </summary>
public class ReadOnlyListLastItemEqualsAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly TItem _expected;
    private readonly bool _negate;

    public ReadOnlyListLastItemEqualsAssertion(
        AssertionContext<TList> context,
        TItem expected,
        bool negate)
        : base(context)
    {
        _expected = expected;
        _negate = negate;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("list was null"));
        }

        if (metadata.Value.Count == 0)
        {
            return Task.FromResult(AssertionResult.Failed("list was empty"));
        }

        var lastItem = metadata.Value[metadata.Value.Count - 1];
        var comparer = EqualityComparer<TItem>.Default;
        var areEqual = comparer.Equals(lastItem, _expected);

        if (_negate)
        {
            return areEqual
                ? Task.FromResult(AssertionResult.Failed($"last item was {MessageValue.Format(lastItem)}"))
                : AssertionResult._passedTask;
        }
        else
        {
            return areEqual
                ? AssertionResult._passedTask
                : Task.FromResult(AssertionResult.Failed($"last item was {MessageValue.Format(lastItem)}"));
        }
    }

    protected override string GetExpectation() =>
        _negate
            ? $"last item to not be {MessageValue.Format(_expected)}"
            : $"last item to be {MessageValue.Format(_expected)}";
}

/// <summary>
/// Asserts that the last item is null or not null.
/// </summary>
public class ReadOnlyListLastItemNullAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly bool _expectNull;

    public ReadOnlyListLastItemNullAssertion(
        AssertionContext<TList> context,
        bool expectNull)
        : base(context)
    {
        _expectNull = expectNull;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("list was null"));
        }

        if (metadata.Value.Count == 0)
        {
            return Task.FromResult(AssertionResult.Failed("list was empty"));
        }

        var lastItem = metadata.Value[metadata.Value.Count - 1];
        var isNull = lastItem is null;

        if (_expectNull)
        {
            return isNull
                ? AssertionResult._passedTask
                : Task.FromResult(AssertionResult.Failed($"last item was {MessageValue.Format(lastItem)}"));
        }
        else
        {
            return isNull
                ? Task.FromResult(AssertionResult.Failed("last item was null"))
                : AssertionResult._passedTask;
        }
    }

    protected override string GetExpectation() =>
        _expectNull
            ? "last item to be null"
            : "last item to not be null";
}

/// <summary>
/// Asserts that the last item satisfies a custom assertion.
/// </summary>
public class ReadOnlyListLastItemSatisfiesAssertion<TList, TItem> : ReadOnlyListConditionBase<TList, TItem>
    where TList : IReadOnlyList<TItem>
{
    private readonly Func<TItem, IAssertion?> _assertion;

    /// <summary>
    /// Backward-compatible constructor preserved for direct consumers from before the
    /// internal refactor to a raw-item delegate. Wraps the supplied factory in a
    /// <see cref="ValueAssertion{TItem}"/> — the unspecialised path. Internal callers should
    /// use the <see cref="ReadOnlyListLastItemSource{TList,TItem}.Satisfies{TSource}"/>
    /// entry point to get specialised assertion sources.
    /// </summary>
    public ReadOnlyListLastItemSatisfiesAssertion(
        AssertionContext<TList> context,
        Func<IAssertionSource<TItem>, Assertion<TItem>?> assertion)
        : this(context, item => assertion(new ValueAssertion<TItem>(item, "lastItem")))
    {
    }

    internal ReadOnlyListLastItemSatisfiesAssertion(
        AssertionContext<TList> context,
        Func<TItem, IAssertion?> assertion)
        : base(context)
    {
        _assertion = assertion;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<TList> metadata)
    {
        if (metadata.Exception != null)
        {
            return AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception);
        }

        if (metadata.Value == null)
        {
            return AssertionResult.Failed("list was null");
        }

        if (metadata.Value.Count == 0)
        {
            return AssertionResult.Failed("list was empty");
        }

        var lastItem = metadata.Value[metadata.Value.Count - 1];
        var resultingAssertion = _assertion(lastItem);

        if (resultingAssertion != null)
        {
            try
            {
                await resultingAssertion.AssertAsync();
                return AssertionResult.Passed;
            }
            catch (Exception ex)
            {
                return AssertionResult.Failed($"last item did not satisfy assertion: {ex.Message}", ex);
            }
        }

        return AssertionResult.Passed;
    }

    protected override string GetExpectation() => "last item to satisfy assertion";
}
