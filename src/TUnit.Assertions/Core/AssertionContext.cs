using System.Text;

namespace TUnit.Assertions.Core;

/// <summary>
/// Contains the shared state for an assertion chain.
/// Combines evaluation context (value, timing, exceptions) with expression building (error messages).
/// All assertions in a chain share the same AssertionContext instance.
/// </summary>
/// <typeparam name="TValue">The type of value being asserted</typeparam>
public sealed class AssertionContext<TValue>
{
    /// <summary>
    /// Handles lazy evaluation, caching, and exception capture for the source value.
    /// </summary>
    public EvaluationContext<TValue> Evaluation { get; }

    /// <summary>
    /// Builds the assertion chain expression for error messages.
    /// Build and mutate the chain on one thread at a time. The builder is shared across calls.
    /// </summary>
    public StringBuilder ExpressionBuilder => _builder ??= BuildExpression();

    private StringBuilder? _builder;
    private readonly string? _expression;
    private string? _method;
    private string? _argument;
    private string? _secondArgument;

    internal AssertionContext(TValue? value, string? expression)
    {
        Evaluation = new EvaluationContext<TValue>(value);
        _expression = expression;
    }

    // Keep the first call inline. Once a chain or custom assertion asks for the mutable
    // builder, all further writes must go directly to that same instance.
    internal void AppendCall(string method, string? argument = null, string? secondArgument = null)
    {
        if (_builder == null && _method == null)
        {
            _method = method;
            _argument = argument;
            _secondArgument = secondArgument;
            return;
        }

        AppendCallTo(ExpressionBuilder, method, argument, secondArgument);
    }

    private StringBuilder BuildExpression()
    {
        var builder = Sources.AssertionExpressionBuilder.Create(_expression, extraCapacity: 32);
        if (_method != null)
        {
            AppendCallTo(builder, _method, _argument, _secondArgument);
        }

        return builder;
    }

    private static void AppendCallTo(StringBuilder builder, string method, string? argument, string? secondArgument)
    {
        builder.Append('.').Append(method).Append('(').Append(argument);
        if (secondArgument != null)
        {
            if (argument != null)
            {
                builder.Append(", ");
            }

            builder.Append(secondArgument);
        }

        builder.Append(')');
    }

    /// <summary>
    /// Creates a new assertion context with the given evaluation context and expression builder.
    /// </summary>
    public AssertionContext(EvaluationContext<TValue> evaluation, StringBuilder expressionBuilder)
    {
        Evaluation = evaluation ?? throw new ArgumentNullException(nameof(evaluation));
        _builder = expressionBuilder ?? throw new ArgumentNullException(nameof(expressionBuilder));
    }

    /// <summary>
    /// Creates a new assertion context for immediate values (no evaluation needed).
    /// </summary>
    public AssertionContext(TValue? value, StringBuilder expressionBuilder)
    {
        Evaluation = new EvaluationContext<TValue>(value);
        _builder = expressionBuilder ?? throw new ArgumentNullException(nameof(expressionBuilder));
    }

    /// <summary>
    /// Creates a derived context by transforming to a different type with automatic pending link transfer.
    /// This is the standard way to create type-transforming assertions (like WhenParsedInto, Match, IsTypeOf, etc).
    /// Automatically handles:
    /// - Transferring the expression builder
    /// - Carrying a pending And/Or link over to the new context, so an assertion built on it combines with
    ///   the previous assertion as it would on an unmapped context. The link stays on the new context, so an
    ///   assertion that is created again on it (a modifier returning a new instance) still combines with it
    /// - Moving pre-work already queued on this context (e.g. by <c>HasProperty</c>) to the new context, so it
    ///   runs before a carried link rather than inside it
    ///
    /// Uses lazy evaluation to prevent stack overflow in circular reference scenarios.
    /// </summary>
    /// <typeparam name="TNew">The target type after transformation</typeparam>
    /// <param name="evaluationFactory">Factory to create the new evaluation context from the current one</param>
    /// <returns>A new assertion context with pending links properly transferred</returns>
    public AssertionContext<TNew> Map<TNew>(Func<EvaluationContext<TValue>, EvaluationContext<TNew>> evaluationFactory)
    {
        return MapTo(evaluationFactory(Evaluation));
    }

