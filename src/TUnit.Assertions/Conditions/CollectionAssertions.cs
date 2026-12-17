using System.Collections;
using System.Runtime.CompilerServices;
using System.Text;
using TUnit.Assertions.Abstractions;
using TUnit.Assertions.Adapters;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Collections;
using TUnit.Assertions.Conditions.Helpers;
using TUnit.Assertions.Core;
using TUnit.Assertions.Sources;

namespace TUnit.Assertions.Conditions;

/// <summary>
/// Asserts that a collection/enumerable is empty.
/// Delegates to CollectionChecks for the actual logic.
/// </summary>
public class CollectionIsEmptyAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    public CollectionIsEmptyAssertion(
        AssertionContext<TCollection> context)
        : base(context)
    {
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckIsEmpty(adapter));
    }

    protected override string GetExpectation() => "to be empty";
}

/// <summary>
/// Asserts that a collection/enumerable is NOT empty.
/// Delegates to CollectionChecks for the actual logic.
/// </summary>
public class CollectionIsNotEmptyAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    public CollectionIsNotEmptyAssertion(
        AssertionContext<TCollection> context)
        : base(context)
    {
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckIsNotEmpty(adapter));
    }

    protected override string GetExpectation() => "to not be empty";
}

/// <summary>
/// Asserts that a collection contains the expected item.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("Contains")]
public class CollectionContainsAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly TItem _expected;
    private readonly IEqualityComparer<TItem>? _comparer;

    public CollectionContainsAssertion(
        AssertionContext<TCollection> context,
        TItem expected,
        IEqualityComparer<TItem>? comparer = null)
        : base(context)
    {
        _expected = expected;
        _comparer = comparer;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckContains(adapter, _expected, _comparer));
    }

    protected override string GetExpectation() => $"to contain {MessageValue.Format(_expected)}";
}

/// <summary>
/// Asserts that a collection does NOT contain the expected item.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("DoesNotContain")]
public class CollectionDoesNotContainAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly TItem _expected;
    private readonly IEqualityComparer<TItem>? _comparer;

    public CollectionDoesNotContainAssertion(
        AssertionContext<TCollection> context,
        TItem expected,
        IEqualityComparer<TItem>? comparer = null)
        : base(context)
    {
        _expected = expected;
        _comparer = comparer;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckDoesNotContain(adapter, _expected, _comparer));
    }

    protected override string GetExpectation() => $"to not contain {MessageValue.Format(_expected)}";
}

/// <summary>
/// Asserts that a collection does NOT contain any item matching the predicate.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("DoesNotContain")]
public class CollectionDoesNotContainPredicateAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, bool> _predicate;
    private readonly string _predicateDescription;

    public CollectionDoesNotContainPredicateAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, bool> predicate,
        string predicateDescription)
        : base(context)
    {
        _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        _predicateDescription = predicateDescription;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckDoesNotContainPredicate(adapter, _predicate));
    }

    protected override string GetExpectation() => $"to not contain any item matching {_predicateDescription}";
}

/// <summary>
/// Asserts that a collection has a specific count/length.
/// Delegates to CollectionChecks for the actual logic.
/// </summary>
public class CollectionCountAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly int _expectedCount;

    public CollectionCountAssertion(
        AssertionContext<TCollection> context,
        int expectedCount)
        : base(context)
    {
        _expectedCount = expectedCount;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckCount(adapter, _expectedCount));
    }

    protected override string GetExpectation() => $"to have count {_expectedCount}";
}

/// <summary>
/// Asserts that a collection has at least the specified minimum number of items (count >= minCount).
/// Delegates to CollectionChecks for the actual logic.
/// </summary>
public class CollectionHasAtLeastAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly int _minCount;

    public CollectionHasAtLeastAssertion(
        AssertionContext<TCollection> context,
        int minCount)
        : base(context)
    {
        _minCount = minCount;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckHasAtLeast(adapter, _minCount));
    }

    protected override string GetExpectation() => $"to have at least {_minCount} item(s)";
}

