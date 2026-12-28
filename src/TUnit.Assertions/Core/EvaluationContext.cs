namespace TUnit.Assertions.Core;

/// <summary>
/// Represents the evaluation context for an assertion chain.
/// Handles lazy evaluation, caching, and exception capture.
/// Shared by all assertions in a chain - evaluates once, caches result.
/// </summary>
/// <typeparam name="TValue">The type of value being evaluated</typeparam>
public sealed class EvaluationContext<TValue> : IEvaluationParent
{
    private readonly Func<Task<(TValue?, Exception?)>>? _evaluator;

    /// <summary>
    /// The context this one's value is mapped from (<see cref="Map{TNew}(Func{TValue, TNew})"/>, <c>WhenParsedInto</c>),
    /// or <see langword="null"/> when this context reads its value itself (a delegate, a task, an immediate value).
    /// </summary>
    private readonly IEvaluationParent? _parent;
    private TValue? _value;
    private Exception? _exception;
    private bool _evaluated;
    private DateTimeOffset _startTime;
    private DateTimeOffset _endTime;
    private ImmediateTimestamp? _immediateTimestamp;

    private sealed class ImmediateTimestamp
    {
        public DateTimeOffset Value { get; } = DateTimeOffset.Now;
    }

    /// <summary>
    /// Creates a context for lazy evaluation (delegates, funcs, tasks)
    /// </summary>
    public EvaluationContext(Func<Task<(TValue?, Exception?)>> evaluator)
    {
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
    }

    /// <summary>
    /// Creates a context whose <paramref name="evaluator"/> maps <paramref name="parent"/>'s value, so
    /// <see cref="ReevaluateAsync"/> re-evaluates <paramref name="parent"/> first. With a <see langword="null"/>
    /// <paramref name="parent"/> it is the same as the public constructor.
    /// </summary>
    internal EvaluationContext(Func<Task<(TValue?, Exception?)>> evaluator, IEvaluationParent? parent)
        : this(evaluator)
    {
        _parent = parent;
    }

    /// <summary>
    /// Creates a context for immediate values (no evaluation needed)
    /// </summary>
    public EvaluationContext(TValue? value)
    {
        _value = value;
        _evaluated = true;
    }

    internal bool TryGetCompleted(out (TValue? Value, Exception? Exception) result)
    {
        if (!_evaluated)
        {
            result = default;
            return false;
        }

        result = (_value, _exception);
        return true;
    }

    internal EvaluationMetadata<TValue> CreateMetadata(TValue? value, Exception? exception)
    {
        return _evaluator is null
            ? new EvaluationMetadata<TValue>(value, this)
            : new EvaluationMetadata<TValue>(value, exception, _startTime, _endTime);
    }

    /// <summary>
    /// Gets the evaluated value and any exception that occurred.
    /// Evaluates once and caches the result for subsequent calls.
    /// </summary>
    public async Task<(TValue? Value, Exception? Exception)> GetAsync()
    {
        if (!_evaluated)
        {
            _startTime = DateTimeOffset.Now;
            (_value, _exception) = await _evaluator!();
            _endTime = DateTimeOffset.Now;
            _evaluated = true;
        }
        return (_value, _exception);
    }

    /// <summary>
    /// Re-evaluates the source by bypassing the cache and invoking the evaluator again.
    /// Used by polling assertions like WaitsFor that need to observe changing values.
    /// For immediate values (created without an evaluator), returns the cached value.
    /// A value mapped from another context (a member, a type check, a parsed string) is computed from that context's
    /// cached value, so that context is re-evaluated first, which re-reads the source behind it.
    /// </summary>
    /// <returns>The freshly evaluated value and any exception that occurred</returns>
    public Task<(TValue? Value, Exception? Exception)> ReevaluateAsync() => ReevaluateAsync(null);