    /// <summary>
    /// Maps like <see cref="Map{TNew}(Func{EvaluationContext{TValue}, EvaluationContext{TNew}})"/>, for a caller that
    /// has built the new evaluation already (<c>WhenParsedInto</c>), so it needs no factory delegate.
    /// </summary>
    internal AssertionContext<TNew> MapTo<TNew>(EvaluationContext<TNew> newEvaluation)
    {
        var newContext = new AssertionContext<TNew>(newEvaluation, ExpressionBuilder);

        // Transfer pending links from source context to handle cross-type chaining
        // e.g., Assert.That(response).IsOk().Or.IsCreated(), where IsCreated maps the context first.
        // The previous assertion joins the And/Or chain of the mapped type, so Or keeps its meaning.
        var (previousLink, combinerType) = TakeLinkForMap();
        if (previousLink != null && combinerType is { } combiner)
        {
            newContext._mappedLink = CreateMappedLink(previousLink, newEvaluation, ExpressionBuilder);
            newContext._mappedLinkType = combiner;
        }

        // Pre-work queued on this context runs before a carried link, not inside it, where a failure would
        // count as the first alternative of an Or failing instead of failing the chain.
        MovePendingPreWorkTo(newContext);

        return newContext;
    }

    /// <summary>
    /// Creates the factory for a link carried over by Map. A separate method, so the closure is only allocated when
    /// there is a link to carry, not on every Map.
    /// </summary>
    private static Func<Assertion<TNew>> CreateMappedLink<TNew>(
        Func<Assertion<TValue>> previousLink,
        EvaluationContext<TNew> newEvaluation,
        StringBuilder expressionBuilder)
    {
        return () => new Chaining.MappedLinkAssertion<TValue, TNew>(previousLink(), newEvaluation, expressionBuilder);
    }

    /// <summary>
    /// Moves pre-work already queued on this context (a <c>HasProperty</c> check, the <c>ContainsKey</c> check
    /// behind a dictionary <c>.Value</c>) to <paramref name="target"/>, ahead of any pre-work the target holds.
    /// Left behind, it would never run: only the assertion that is finally awaited runs pre-work, and it reads
    /// its own context.
    /// </summary>
    internal void MovePendingPreWorkTo<TNew>(AssertionContext<TNew> target)
    {
        if (PendingPreWork is not { } preWork)
        {
            return;
        }

        PendingPreWork = null;
        var existing = target.PendingPreWork;
        target.PendingPreWork = existing switch
        {
            null => preWork,
            // The target's pre-work runs an earlier assertion on this context's value (a pending And/Or link). When
            // that value is only valid once this pre-work has passed, a failure inside Assert.Multiple skips it, as
            // it skips the assertion that follows.
            _ when SkipAssertionOnPreWorkFailure => async () =>
            {
                if (await RunPreWorkAsync(preWork))
                {
                    await existing();
                }
            },
            _ => async () => { await preWork(); await existing(); },
        };

        if (PreservePendingPreWorkOnMap)
        {
            target.PreservePendingPreWorkOnMap = true;
            target.SkipAssertionOnPreWorkFailure = SkipAssertionOnPreWorkFailure;
        }
    }

    /// <summary>
    /// Convenience overload for simple value-to-value transformations.
    /// Wraps a simple mapper function in an evaluation context transformation.
    /// </summary>
    public AssertionContext<TNew> Map<TNew>(Func<TValue?, TNew?> mapper)
    {
        return Map(evalContext => evalContext.Map(mapper));
    }

