using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using TUnit.Assertions.Core;
using TUnit.Assertions.Exceptions;

namespace TUnit.Assertions.Conditions;

internal interface ITypeErasedMemberAssertion
{
    Assertion<object?> CreateTypeErasedAssertion();
}

/// <summary>
/// Result of a member assertion that allows returning to the parent object context.
/// Enables chaining multiple member assertions on the same parent object.
/// Implements IAssertion to allow use in Satisfies() lambdas that accept IAssertion.
/// </summary>
public class MemberAssertionResult<TObject> : IAssertion, ITypeErasedMemberAssertion
{
    private readonly AssertionContext<TObject> _parentContext;
    private readonly Assertion<object?> _memberAssertion;

    internal MemberAssertionResult(AssertionContext<TObject> parentContext, Assertion<object?> memberAssertion)
    {
        _parentContext = parentContext ?? throw new ArgumentNullException(nameof(parentContext));
        _memberAssertion = memberAssertion ?? throw new ArgumentNullException(nameof(memberAssertion));
    }

    /// <summary>
    /// Implements IAssertion.AssertAsync to allow use in Satisfies() lambdas.
    /// Executes the member assertion and returns a Task (not TObject).
    /// </summary>
    async Task IAssertion.AssertAsync()
    {
        await ExecuteAsync();
    }

    // An outer Member whose lambda returns this result keeps only the assertion built here, so that assertion takes
    // over the pre-work queued on the parent (e.g. the HasSingleItem check behind .Item) and runs it before reading
    // the value, as awaiting this result does.
    Assertion<object?> ITypeErasedMemberAssertion.CreateTypeErasedAssertion() =>
        new TypeErasedAssertion<TObject>(new MemberExecutionWrapper<TObject>(_parentContext, _memberAssertion));

    /// <summary>
    /// Returns an And continuation that operates on the parent object's context,
    /// allowing chaining of multiple member assertions on the same parent object.
    /// </summary>
    public AndContinuation<TObject> And
    {
        get
        {
            // Create a wrapper that executes the member assertion then returns to parent context
            var wrapper = new MemberExecutionWrapper<TObject>(_parentContext, _memberAssertion);
            return new AndContinuation<TObject>(_parentContext, wrapper);
        }
    }

    /// <summary>
    /// Returns an Or continuation that operates on the parent object's context.
    /// </summary>
    public OrContinuation<TObject> Or
    {
        get
        {
            var wrapper = new MemberExecutionWrapper<TObject>(_parentContext, _memberAssertion);
            return new OrContinuation<TObject>(_parentContext, wrapper);
        }
    }

    /// <summary>
    /// Enables await syntax by executing the member assertion and returning the parent object.
    /// </summary>
    public System.Runtime.CompilerServices.TaskAwaiter<TObject?> GetAwaiter()
    {
        return ExecuteAsync().GetAwaiter();
    }

    /// <summary>
    /// Implicit conversion to Assertion&lt;TObject&gt; to allow Member() to be used as the final statement
    /// in contexts that expect an Assertion, such as Satisfies() lambdas.
    /// </summary>
    public static implicit operator Assertion<TObject>(MemberAssertionResult<TObject> result)
    {
        return new MemberExecutionWrapper<TObject>(result._parentContext, result._memberAssertion);
    }

    private async Task<TObject?> ExecuteAsync()
    {
        // Pre-work queued on the parent (e.g. by HasProperty) stays there when Member maps to the member, so run it
        // first, as any assertion on the parent would.
        if (!await _parentContext.ExecutePendingPreWorkAsync())
        {
            return default;
        }

        await _memberAssertion.AssertAsync();

        var (parentValue, _) = await _parentContext.GetAsync();
        return parentValue;
    }
}

/// <summary>
/// Internal wrapper that executes a member assertion and returns the parent object value.
/// This enables chaining multiple member assertions on the same parent object.
/// </summary>
internal class MemberExecutionWrapper<TObject> : Assertion<TObject>
{
    private readonly Assertion<object?> _memberAssertion;

    public MemberExecutionWrapper(AssertionContext<TObject> parentContext, Assertion<object?> memberAssertion)
        : base(parentContext)
    {
        _memberAssertion = memberAssertion ?? throw new ArgumentNullException(nameof(memberAssertion));
    }

    public override async Task<TObject?> AssertAsync()
    {
        if (!await Context.ExecutePendingPreWorkAsync())
        {
            return default;
        }

        await _memberAssertion.AssertAsync();

        var (parentValue, _) = await Context.GetAsync();
        return parentValue;
    }

    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<TObject> metadata)
    {
        await _memberAssertion.AssertAsync();
        return AssertionResult.Passed;
    }

    protected override string GetExpectation() => _memberAssertion.InternalGetExpectation();
}