/// <summary>
/// Asserts that a collection has at most the specified maximum number of items (count <= maxCount).
/// Delegates to CollectionChecks for the actual logic.
/// </summary>
public class CollectionHasAtMostAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly int _maxCount;

    public CollectionHasAtMostAssertion(
        AssertionContext<TCollection> context,
        int maxCount)
        : base(context)
    {
        _maxCount = maxCount;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckHasAtMost(adapter, _maxCount));
    }

    protected override string GetExpectation() => $"to have at most {_maxCount} item(s)";
}

/// <summary>
/// Asserts that a collection count is between the specified minimum and maximum (inclusive).
/// Delegates to CollectionChecks for the actual logic.
/// </summary>
public class CollectionHasCountBetweenAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly int _min;
    private readonly int _max;

    public CollectionHasCountBetweenAssertion(
        AssertionContext<TCollection> context,
        int min,
        int max)
        : base(context)
    {
        _min = min;
        _max = max;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckHasCountBetween(adapter, _min, _max));
    }

    protected override string GetExpectation() => $"to have count between {_min} and {_max}";
}

/// <summary>
/// Helper for All().Satisfy() pattern - allows custom assertions on all collection items.
/// </summary>
public class CollectionAllSatisfyHelper<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly AssertionContext<TCollection> _context;

    public CollectionAllSatisfyHelper(AssertionContext<TCollection> context)
    {
        _context = context;
    }

    /// <summary>
    /// Asserts that all items satisfy the given assertion.
    /// Example: .All().Satisfy(item => item.IsNotNull())
    /// </summary>
    public CollectionAllSatisfyAssertion<TCollection, TItem> Satisfy<TAssertion>(
        Func<IAssertionSource<TItem>, TAssertion?> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? expression = null)
        where TAssertion : IAssertion
    {
        _context.ExpressionBuilder.Append($".Satisfy({expression})");
        return new CollectionAllSatisfyAssertion<TCollection, TItem>(_context, x => assertion(x), expression ?? "assertion");
    }

    /// <summary>
    /// Asserts that all items, when mapped, satisfy the given assertion.
    /// Example: .All().Satisfy(model => model.Value, assert => assert.IsNotNull())
    /// </summary>
    public CollectionAllSatisfyMappedAssertion<TCollection, TItem, TMapped> Satisfy<TMapped, TAssertion>(
        Func<TItem, TMapped> mapper,
        Func<IAssertionSource<TMapped>, TAssertion?> assertion,
        [CallerArgumentExpression(nameof(mapper))] string? mapperExpression = null,
        [CallerArgumentExpression(nameof(assertion))] string? assertionExpression = null)
        where TAssertion : IAssertion
    {
        _context.ExpressionBuilder.Append($".Satisfy({mapperExpression}, {assertionExpression})");
        return new CollectionAllSatisfyMappedAssertion<TCollection, TItem, TMapped>(
            _context, mapper, x => assertion(x), mapperExpression ?? "mapper", assertionExpression ?? "assertion");
    }
}

/// <summary>
/// Asserts that all items in a collection satisfy a predicate.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("All")]
public class CollectionAllAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, bool> _predicate;
    private readonly string _predicateDescription;

    public CollectionAllAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, bool> predicate,
        string predicateDescription)
        : base(context)
    {
        _predicate = predicate;
        _predicateDescription = predicateDescription;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckAll(adapter, _predicate, _predicateDescription));
    }

    protected override string GetExpectation() => $"all items to satisfy {_predicateDescription}";
}

/// <summary>
/// Asserts that at least one item in a collection satisfies a predicate.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("Any")]
public class CollectionAnyAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, bool> _predicate;
    private readonly string _predicateDescription;

    public CollectionAnyAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, bool> predicate,
        string predicateDescription)
        : base(context)
    {
        _predicate = predicate;
        _predicateDescription = predicateDescription;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckAny(adapter, _predicate));
    }

    protected override string GetExpectation() => $"at least one item to satisfy {_predicateDescription}";
}