    /// <summary>
    /// Convenience overload for async value-to-value transformations.
    /// Wraps an async mapper function in an evaluation context transformation.
    /// The Task is unwrapped, allowing assertions to chain on the result type directly.
    /// </summary>
    public AssertionContext<TNew> Map<TNew>(Func<TValue?, Task<TNew?>> asyncMapper)
    {
        return Map(evalContext => evalContext.Map(asyncMapper));
    }

    /// <summary>
    /// Maps like <see cref="Map{TNew}(Func{TValue, TNew})"/>, but runs a pending And/Or link as pre-work instead
    /// of combining with it. Used by drill-ins (<c>HasSingleItem().Item</c>, <c>ContainsKey(key).And.Value</c>)
    /// whose mapped value only exists once the previous assertion has passed. With <paramref name="readsSourceAgain"/>
    /// <see langword="false"/>, the mapper returns a value the previous assertion captured (<c>HasSingleItem().Item</c>),
    /// so re-evaluating the new context, as <c>WaitsFor</c> does, returns that value without reading the source again.
    /// </summary>
    internal AssertionContext<TNew> MapWithPendingLinkAsPreWork<TNew>(Func<TValue?, TNew?> mapper, bool readsSourceAgain = true)
    {
        var (pendingAssertion, _) = TakeLink();
        var mapped = readsSourceAgain ? Map(mapper) : Map(evaluation => evaluation.MapCaptured(mapper));
        if (pendingAssertion != null)
        {
            // Pre-work that Map carried over still runs first.
            Func<Task> linkPreWork = async () => await pendingAssertion.ExecuteCoreAsync();
            var existing = mapped.PendingPreWork;
            mapped.PendingPreWork = existing switch
            {
                null => linkPreWork,
                // The link runs an earlier assertion on this context's value. When that value is only valid once
                // the carried pre-work has passed, a failure inside Assert.Multiple skips it, as it skips the
                // assertion that follows.
                _ when SkipAssertionOnPreWorkFailure => async () =>
                {
                    if (await RunPreWorkAsync(existing))
                    {
                        await linkPreWork();
                    }
                },
                _ => async () => { await existing(); await linkPreWork(); },
            };
        }

        return mapped;
    }

    /// <summary>
    /// Maps to <typeparamref name="TNew"/>, carrying an already-captured <see cref="PendingPreWork"/> (e.g. the
    /// <c>ContainsKey</c> check a dictionary <c>.Value</c> drill-in holds) as <see cref="Map{TNew}(Func{TValue, TNew})"/>
    /// does. Used by generated collection-shape wrappers to identity-upcast a concrete value shape
    /// (<c>List&lt;T&gt;</c> → <c>IList&lt;T&gt;</c>).
    /// </summary>
    internal AssertionContext<TNew> MapPreservingPreWork<TNew>(Func<TValue?, TNew?> mapper) => Map(mapper);

    /// <summary>
    /// Maps to a side branch, such as the member that <c>Member(...)</c> checks, while the chain itself continues on
    /// this context. Pre-work queued on this context stays here, so it runs before the next assertion on the chain,
    /// and before an And/Or that the branch joins, rather than as part of the branch.
    /// </summary>
    internal AssertionContext<TNew> MapBranch<TNew>(Func<TValue?, TNew?> mapper)
    {
        var preWork = PendingPreWork;
        PendingPreWork = null;
        var branch = Map(mapper);
        PendingPreWork = preWork;
        return branch;
    }

    /// <inheritdoc cref="MapBranch{TNew}(Func{TValue, TNew})"/>
    internal AssertionContext<TNew> MapBranch<TNew>(Func<TValue?, Task<TNew?>> asyncMapper)
    {
        var preWork = PendingPreWork;
        PendingPreWork = null;
        var branch = Map(asyncMapper);
        PendingPreWork = preWork;
        return branch;
    }

    /// <summary>
    /// Runs and clears the pre-work queued on this context. Returns <see langword="false"/> when the assertion that
    /// follows should be skipped because the pre-work failed inside <see cref="Assert.Multiple"/> and
    /// <see cref="SkipAssertionOnPreWorkFailure"/> is set.
    /// </summary>
    internal async Task<bool> ExecutePendingPreWorkAsync()
    {
        if (PendingPreWork is not { } preWork)
        {
            return true;
        }

        PendingPreWork = null; // Clear before execution to prevent re-entry.
        return await RunPreWorkAsync(preWork) || !SkipAssertionOnPreWorkFailure;
    }

