namespace TUnit.Assertions.Core;

/// <summary>
/// Represents the evaluation context for an assertion chain.
/// Handles lazy evaluation, caching, and exception capture.
/// Shared by all assertions in a chain - evaluates once, caches result.
/// </summary>
/// <typeparam name="TValue">The type of value being evaluated</typeparam>
public sealed class EvaluationContext<TValue>
{
    private readonly Func<Task<(TValue?, Exception?)>>? _evaluator;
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
    /// </summary>
    /// <returns>The freshly evaluated value and any exception that occurred</returns>
    public async Task<(TValue? Value, Exception? Exception)> ReevaluateAsync()
    {
        if (_evaluator == null)
        {
            return (_value, _exception);
        }

        var startTime = DateTimeOffset.Now;
        var (value, exception) = await _evaluator();
        var endTime = DateTimeOffset.Now;

        _value = value;
        _exception = exception;
        _startTime = startTime;
        _endTime = endTime;
        _evaluated = true;

        return (value, exception);
    }

    /// <summary>
    /// Creates a derived context by mapping the value to a different type.
    /// Used for type transformations like IsTypeOf&lt;T&gt;().
    /// The mapping function is only called if evaluation succeeds (no exception).
    /// </summary>
    public EvaluationContext<TNew> Map<TNew>(Func<TValue?, TNew?> mapper)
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
        });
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
        });
    }

    public EvaluationContext<TException> MapException<TException>() where TException : Exception
    {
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