/// <summary>
/// Asserts that a collection contains exactly one item.
/// When awaited, returns the single item for further assertions.
/// </summary>
// Delegates to CollectionChecks for the count check, but captures the item for return.
[AssertionExtension("HasSingleItem")]
public class HasSingleItemAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private TItem? _singleItem;

    public HasSingleItemAssertion(
        AssertionContext<TCollection> context)
        : base(context)
    {
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        var result = CollectionChecks.CheckHasSingleItem(adapter, out _singleItem);

        return Task.FromResult(result);
    }

    protected override string GetExpectation() => "to have exactly one item";

    /// <summary>
    /// Drills into the single item, allowing assertions to be chained directly against it.
    /// </summary>
    public SingleItemSource<TItem> Item
    {
        get
        {
            ThrowIfMixingCombiner<Chaining.OrAssertion<TCollection>>();
            Context.ExpressionBuilder.Append(".Item");
            Context.SetPendingLink(InternalWrappedExecution ?? this, CombinerType.And);
            return SingleItemSource<TItem>.Create(Context, _ => _singleItem);
        }
    }

    /// <summary>
    /// Adds a custom message explaining why this assertion should pass.
    /// The chain keeps <see cref="Item"/>, and awaiting it still returns the single item.
    /// </summary>
    public new HasSingleItemAssertion<TCollection, TItem> Because(string message)
    {
        base.Because(message);
        return this;
    }

    /// <summary>
    /// Enables await syntax that returns the single item.
    /// This allows both chaining (.And) and item capture (await).
    /// </summary>
    public new System.Runtime.CompilerServices.TaskAwaiter<TItem> GetAwaiter()
    {
        return ExecuteAndReturnItemAsync().GetAwaiter();
    }

    private async Task<TItem> ExecuteAndReturnItemAsync()
    {
        await AssertAsync();

        return _singleItem!;
    }
}

/// <summary>
/// Asserts that a collection contains exactly one item matching the predicate.
/// When awaited, returns the matching item for further assertions.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("HasSingleItem")]
public class HasSingleItemPredicateAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, bool> _predicate;
    private readonly string _predicateDescription;
    private TItem? _singleItem;

    public HasSingleItemPredicateAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, bool> predicate,
        string predicateDescription)
        : base(context)
    {
        _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        _predicateDescription = predicateDescription;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("value was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        var result = CollectionChecks.CheckHasSingleItemPredicate(adapter, _predicate, out _singleItem);
        return Task.FromResult(result);
    }

    protected override string GetExpectation() => $"to have exactly one item matching {_predicateDescription}";

    /// <summary>
    /// Drills into the single matching item, allowing assertions to be chained directly against it.
    /// </summary>
    public SingleItemSource<TItem> Item
    {
        get
        {
            ThrowIfMixingCombiner<Chaining.OrAssertion<TCollection>>();
            Context.ExpressionBuilder.Append(".Item");
            Context.SetPendingLink(InternalWrappedExecution ?? this, CombinerType.And);
            return SingleItemSource<TItem>.Create(Context, _ => _singleItem);
        }
    }

    /// <summary>
    /// Adds a custom message explaining why this assertion should pass.
    /// The chain keeps <see cref="Item"/>, and awaiting it still returns the matching item.
    /// </summary>
    public new HasSingleItemPredicateAssertion<TCollection, TItem> Because(string message)
    {
        base.Because(message);
        return this;
    }

    /// <summary>
    /// Enables await syntax that returns the matching item.
    /// This allows both chaining (.And) and item capture (await).
    /// </summary>
    public new System.Runtime.CompilerServices.TaskAwaiter<TItem> GetAwaiter()
    {
        return ExecuteAndReturnItemAsync().GetAwaiter();
    }

    private async Task<TItem> ExecuteAndReturnItemAsync()
    {
        await AssertAsync();

        return _singleItem!;
    }
}