    /// <summary>
    /// Re-evaluates like <see cref="ReevaluateAsync()"/> for one read of <paramref name="session"/>. A read that
    /// completes after the session abandoned its reads returns its result without caching it, here or in the contexts
    /// this one is mapped from.
    /// </summary>
    internal async Task<(TValue? Value, Exception? Exception)> ReevaluateAsync(PollingSession? session)
    {
        if (_evaluator == null)
        {
            return (_value, _exception);
        }

        var startTime = DateTimeOffset.Now;
        if (_parent != null)
        {
            await _parent.ReevaluateAsync(session);
        }

        var (value, exception) = await _evaluator();
        var endTime = DateTimeOffset.Now;

        if (session is null)
        {
            Cache(value, exception, startTime, endTime);
        }
        else
        {
            // Under the session's lock, so a read cannot cache its result after the session abandoned it.
            lock (session)
            {
                if (!session.IsAbandoned)
                {
                    Cache(value, exception, startTime, endTime);
                }
            }
        }

        return (value, exception);
    }

    /// <inheritdoc/>
    Task IEvaluationParent.ReevaluateAsync(PollingSession? session) => ReevaluateAsync(session);

    private void Cache(TValue? value, Exception? exception, DateTimeOffset startTime, DateTimeOffset endTime)
    {
        _value = value;
        _exception = exception;
        _startTime = startTime;
        _endTime = endTime;
        _evaluated = true;
    }

    /// <summary>
    /// Creates a derived context by mapping the value to a different type.
    /// Used for type transformations like IsTypeOf&lt;T&gt;().
    /// The mapping function is only called if evaluation succeeds (no exception).
    /// </summary>
    public EvaluationContext<TNew> Map<TNew>(Func<TValue?, TNew?> mapper) => MapCore(mapper, this);

    /// <summary>
    /// Maps like <see cref="Map{TNew}(Func{TValue, TNew})"/> for a mapper that returns a value captured earlier
    /// (<c>HasSingleItem().Item</c>) rather than one computed from this context's value. The new context has no
    /// parent, so re-evaluating it returns the captured value without reading the source again.
    /// </summary>
    internal EvaluationContext<TNew> MapCaptured<TNew>(Func<TValue?, TNew?> mapper) => MapCore(mapper, null);

    private EvaluationContext<TNew> MapCore<TNew>(Func<TValue?, TNew?> mapper, IEvaluationParent? parent)
    {
        return new EvaluationContext<TNew>(async () =>
        {
            var (value, exception) = await GetAsync();
            if (exception != null)
            {
                return (default(TNew), exception);
            }

            try
            {
                return (mapper(value), null);
            }
            catch (Exception ex)
            {
                return (default(TNew), ex);
            }
        }, parent);
    }

    /// <summary>
    /// Creates a derived context by mapping the value to a different type using an async mapper.
    /// Used for type transformations that require async operations (e.g., HTTP response to JSON).
    /// The mapping function is only called if evaluation succeeds (no exception).
    /// </summary>
    public EvaluationContext<TNew> Map<TNew>(Func<TValue?, Task<TNew?>> asyncMapper)
    {
        return new EvaluationContext<TNew>(async () =>
        {
            var (value, exception) = await GetAsync();
            if (exception != null)
            {
                return (default(TNew), exception);
            }

            try
            {
                var mappedValue = await asyncMapper(value);
                return (mappedValue, null);
            }
            catch (Exception ex)
            {
                return (default(TNew), ex);
            }
        }, this);
    }

    public EvaluationContext<TException> MapException<TException>() where TException : Exception
    {
        // No parent: the delegate here is the action under test, so polling the exception does not run it again.
        return new EvaluationContext<TException>(async () =>
        {
            var (value, exception) = await GetAsync();
            if (exception is TException tException)
            {
                return (tException, null);
            }

            return (null, exception);
        });
    }

    /// <summary>
    /// Gets the timing information for this evaluation.
    /// Only meaningful after evaluation has occurred.
    /// </summary>
    public (DateTimeOffset Start, DateTimeOffset End) GetTiming()
    {
        if (_evaluator is null)
        {
            // Publish one immutable timestamp even when copies of the metadata are read concurrently.
            var timestamp = LazyInitializer.EnsureInitialized(ref _immediateTimestamp, static () => new ImmediateTimestamp())!.Value;
            return (timestamp, timestamp);
        }

        return (_startTime, _endTime);
    }
}
