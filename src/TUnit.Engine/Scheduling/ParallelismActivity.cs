using System.Collections.Concurrent;
using System.Diagnostics;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// What the scheduler is doing that no parallel limit can change: tests that must run one at
/// a time. Adaptive parallelism reads it to say what held a run back, because a limit that
/// tests are not waiting for is not worth changing (#7915).
/// </summary>
/// <remarks>
/// Nothing is recorded until <see cref="IsObserved"/> is set, which adaptive parallelism does
/// when it starts, so a run without it pays for one read of a field.
/// </remarks>
internal sealed class ParallelismActivity
{
    private volatile bool _isObserved;
    private int _sequentialPhase;
    private int _waitingForKeys;

    // Total time tests have waited for each [NotInParallel] key, in Stopwatch ticks.
    private ConcurrentDictionary<string, long>? _keyWaitTicks;

    /// <summary>
    /// Whether anything reads this, so the scheduler should record.
    /// </summary>
    public bool IsObserved
    {
        get => _isObserved;
        set => _isObserved = value;
    }

    /// <summary>
    /// Whether the tests marked [NotInParallel] without a key are running, one at a time.
    /// </summary>
    public bool InSequentialPhase => Volatile.Read(ref _sequentialPhase) > 0;

    /// <summary>
    /// The number of tests waiting for a [NotInParallel] key that another test holds.
    /// </summary>
    public int WaitingForKeys => Volatile.Read(ref _waitingForKeys);

    public void EnterSequentialPhase() => Interlocked.Increment(ref _sequentialPhase);

    public void ExitSequentialPhase() => Interlocked.Decrement(ref _sequentialPhase);

    public long BeginKeyWait()
    {
        Interlocked.Increment(ref _waitingForKeys);
        return Stopwatch.GetTimestamp();
    }

    public void EndKeyWait(long startedAt, string key)
    {
        Interlocked.Decrement(ref _waitingForKeys);
        var waited = Stopwatch.GetTimestamp() - startedAt;
        var totals = _keyWaitTicks
            ?? Interlocked.CompareExchange(ref _keyWaitTicks, new ConcurrentDictionary<string, long>(), null)
            ?? _keyWaitTicks!;
#if NET
        totals.AddOrUpdate(key, static (_, wait) => wait, static (_, total, wait) => total + wait, waited);
#else
        totals.AddOrUpdate(key, waited, (_, total) => total + waited);
#endif
    }

    /// <summary>
    /// How many [NotInParallel] keys tests waited for.
    /// </summary>
    public int KeysWaitedFor => _keyWaitTicks?.Count ?? 0;

    /// <summary>
    /// The [NotInParallel] key that tests waited for the longest in total, or <c>null</c>
    /// when none waited.
    /// </summary>
    public (string Key, TimeSpan Waited)? MostWaitedKey
    {
        get
        {
            if (_keyWaitTicks is not { } totals)
            {
                return null;
            }

            (string Key, long Ticks)? most = null;

            foreach (var entry in totals)
            {
                if (most is null || entry.Value > most.Value.Ticks)
                {
                    most = (entry.Key, entry.Value);
                }
            }

            return most is { } found
                ? (found.Key, TimeSpan.FromSeconds((double) found.Ticks / Stopwatch.Frequency))
                : null;
        }
    }
}