/// <summary>
/// Asserts that a collection contains an item matching the predicate.
/// When awaited, returns the found item for further assertions.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("Contains")]
public class CollectionContainsPredicateAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, bool> _predicate;
    private TItem? _foundItem;

    public CollectionContainsPredicateAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, bool> predicate)
        : base(context)
    {
        _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        var result = CollectionChecks.CheckContainsPredicate(adapter, _predicate, out _foundItem);
        return Task.FromResult(result);
    }

    protected override string GetExpectation() => "to contain item matching predicate";

    /// <summary>
    /// Adds a custom message explaining why this assertion should pass.
    /// Awaiting it still returns the found item.
    /// </summary>
    public new CollectionContainsPredicateAssertion<TCollection, TItem> Because(string message)
    {
        base.Because(message);
        return this;
    }

    /// <summary>
    /// Enables await syntax that returns the found item.
    /// This allows both chaining (.And) and item capture (await).
    /// </summary>
    public new System.Runtime.CompilerServices.TaskAwaiter<TItem> GetAwaiter()
    {
        return ExecuteAndReturnItemAsync().GetAwaiter();
    }

    private async Task<TItem> ExecuteAndReturnItemAsync()
    {
        await AssertAsync();

        return _foundItem!;
    }
}

/// <summary>
/// Asserts that all items in the collection satisfy a custom assertion.
/// Inherits from CollectionConditionBase so <c>And</c>/<c>Or</c> keep the collection methods.
/// </summary>
public class CollectionAllSatisfyAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<IAssertionSource<TItem>, IAssertion?> _assertion;
    private readonly string _assertionDescription;

    public CollectionAllSatisfyAssertion(
        AssertionContext<TCollection> context,
        Func<IAssertionSource<TItem>, IAssertion?> assertion,
        string assertionDescription)
        : base(context)
    {
        _assertion = assertion;
        _assertionDescription = assertionDescription;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return AssertionResult.Failed($"threw {exception.GetType().Name}", exception);
        }

        if (value == null)
        {
            return AssertionResult.Failed("collection was null");
        }

        int index = 0;
        foreach (var item in value)
        {
            var itemAssertion = new ValueAssertion<TItem>(item, $"item[{index}]");
            try
            {
                var assertion = _assertion(itemAssertion);
                if (assertion != null)
                {
                    await assertion.AssertAsync();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return AssertionResult.Failed($"item at index {index} failed assertion: {ex.Message}", ex);
            }
            index++;
        }

        return AssertionResult.Passed;
    }

    protected override string GetExpectation() => $"all items to satisfy {_assertionDescription}";
}

/// <summary>
/// Asserts that all items in the collection, when mapped, satisfy a custom assertion.
/// Inherits from CollectionConditionBase so <c>And</c>/<c>Or</c> keep the collection methods.
/// </summary>
public class CollectionAllSatisfyMappedAssertion<TCollection, TItem, TMapped> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, TMapped> _mapper;
    private readonly Func<IAssertionSource<TMapped>, IAssertion?> _assertion;
    private readonly string _mapperDescription;
    private readonly string _assertionDescription;

    public CollectionAllSatisfyMappedAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, TMapped> mapper,
        Func<IAssertionSource<TMapped>, IAssertion?> assertion,
        string mapperDescription,
        string assertionDescription)
        : base(context)
    {
        _mapper = mapper;
        _assertion = assertion;
        _mapperDescription = mapperDescription;
        _assertionDescription = assertionDescription;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return AssertionResult.Failed($"threw {exception.GetType().Name}", exception);
        }

        if (value == null)
        {
            return AssertionResult.Failed("collection was null");
        }

        int index = 0;
        foreach (var item in value)
        {
            var mappedValue = _mapper(item);
            var mappedAssertion = new ValueAssertion<TMapped>(mappedValue, $"mapped[{index}]");
            try
            {
                var resultingAssertion = _assertion(mappedAssertion);
                if (resultingAssertion != null)
                {
                    await resultingAssertion.AssertAsync();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return AssertionResult.Failed($"item at index {index} (mapped by {_mapperDescription}) failed assertion: {ex.Message}", ex);
            }
            index++;
        }

        return AssertionResult.Passed;
    }

    protected override string GetExpectation() => $"items mapped by {_mapperDescription} to satisfy {_assertionDescription}";
}

/// <summary>
/// Asserts that a collection is in ascending order.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("IsInOrder")]
public class CollectionIsInOrderAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    public CollectionIsInOrderAssertion(
        AssertionContext<TCollection> context)
        : base(context)
    {
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckIsInOrder(adapter));
    }

    protected override string GetExpectation() => "to be in ascending order";
}