    /// <summary>
    /// Runs <paramref name="preWork"/> and returns whether it passed. Outside <see cref="Assert.Multiple"/> a failure
    /// throws, so this only returns <see langword="false"/> for a failure collected inside it.
    /// </summary>
    private static async Task<bool> RunPreWorkAsync(Func<Task> preWork)
    {
        using var currentScope = AssertionScope.CreateIsolatedScope();
        await preWork();

        return currentScope is null || !currentScope.HasExceptions;
    }

    /// <summary>
    /// Creates a detached context that shares this context's evaluation (so it sees the same value)
    /// but has its own expression builder and no pending link. Used to construct an inner assertion
    /// whose construction must NOT consume this context's And/Or pending link.
    /// </summary>
    internal AssertionContext<TValue> CreateDetached() => new(Evaluation, new StringBuilder());

    public AssertionContext<TException> MapException<TException>() where TException : Exception
    {
        return new AssertionContext<TException>(
            Evaluation.MapException<TException>(),
            ExpressionBuilder
        );
    }

    /// <summary>
    /// Gets the evaluated value and any exception that occurred.
    /// Evaluates once and caches the result for subsequent calls.
    /// </summary>
    public Task<(TValue? Value, Exception? Exception)> GetAsync()
    {
        return Evaluation.GetAsync();
    }

    /// <summary>
    /// Gets the timing information for this evaluation.
    /// Only meaningful after evaluation has occurred.
    /// </summary>
    public (DateTimeOffset Start, DateTimeOffset End) GetTiming()
    {
        return Evaluation.GetTiming();
    }

    /// <summary>
    /// Pending assertion to link with when the next assertion is constructed.
    /// Set by AndContinuation/OrContinuation, consumed by Assertion constructor.
    /// </summary>
    internal Assertion<TValue>? PendingLinkPrevious { get; private set; }

    /// <summary>
    /// The type of combiner (And/Or) for the pending link.
    /// </summary>
    internal CombinerType? PendingLinkType { get; private set; }

    /// <summary>
    /// Creates the link carried over by Map: the previous assertion, wrapped for this value type.
    /// Each assertion that takes the link, here or after further maps, gets its own copy of the wrapper,
    /// which keeps per-run state, so one assertion's run never counts for another. After a further .And/.Or
    /// on this context it returns the assertion that link points to, which keeps no such state.
    /// </summary>
    private Func<Assertion<TValue>>? _mappedLink;

    /// <summary>
    /// The type of combiner (And/Or) for the link carried over by Map.
    /// </summary>
    private CombinerType _mappedLinkType;

    /// <summary>
    /// Whether the link carried over by Map has been taken. Only read while the link is still carried,
    /// which is after an assertion built on this context took it (<see cref="TakeLink"/> clears the link).
    /// <see cref="ReleaseMappedLink"/> clears it for an assertion that is also a source.
    /// </summary>
    private bool _mappedLinkTaken;

    /// <summary>
    /// Pre-work to execute before evaluating assertions in this context.
    /// Used for cross-type assertion chaining (e.g., the <c>ContainsKey</c> check before <c>.Value</c>).
    /// </summary>
    internal Func<Task>? PendingPreWork { get; set; }

    /// <summary>
    /// Carries <see cref="SkipAssertionOnPreWorkFailure"/> along with the pending pre-work when drill-in
    /// operations map through intermediate types. The pre-work itself moves on every map.
    /// </summary>
    internal bool PreservePendingPreWorkOnMap { get; set; }

    /// <summary>
    /// Skips the mapped assertion when pending pre-work fails inside <see cref="Assert.Multiple"/>.
    /// Used when the mapped value is only valid after the pre-work succeeds.
    /// </summary>
    internal bool SkipAssertionOnPreWorkFailure { get; set; }