/// <summary>
/// Type-erased wrapper for assertions to allow storing different types in MemberAssertionResult.
/// </summary>
internal class TypeErasedAssertion<T> : Assertion<object?>
{
    private readonly Assertion<T> _innerAssertion;

    private readonly StrongBox<bool> _innerRanInEvaluation;

    public TypeErasedAssertion(Assertion<T> innerAssertion)
        : this(innerAssertion ?? throw new ArgumentNullException(nameof(innerAssertion)), new StrongBox<bool>())
    {
    }

    private TypeErasedAssertion(Assertion<T> innerAssertion, StrongBox<bool> innerRanInEvaluation)
        : base(CreateContext(innerAssertion, innerRanInEvaluation))
    {
        _innerAssertion = innerAssertion;
        _innerRanInEvaluation = innerRanInEvaluation;
    }

    // Its value is the one the inner assertion returns, read by running that assertion. Reading the inner context
    // first would evaluate a mapped value before the assertions linked ahead of it in the chain have run.
    private static AssertionContext<object?> CreateContext(Assertion<T> innerAssertion, StrongBox<bool> innerRanInEvaluation)
        => new(
            new EvaluationContext<object?>(async () =>
            {
                var value = await innerAssertion.AssertAsync();
                innerRanInEvaluation.Value = true;
                return (value, null);
            }),
            innerAssertion.InternalContext.ExpressionBuilder);

    // The first run checks the inner assertion while reading the value. The evaluation is cached, so every later
    // run checks it here: a failure it only recorded inside Assert.Multiple must not count as a pass the next time.
    protected override async Task<AssertionResult> CheckAsync(EvaluationMetadata<object?> metadata)
    {
        if (_innerRanInEvaluation.Value)
        {
            _innerRanInEvaluation.Value = false;
        }
        else
        {
            await _innerAssertion.AssertAsync();
        }

        return AssertionResult.Passed;
    }

    protected override string GetExpectation() => _innerAssertion.InternalGetExpectation();
}

/// <summary>
/// Simple adapter to wrap an AssertionContext as an IAssertionSource.
/// Used to pass member context to the assertion lambda.
/// </summary>
public class AssertionSourceAdapter<T> : IAssertionSource<T>
{
    public AssertionContext<T> Context { get; }

    public AssertionSourceAdapter(AssertionContext<T> context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <summary>
    /// Asserts that the value is of the specified type and returns an assertion on the casted value.
    /// Example: await Assert.That(obj).Member(x => x.Property).Satisfies(val => val.IsTypeOf<string>());
    /// </summary>
    public TypeOfAssertion<T, TExpected> IsTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsTypeOf<{typeof(TExpected).Name}>()");
        return new TypeOfAssertion<T, TExpected>(Context);
    }

    public IsAssignableToAssertion<TTarget, T> IsAssignableTo<TTarget>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableTo<{typeof(TTarget).Name}>()");
        return new IsAssignableToAssertion<TTarget, T>(Context);
    }

    public IsNotAssignableToAssertion<TTarget, T> IsNotAssignableTo<TTarget>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableTo<{typeof(TTarget).Name}>()");
        return new IsNotAssignableToAssertion<TTarget, T>(Context);
    }

    public IsAssignableFromAssertion<TSource, T> IsAssignableFrom<TSource>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableFrom<{typeof(TSource).Name}>()");
        return new IsAssignableFromAssertion<TSource, T>(Context);
    }

    public IsNotAssignableFromAssertion<TSource, T> IsNotAssignableFrom<TSource>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableFrom<{typeof(TSource).Name}>()");
        return new IsNotAssignableFromAssertion<TSource, T>(Context);
    }

    /// <summary>
    /// Asserts that the value is NOT of the specified type.
    /// Example: await Assert.That(obj).Member(x => x.Property).Satisfies(val => val.IsNotTypeOf<int>());
    /// </summary>
    public IsNotTypeOfAssertion<T, TExpected> IsNotTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotTypeOf<{typeof(TExpected).Name}>()");
        return new IsNotTypeOfAssertion<T, TExpected>(Context);
    }
}

/// <summary>
/// Specialized adapter for collection member assertions.
/// Implements IAssertionSource&lt;TCollection&gt; while providing collection assertion methods from CollectionAssertionBase.
/// </summary>
public class CollectionMemberAssertionAdapter<TCollection, TItem> : Sources.CollectionAssertionBase<TCollection, TItem>
    where TCollection : IEnumerable<TItem>
{
    internal CollectionMemberAssertionAdapter(AssertionContext<TCollection> context)
        : base(context)
    {
    }
}