/// <summary>
/// Asserts that a collection is in descending order.
/// </summary>
// Delegates to CollectionChecks for the actual logic.
[AssertionExtension("IsInDescendingOrder")]
public class CollectionIsInDescendingOrderAssertion<TCollection, TItem> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    public CollectionIsInDescendingOrderAssertion(
        AssertionContext<TCollection> context)
        : base(context)
    {
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        if (metadata.Exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {metadata.Exception.GetType().Name}", metadata.Exception));
        }

        if (metadata.Value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var adapter = new EnumerableAdapter<TItem>(metadata.Value);
        return Task.FromResult(CollectionChecks.CheckIsInDescendingOrder(adapter));
    }

    protected override string GetExpectation() => "to be in descending order";
}

/// <summary>
/// Asserts that a collection is ordered by a key selector in ascending order.
/// Inherits from CollectionConditionBase so <c>And</c>/<c>Or</c> keep the collection methods.
/// Available as an instance method on CollectionAssertionBase for proper type inference.
/// </summary>
public class CollectionIsOrderedByAssertion<TCollection, TItem, TKey> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, TKey> _keySelector;
    private readonly IComparer<TKey>? _comparer;

    public CollectionIsOrderedByAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, TKey> keySelector,
        IComparer<TKey>? comparer = null)
        : base(context)
    {
        _keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
        _comparer = comparer;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var comparer = _comparer ?? Comparer<TKey>.Default;

        using var enumerator = value.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return AssertionResult._passedTask;
        }

        var prevKey = _keySelector(enumerator.Current);
        var index = 1;

        while (enumerator.MoveNext())
        {
            var currKey = _keySelector(enumerator.Current);

            if (comparer.Compare(prevKey, currKey) > 0)
            {
                return Task.FromResult(AssertionResult.Failed($"item at index {index} is out of order (key: {MessageValue.Format(currKey)}) compared to previous item (key: {MessageValue.Format(prevKey)})"));
            }

            prevKey = currKey;
            index++;
        }

        return AssertionResult._passedTask;
    }

    protected override string GetExpectation() => "to be ordered by key selector in ascending order";
}

/// <summary>
/// Asserts that a collection is ordered by a key selector in descending order.
/// Inherits from CollectionConditionBase so <c>And</c>/<c>Or</c> keep the collection methods.
/// Available as an instance method on CollectionAssertionBase for proper type inference.
/// </summary>
public class CollectionIsOrderedByDescendingAssertion<TCollection, TItem, TKey> : Sources.CollectionConditionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    private readonly Func<TItem, TKey> _keySelector;
    private readonly IComparer<TKey>? _comparer;

    public CollectionIsOrderedByDescendingAssertion(
        AssertionContext<TCollection> context,
        Func<TItem, TKey> keySelector,
        IComparer<TKey>? comparer = null)
        : base(context)
    {
        _keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
        _comparer = comparer;
    }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<TCollection> metadata)
    {
        var value = metadata.Value;
        var exception = metadata.Exception;

        if (exception != null)
        {
            return Task.FromResult(AssertionResult.Failed($"threw {exception.GetType().Name}", exception));
        }

        if (value == null)
        {
            return Task.FromResult(AssertionResult.Failed("collection was null"));
        }

        var comparer = _comparer ?? Comparer<TKey>.Default;

        using var enumerator = value.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return AssertionResult._passedTask;
        }

        var prevKey = _keySelector(enumerator.Current);
        var index = 1;

        while (enumerator.MoveNext())
        {
            var currKey = _keySelector(enumerator.Current);

            if (comparer.Compare(prevKey, currKey) < 0)
            {
                return Task.FromResult(AssertionResult.Failed($"item at index {index} is out of order (key: {MessageValue.Format(currKey)}) compared to previous item (key: {MessageValue.Format(prevKey)})"));
            }

            prevKey = currKey;
            index++;
        }

        return AssertionResult._passedTask;
    }

    protected override string GetExpectation() => "to be ordered by key selector in descending order";
}
