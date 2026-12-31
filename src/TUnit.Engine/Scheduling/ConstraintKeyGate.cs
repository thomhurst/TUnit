using TUnit.Core;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Owns the <c>[NotInParallel("key")]</c> constraint keys for the whole test session.
/// </summary>
/// <remarks>
/// <para>
/// A keyed test is not only started by <see cref="ConstraintKeyScheduler"/>: a test that
/// depends on it runs it inline (<see cref="TestRunner"/> dependency recursion), and a dynamic
/// batch schedules its own keyed tests. All of them take their keys here, so two tests that
/// share a key never overlap whichever path started them.
/// </para>
/// <para>
/// A flow takes the keys of a test's whole dependency subtree at once, before it runs the
/// test, and the dependencies it then runs inline need no keys of their own. A flow that
/// holds keys therefore never waits for more, so two flows cannot each hold a key the other
/// waits for.
/// </para>
/// </remarks>
internal sealed class ConstraintKeyGate
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _lockedKeys = new(StringComparer.Ordinal);
    private readonly WaitingTestIndex _waiting = new();
    private readonly HashSetPool _hashSetPool = new();
    private readonly MaxParallelismLimiter _maxParallelismLimiter;
    private long _nextSequence;

    public ConstraintKeyGate(MaxParallelismLimiter maxParallelismLimiter)
    {
        _maxParallelismLimiter = maxParallelismLimiter;
    }

    /// <summary>
    /// The waiting tests, which <see cref="ConstraintReport"/> uses to tell key waits apart.
    /// </summary>
    public WaitingTestIndex Waiting => _waiting;

    private bool IsObserved => _maxParallelismLimiter.Activity.IsObserved || _maxParallelismLimiter.Report is not null;

    /// <summary>
    /// Takes every key of <paramref name="waiter"/> now and returns <c>true</c>, or queues it
    /// and returns <c>false</c>. A queued waiter's <see cref="WaitingTest.StartSignal"/> is
    /// completed once it holds its keys.
    /// </summary>
    /// <remarks>
    /// A key that a queued test wants is not taken, even when it is free: the queued test
    /// came first (the scheduler queues its tests in priority and <c>Order</c> order), and
    /// it may be waiting only for another key of its dependency subtree.
    /// </remarks>
    public bool TryTakeOrQueue(WaitingTest waiter)
    {
        lock (_lock)
        {
            var blocker = FirstUnavailableKey(waiter.ConstraintKeys);
            if (blocker is null)
            {
                TakeKeys(waiter.ConstraintKeys);
                return true;
            }

            if (IsObserved)
            {
                waiter.SetBlocker(blocker, _maxParallelismLimiter.Activity, _maxParallelismLimiter.Report, _waiting);
            }

            waiter.Sequence = _nextSequence++;
            _waiting.Add(waiter);
            return false;
        }
    }

    /// <summary>
    /// Waits until the flow holds every key in <paramref name="keys"/>.
    /// </summary>
    public async ValueTask TakeAsync(string testId, IReadOnlyList<string> keys, int priority, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var waiter = new WaitingTest
        {
            TestId = testId,
            ConstraintKeys = keys,
            StartSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
            Priority = priority
        };

        if (TryTakeOrQueue(waiter))
        {
            return;
        }

        using var registration = cancellationToken.Register(static state =>
        {
            var (gate, waiter, token) = ((ConstraintKeyGate, WaitingTest, CancellationToken))state!;
            if (gate.TryRemove(waiter))
            {
                waiter.StartSignal.TrySetCanceled(token);
            }
        }, (this, waiter, cancellationToken));

        await waiter.StartSignal.Task.ConfigureAwait(false);
    }

    // Removes a waiter that has not been given its keys. Returns false once it has them.
    // A later waiter may have queued only because this one wanted a free key, so the waiters
    // sharing its keys are checked again.
    private bool TryRemove(WaitingTest waiter)
    {
        List<WaitingTest>? toStart;
        lock (_lock)
        {
            if (!_waiting.Contains(waiter))
            {
                return false;
            }

            _waiting.Remove(waiter);
            if (IsObserved)
            {
                waiter.SetBlocker(null, _maxParallelismLimiter.Activity, _maxParallelismLimiter.Report, _waiting);
            }

            toStart = StartCandidates(waiter.ConstraintKeys);
        }

        Signal(toStart);
        return true;
    }

    /// <summary>
    /// Gives back <paramref name="keys"/> and starts the waiting tests that can now take all
    /// of theirs, in priority order. Returns the tests it started, or <c>null</c>.
    /// </summary>
    public List<WaitingTest>? Release(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0)
        {
            return null;
        }

        List<WaitingTest>? toStart;
        lock (_lock)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                _lockedKeys.Remove(keys[i]);
            }

            toStart = StartCandidates(keys);
        }

        Signal(toStart);
        return toStart;
    }

    // Outside the lock: the start signals run their continuations asynchronously anyway.
    private static void Signal(List<WaitingTest>? toStart)
    {
        if (toStart is null)
        {
            return;
        }

        foreach (var test in toStart)
        {
            test.StartSignal.TrySetResult(true);
        }
    }

    // Gives their keys to the waiting tests that want any of keys and can now take all of
    // theirs, in queue order, and removes them from the queue. Called under the lock.
    // A candidate does not take a free key that an earlier waiter wants, whether or not that
    // waiter is a candidate too: the same rule as TryTakeOrQueue, so a later test never
    // starts ahead of an earlier one that shares a key with it.
    private List<WaitingTest>? StartCandidates(IReadOnlyList<string> keys)
    {
        List<WaitingTest>? toStart = null;
        var candidates = _hashSetPool.Rent<WaitingTest>();
        try
        {
            // Only the earliest waiter for each released key can start. The full set is still
            // walked while the run is observed, so every waiter's reported blocker stays current.
            if (IsObserved)
            {
                _waiting.GetCandidatesForReleasedKeys(keys, candidates);
            }
            else
            {
                _waiting.GetEarliestCandidatesForReleasedKeys(keys, candidates);
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            var sortedCandidates = new List<WaitingTest>(candidates);
            sortedCandidates.Sort(static (a, b) => a.Sequence.CompareTo(b.Sequence));

            // The earliest waiter for each key, looked up once per pass. It stays right for
            // the pass: when that waiter starts, its keys are locked, and the locked check
            // comes first.
            Dictionary<string, WaitingTest?>? earliestWaiters = null;

            foreach (var candidate in sortedCandidates)
            {
                var blocker = FirstLockedKey(candidate.ConstraintKeys)
                    ?? FirstKeyWantedByEarlierWaiter(candidate, ref earliestWaiters);
                if (IsObserved)
                {
                    candidate.SetBlocker(blocker, _maxParallelismLimiter.Activity, _maxParallelismLimiter.Report, _waiting);
                }

                if (blocker is null)
                {
                    TakeKeys(candidate.ConstraintKeys);
                    _waiting.Remove(candidate);
                    (toStart ??= []).Add(candidate);
                }
            }
        }
        finally
        {
            _hashSetPool.Return(candidates);
        }

        return toStart;
    }

    private string? FirstKeyWantedByEarlierWaiter(WaitingTest candidate, ref Dictionary<string, WaitingTest?>? earliestWaiters)
    {
        var keys = candidate.ConstraintKeys;
        for (var i = 0; i < keys.Count; i++)
        {
            earliestWaiters ??= new Dictionary<string, WaitingTest?>(StringComparer.Ordinal);
            if (!earliestWaiters.TryGetValue(keys[i], out var earliest))
            {
                earliest = _waiting.EarliestWaiterFor(keys[i]);
                earliestWaiters[keys[i]] = earliest;
            }

            if (earliest is not null && !ReferenceEquals(earliest, candidate))
            {
                return keys[i];
            }
        }

        return null;
    }

    // A key that is held, or that a queued test wants.
    private string? FirstUnavailableKey(IReadOnlyList<string> keys)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (_lockedKeys.Contains(keys[i]) || _waiting.HasWaiterFor(keys[i]))
            {
                return keys[i];
            }
        }

        return null;
    }

    private string? FirstLockedKey(IReadOnlyList<string> keys)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (_lockedKeys.Contains(keys[i]))
            {
                return keys[i];
            }
        }

        return null;
    }

    private void TakeKeys(IReadOnlyList<string> keys)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            _lockedKeys.Add(keys[i]);
        }
    }

    /// <summary>
    /// The keys of <paramref name="test"/> and of every test it depends on, directly or not.
    /// Computed once per test, from the cached results of its dependencies.
    /// </summary>
    public static IReadOnlyList<string> GetSubtreeKeys(AbstractExecutableTest test)
        => GetSubtreeKeys(test, inProgress: null);

    private static IReadOnlyList<string> GetSubtreeKeys(AbstractExecutableTest test, HashSet<AbstractExecutableTest>? inProgress)
    {
        if (test.SubtreeConstraintKeys is { } cached)
        {
            return cached;
        }

        if (test.Dependencies.Length == 0)
        {
            return test.SubtreeConstraintKeys = test.ConstraintKeys;
        }

        // A dependency cycle fails its tests before they run; the guard only stops the walk.
        inProgress ??= [];
        if (!inProgress.Add(test))
        {
            return test.ConstraintKeys;
        }

        HashSet<string>? keys = null;
        AddAll(ref keys, test.ConstraintKeys);
        foreach (var dependency in test.Dependencies)
        {
            AddAll(ref keys, GetSubtreeKeys(dependency.Test, inProgress));
        }

        inProgress.Remove(test);

        // Sorted so every flow lists the same keys in the same order.
        var result = keys is null ? (IReadOnlyList<string>)[] : keys.OrderBy(static k => k, StringComparer.Ordinal).ToArray();
        return test.SubtreeConstraintKeys = result;
    }

    /// <summary>
    /// The keys of <paramref name="test"/> and of the dependencies that this flow may still
    /// run inline: a dependency for which <paramref name="isRegistered"/> returns <c>true</c>
    /// has been started by a flow that took its keys, so it and its own dependencies are
    /// skipped.
    /// </summary>
    public static IReadOnlyList<string> GetUnstartedSubtreeKeys(AbstractExecutableTest test, Func<AbstractExecutableTest, bool> isRegistered)
    {
        var subtreeKeys = GetSubtreeKeys(test);
        if (subtreeKeys.Count == 0 || test.Dependencies.Length == 0)
        {
            // No dependencies (the common case): the cached keys, without walking anything.
            return subtreeKeys;
        }

        HashSet<string>? keys = null;
        var visited = new HashSet<AbstractExecutableTest>();
        var pending = new Stack<AbstractExecutableTest>();
        pending.Push(test);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (!ReferenceEquals(current, test) && isRegistered(current))
            {
                continue;
            }

            // A dependency without keys below it adds nothing.
            if (GetSubtreeKeys(current).Count == 0)
            {
                continue;
            }

            AddAll(ref keys, current.ConstraintKeys);
            foreach (var dependency in current.Dependencies)
            {
                pending.Push(dependency.Test);
            }
        }

        return keys is null ? [] : keys.OrderBy(static k => k, StringComparer.Ordinal).ToArray();
    }

    private static void AddAll(ref HashSet<string>? set, IReadOnlyList<string> keys)
    {
        if (keys.Count == 0)
        {
            return;
        }

        set ??= new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Count; i++)
        {
            set.Add(keys[i]);
        }
    }
}

/// <summary>
/// Constraint keys that <see cref="TestRunner"/> took for a test it runs as a dependency.
/// Used by one flow at a time.
/// </summary>
internal sealed class ConstraintKeyLease(ConstraintKeyGate gate, IReadOnlyList<string> keys)
{
    private IReadOnlyList<string> _keys = keys;

    /// <summary>
    /// Gives back every key except those in <paramref name="keep"/>.
    /// </summary>
    public void KeepOnly(IReadOnlyList<string> keep)
    {
        List<string>? kept = null;
        List<string>? released = null;
        foreach (var key in _keys)
        {
            var isKept = false;
            for (var i = 0; i < keep.Count; i++)
            {
                if (string.Equals(keep[i], key, StringComparison.Ordinal))
                {
                    isKept = true;
                    break;
                }
            }

            if (isKept) (kept ??= []).Add(key);
            else (released ??= []).Add(key);
        }

        if (released is null)
        {
            return;
        }

        _keys = kept is null ? [] : kept;
        gate.Release(released);
    }

    /// <summary>
    /// Gives back the keys still held.
    /// </summary>
    public void Release()
    {
        var keys = _keys;
        _keys = [];
        gate.Release(keys);
    }
}