/// <summary>
/// Specialized adapter for dictionary member assertions.
/// Implements IAssertionSource&lt;TDictionary&gt; while providing dictionary assertion methods from DictionaryAssertionBase.
/// </summary>
public class DictionaryMemberAssertionAdapter<TDictionary, TKey, TValue> : Sources.DictionaryAssertionBase<TDictionary, TKey, TValue>
    where TDictionary : IReadOnlyDictionary<TKey, TValue>
    where TKey : notnull
{
    internal DictionaryMemberAssertionAdapter(AssertionContext<TDictionary> context)
        : base(context)
    {
    }
}

/// <summary>
/// Combines a pending assertion with a member assertion using AND logic.
/// Both assertions must pass for the overall assertion to succeed.
/// </summary>
internal class CombinedAndAssertion<TObject> : Assertion<object?>
{
    private readonly Assertion<TObject> _pendingAssertion;
    private readonly Assertion<object?> _memberAssertion;

    // A branch, so pre-work queued on the parent stays there: whatever runs the chain (the awaited result, its
    // And/Or wrapper, the next assertion on the parent) runs it first, not as part of this assertion.
    public CombinedAndAssertion(AssertionContext<TObject> parentContext, Assertion<TObject> pendingAssertion, Assertion<object?> memberAssertion)
        : base(parentContext.MapBranch<object?>(val => val))
    {
        _pendingAssertion = pendingAssertion ?? throw new ArgumentNullException(nameof(pendingAssertion));
        _memberAssertion = memberAssertion ?? throw new ArgumentNullException(nameof(memberAssertion));
    }

    public override async Task<object?> AssertAsync()
    {
        // Execute the pending assertion first (which should throw if it fails)
        await _pendingAssertion.AssertAsync();

        // Then execute the member assertion
        await _memberAssertion.AssertAsync();

        return null;
    }

    protected override string GetExpectation()
    {
        return $"{_pendingAssertion.InternalGetExpectation()} AND {_memberAssertion.InternalGetExpectation()}";
    }
}

/// <summary>
/// Combines a pending assertion with a member assertion using OR logic.
/// At least one assertion must pass for the overall assertion to succeed.
/// </summary>
internal class CombinedOrAssertion<TObject> : Assertion<object?>
{
    private readonly Assertion<TObject> _pendingAssertion;
    private readonly Assertion<object?> _memberAssertion;

    // A branch, so pre-work queued on the parent stays there and runs before the chain: it must not count as a
    // failure of the first side, nor of this assertion when a further Or continues the chain.
    public CombinedOrAssertion(AssertionContext<TObject> parentContext, Assertion<TObject> pendingAssertion, Assertion<object?> memberAssertion)
        : base(parentContext.MapBranch<object?>(val => val))
    {
        _pendingAssertion = pendingAssertion ?? throw new ArgumentNullException(nameof(pendingAssertion));
        _memberAssertion = memberAssertion ?? throw new ArgumentNullException(nameof(memberAssertion));
    }

    public override Task<object?> AssertAsync()
    {
        // Inside Assert.Multiple, each side must still throw, or a failed side looks like a pass. Only the combined
        // failure is collected.
        var scope = AssertionScope.GetCurrentAssertionScope();
        return scope is null ? AssertEitherSideAsync() : scope.RunAndCollectFailureAsync(AssertEitherSideAsync, null);
    }

    private async Task<object?> AssertEitherSideAsync()
    {
        Exception? firstException = null;

        try
        {
            await _pendingAssertion.AssertAsync();
            // First assertion passed, no need to check the second
            return null;
        }
        catch (Exception ex)
        {
            firstException = ex;
        }

        try
        {
            await _memberAssertion.AssertAsync();
            // Second assertion passed, overall succeeds
            return null;
        }
        catch (Exception secondException)
        {
            // Both failed, throw combined error
            throw AssertionException.Create(
                $"Both conditions failed:\n1) {firstException.Message}\n2) {secondException.Message}",
                GetCause(firstException) ?? GetCause(secondException));
        }
    }

    // An exception that is not an assertion failure, such as one thrown by a predicate, is the cause itself.
    private static Exception? GetCause(Exception exception)
        => exception is AssertionException ? exception.InnerException : exception;

    protected override string GetExpectation()
    {
        return $"{_pendingAssertion.InternalGetExpectation()} OR {_memberAssertion.InternalGetExpectation()}";
    }
}
