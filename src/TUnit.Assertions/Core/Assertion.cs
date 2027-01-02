using System.Runtime.CompilerServices;
using System.Text;
using TUnit.Assertions.Exceptions;

namespace TUnit.Assertions.Core;

/// <summary>
/// Base class for all assertions in the new architecture.
/// Each assertion represents a single check that can be chained with others.
/// All assertions in a chain share the same AssertionContext.
/// </summary>
///
/// Note: This class does NOT implement IAssertionSource to enforce type-safe chaining.
/// Only sources (ValueAssertion, CollectionAssertion, etc.) and continuations (AndContinuation,
/// OrContinuation) implement IAssertionSource. This design prevents direct chaining of assertions
/// without And/Or keywords and prevents awaiting bare sources without an assertion.
/// <typeparam name="TValue">The type of value being asserted</typeparam>
public abstract class Assertion<TValue> : IAssertion
{
    /// <summary>
    /// The assertion context shared by all assertions in this chain.
    /// Contains the evaluation context (value, timing, exceptions) and expression builder (error messages).
    /// </summary>
    protected readonly AssertionContext<TValue> Context;

    /// <summary>
    /// Internal accessor for the context, used by And/OrAssertion to access context from assertion parameters.
    /// </summary>
    internal AssertionContext<TValue> InternalContext => Context;

    /// <summary>
    /// Custom message added via .Because() to explain why the assertion should pass.
    /// </summary>
    private string? _becauseMessage;

    /// <summary>
    /// Wrapped execution for And/Or chaining.
    /// When set, AssertAsync() delegates to this wrapper instead of executing directly.
    /// </summary>
    private Assertion<TValue>? _wrappedExecution;

    /// <summary>
    /// Internal accessor for the wrapped execution, used by derived classes to check combiner type.
    /// </summary>
    protected internal Assertion<TValue>? InternalWrappedExecution => _wrappedExecution;