    /// <summary>
    /// Sets the pending link state for the next assertion to consume.
    /// Called by AndContinuation/OrContinuation constructors.
    /// </summary>
    internal void SetPendingLink(Assertion<TValue> previous, CombinerType type)
    {
        PendingLinkPrevious = previous;
        PendingLinkType = type;
    }

    /// <summary>
    /// Takes the link an assertion built on this context combines with: the pending link, which is cleared, or
    /// else the link carried over by Map, which stays, as the pre-work it replaces did, so an assertion that is
    /// created again on this context (a modifier returning a new instance) keeps it. When a further .And/.Or
    /// adds a pending link to a context that carries a link from Map, the pending link takes its place, so an
    /// assertion created again after it still combines with the whole chain.
    /// Called by Assertion constructor to auto-detect chaining.
    /// </summary>
    internal (Assertion<TValue>? previous, CombinerType? type) TakeLinkForAssertion()
    {
        if (PendingLinkPrevious is null && _mappedLink is { } mappedLink)
        {
            _mappedLinkTaken = true;
            return (mappedLink(), _mappedLinkType);
        }

        var result = (PendingLinkPrevious, PendingLinkType);
        PendingLinkPrevious = null;
        PendingLinkType = null;
        if (_mappedLink is not null && result is ({ } previous, { } type))
        {
            // The assertion the pending link points to already includes the link from Map.
            _mappedLink = () => previous;
            _mappedLinkType = type;
        }

        return result;
    }

    /// <summary>
    /// Takes the link for anything other than an assertion built on this context (<c>Member</c>, a drill-in,
    /// a further Map). A link carried over by Map is consumed as well.
    /// </summary>
    internal (Assertion<TValue>? previous, CombinerType? type) TakeLink()
    {
        var link = TakeLinkForAssertion();
        _mappedLink = null;
        return link;
    }

    /// <summary>
    /// Lets a further Map carry the link from Map again after an assertion on this context took it. For an assertion
    /// that is also a source (<c>WhenParsedInto</c>): the chain can continue on it, and the next assertion then replaces
    /// it, so a map that follows (<c>IsTypeOf</c>, <c>HasProperty</c>, a generated assertion on a non-sealed type) must
    /// still be able to carry the link.
    /// </summary>
    internal void ReleaseMappedLink() => _mappedLinkTaken = false;

    /// <summary>
    /// Takes the link a further Map carries over: the pending link, or a link carried over by an earlier
    /// Map that no assertion has taken yet (two maps in a row). A link an assertion has taken already
    /// belongs to that assertion, so mapping its context again (e.g. to wrap it) must not run it twice.
    /// </summary>
    private (Func<Assertion<TValue>>? previous, CombinerType? type) TakeLinkForMap()
    {
        if (PendingLinkPrevious is null && _mappedLink is { } mappedLink)
        {
            if (_mappedLinkTaken)
            {
                return (null, null);
            }

            // Passed on as a factory, so each assertion on the next context still gets its own copy.
            _mappedLink = null;
            return (mappedLink, _mappedLinkType);
        }

        var (previous, type) = TakeLink();
        return previous is null ? (null, null) : (() => previous, type);
    }

    /// <summary>
    /// Converts a non-nullable reference type context to its nullable equivalent.
    /// This is safe because reference types and their nullable counterparts have identical runtime representations.
    /// Used primarily by the assertion source generator to handle non-nullable to nullable conversions.
    /// IMPORTANT: This should only be called when TValue is a reference type (class).
    /// </summary>
    /// <returns>The same context instance viewed as nullable</returns>
    internal AssertionContext<TValue?> AsNullable()
    {
        // This cast is safe because for reference types, TValue and TValue?
        // have the same runtime representation. We are only changing the
        // compiler's static analysis view of the type.
        // The generator ensures this is only called for reference types.
        return (AssertionContext<TValue?>)(object)this;
    }
}