    protected Assertion(AssertionContext<TValue> context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));

        // Auto-detect chaining from context state
        var (previous, combiner) = context.TakeLinkForAssertion();
        if (previous != null)
        {
            _wrappedExecution = combiner == CombinerType.And
                ? new Chaining.AndAssertion<TValue>(previous, this)
                : new Chaining.OrAssertion<TValue>(previous, this);
        }
    }

    /// <summary>
    /// Implements the specific check logic for this assertion.
    /// Called after the context has been evaluated.
    /// Override this method if your assertion uses the default AssertAsync() flow.
    /// If you override AssertAsync() with custom logic (like AndAssertion/OrAssertion), you don't need to implement this.
    /// </summary>
    /// <param name="metadata">Metadata about the evaluation including value, exception, and timing information</param>
    /// <returns>The result of the assertion check</returns>
    protected virtual Task<AssertionResult> CheckAsync(EvaluationMetadata<TValue> metadata)
    {
        throw new NotImplementedException($"{GetType().Name} must override either CheckAsync() or AssertAsync()");
    }

    /// <summary>
    /// Gets a human-readable description of what this assertion expects.
    /// Used in error messages.
    /// </summary>
    protected abstract string GetExpectation();

    /// <summary>
    /// Internal accessor for GetExpectation(), used by And/OrAssertion to build combined error messages.
    /// </summary>
    internal string InternalGetExpectation() => GetExpectation();

    /// <summary>
    /// Internal accessor for CheckAsync(), allowing one assertion to delegate its check to another
    /// (e.g. dictionary assertions that reuse the collection assertion logic while preserving
    /// dictionary-specific chaining).
    /// </summary>
    internal Task<AssertionResult> InternalCheckAsync(EvaluationMetadata<TValue> metadata) => CheckAsync(metadata);

    /// <summary>
    /// The expectation followed by the reason given with <see cref="Because"/>, if any, as failure messages show it.
    /// </summary>
    internal string GetExpectationWithReason()
    {
        var expectation = GetExpectation();
        if (_becauseMessage is null)
        {
            return expectation;
        }

        var reason = _becauseMessage.StartsWith("because ", StringComparison.OrdinalIgnoreCase)
            ? _becauseMessage
            : $"because {_becauseMessage}";
        return $"{expectation}, {reason}";
    }

    /// <summary>
    /// The expectation of the whole And/Or chain that ends with this assertion, for an assertion that runs the chain as
    /// its own check, such as an inline Length or Member.
    /// </summary>
    internal string GetChainExpectation() => (_wrappedExecution ?? this).GetExpectationWithReason();

    /// <summary>
    /// Adds a custom message explaining why this assertion should pass.
    /// This message will be included in the error message if the assertion fails.
    /// </summary>
    public Assertion<TValue> Because(string message)
    {
        // Trim whitespace from the message
        _becauseMessage = message?.Trim();
        Context.ExpressionBuilder.Append($".Because(\"{message}\")");
        return this;
    }

    /// <summary>
    /// Main assertion execution flow.
    /// Evaluates the context (if not already evaluated), checks the condition,
    /// and throws if the assertion fails (or adds to AssertionScope if within Assert.Multiple).
    /// If this assertion is part of an And/Or chain, delegates to the wrapper.
    /// </summary>
    public virtual Task<TValue?> AssertAsync()
    {
        if (Context.PendingPreWork != null)
        {
            return ExecuteWithPreWorkAsync();
        }

        return _wrappedExecution?.AssertAsync() ?? ExecuteCoreAsync();
    }

    private async Task<TValue?> ExecuteWithPreWorkAsync()
    {
        if (!await Context.ExecutePendingPreWorkAsync())
        {
            return default;
        }

        return await (_wrappedExecution?.AssertAsync() ?? ExecuteCoreAsync());
    }

    /// <summary>
    /// Executes the core assertion logic without delegation.
    /// Used internally by AndAssertion/OrAssertion to avoid infinite recursion.
    /// </summary>
    internal async Task<TValue?> ExecuteCoreAsync()
    {
        if (Context.PendingPreWork != null && !await Context.ExecutePendingPreWorkAsync())
        {
            return default;
        }

        // If this is an And/OrAssertion (composite), delegate to AssertAsync which has custom logic
        if (this is Chaining.AndAssertion<TValue> or Chaining.OrAssertion<TValue>)
        {
            return await AssertAsync();
        }

        // Normal single-assertion execution (never delegates to wrapper)
        if (!Context.Evaluation.TryGetCompleted(out var contextResult))
        {
            contextResult = await Context.GetAsync();
        }

        var result = await CreateMetadataAndCheckAsync(contextResult.Value, contextResult.Exception);

        if (!result.IsPassed)
        {
            ThrowOrAccumulateFailure(result);
        }

        return contextResult.Value;
    }

    // Create EvaluationMetadata in a separate scope to avoid creating additional
    //  DateTimeOffset fields in the state machine
    private Task<AssertionResult> CreateMetadataAndCheckAsync(TValue? value, Exception? exception)
    {
        var metadata = Context.Evaluation.CreateMetadata(value, exception);
        var scope = AssertionScope.GetCurrentAssertionScope();
        return scope is null ? CheckAsync(metadata) : CheckCollectingFailureAsync(scope, metadata);
    }

    // Inside Assert.Multiple, assertions awaited by CheckAsync must still throw, or a check that catches their failure
    // never sees it. A failure that escapes CheckAsync is collected as before, so this check adds no second failure.
    private Task<AssertionResult> CheckCollectingFailureAsync(AssertionScope scope, EvaluationMetadata<TValue> metadata) =>
        scope.RunAndCollectFailureAsync(() => CheckAsync(metadata), AssertionResult.Passed);

    private void ThrowOrAccumulateFailure(AssertionResult result)
    {
        var assertionException = CreateException(result);
        var currentScope = AssertionScope.GetCurrentAssertionScope();

        if (currentScope != null)
        {
            // Within Assert.Multiple - accumulate exception instead of throwing
            currentScope.AddException((AssertionException)assertionException);
        }
        else
        {
            // No scope - throw immediately
            throw assertionException;
        }
    }

    /// <summary>
    /// Enables await syntax on assertions.
    /// Example: await Assert.That(value).IsEqualTo(5);
    /// </summary>
    public TaskAwaiter<TValue?> GetAwaiter() => AssertAsync().GetAwaiter();

    /// <summary>
    /// Helper method to check if we're mixing And/Or combiners and throw if so.
    /// </summary>
    protected void ThrowIfMixingCombiner<TCombinerToAvoid>()
        where TCombinerToAvoid : Assertion<TValue>
    {
        if (_wrappedExecution is TCombinerToAvoid)
        {
            throw new MixedAndOrAssertionsException();
        }
    }

    /// <summary>
    /// Creates an And continuation for chaining additional assertions.
    /// All assertions in an And chain must pass.
    /// </summary>
    public AndContinuation<TValue> And
    {
        get
        {
            ThrowIfMixingCombiner<Chaining.OrAssertion<TValue>>();
            return new(Context, _wrappedExecution ?? this);
        }
    }

    /// <summary>
    /// Creates an Or continuation for chaining alternative assertions.
    /// At least one assertion in an Or chain must pass.
    /// </summary>
    public OrContinuation<TValue> Or
    {
        get
        {
            ThrowIfMixingCombiner<Chaining.AndAssertion<TValue>>();
            return new(Context, _wrappedExecution ?? this);
        }
    }

    /// <summary>
    /// Creates an AssertionException with a formatted error message.
    /// </summary>
    protected Exception CreateException(AssertionResult result)
    {
        var failure = $"""
            {result.Message}

            at {Context.ExpressionBuilder}
            """;

        return AssertionException.CreateFromExpectation(GetExpectationWithReason(), failure, result.Exception);
    }

    /// <summary>
    /// Appends an expression fragment to the expression builder.
    /// Used by extension methods to build the full assertion expression.
    /// </summary>
    protected internal void AppendExpression(string expression)
    {
        if (!string.IsNullOrEmpty(expression))
        {
            Context.ExpressionBuilder.Append(expression);
        }
    }

    /// <summary>
    /// Explicitly implements the non-generic <see cref="IAssertion.AssertAsync"/> method.
    /// This allows any assertion to be executed via the <see cref="IAssertion"/> interface
    /// without losing the strongly-typed return value from the public <see cref="AssertAsync()"/> method.
    /// </summary>
    Task IAssertion.AssertAsync() => AssertAsync();
}
