using System.Diagnostics;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Represents a test that is waiting for its constraint keys to become available.
/// </summary>
internal sealed class WaitingTest
{
    public required string TestId { get; init; }
    public required IReadOnlyList<string> ConstraintKeys { get; init; }
    public required TaskCompletionSource<bool> StartSignal { get; init; }
    public required int Priority { get; init; }

    /// <summary>
    /// When the test queued: a lower number queued earlier. Set by the gate.
    /// </summary>
    public long Sequence { get; set; }

    /// <summary>
    /// Distinguishes two instances that somehow share a <see cref="Sequence"/>, so that the
    /// order WaitingTestIndex keys its per-key sets by is total and no waiter is ever dropped.
    /// Assigned by <see cref="WaitingTestIndex.Add"/>, under the gate's lock, so a test that
    /// takes its keys straight away and never queues pays nothing for it.
    /// </summary>
    public long IndexOrder { get; set; }

    private string? _blocker;
    private long _started;
    private IDisposable? _reportedWait;

    // One held key owns each interval. A multi-key test can switch blockers when
    // keys are released, without charging one wait to every key it requested.
    public void SetBlocker(string? key, ParallelismActivity activity, ConstraintReport? report, WaitingTestIndex batch)
    {
        if (_blocker == key) return;
        if (_blocker is not null)
        {
            if (_started != 0) activity.EndKeyWait(_started, _blocker);
            _reportedWait?.Dispose();
        }
        _blocker = key;
        if (key is not null)
        {
            _started = activity.IsObserved ? activity.BeginKeyWait() : 0;
            _reportedWait = report?.Wait(ConstraintReport.KeyName(key), TestId, batch);
        }
    }
}

/// <summary>
/// Index structure that maps constraint keys to waiting tests, enabling O(k) lookup
/// when keys are released instead of scanning the entire queue.
/// All operations must be performed under the caller's lock.
/// </summary>
internal sealed class WaitingTestIndex
{
    // Orders a key's waiters by when they queued. ConstraintKeyGate assigns Sequence from a
    // counter under its lock before it adds the waiter, so no two waiters in the index share one.
    // IndexOrder only breaks a tie that should not arise: a comparer that called two waiters
    // equal would drop one from its key's set, and the dropped one would wait for a start that
    // never comes.
    private sealed class BySequence : IComparer<WaitingTest>
    {
        public static readonly BySequence Instance = new();

        public int Compare(WaitingTest? x, WaitingTest? y)
        {
            var bySequence = x!.Sequence.CompareTo(y!.Sequence);

            return bySequence != 0 ? bySequence : x.IndexOrder.CompareTo(y.IndexOrder);
        }
    }

    // Maps each constraint key to the tests waiting on that key, earliest first
    private readonly Dictionary<string, SortedSet<WaitingTest>> _keyToTests = new();

    // Master set of all waiting tests (for fast membership checks and count)
    private readonly HashSet<WaitingTest> _allTests = new();

    // Only ever read under the caller's lock, as every operation on this index is.
    private long _nextIndexOrder;

    /// <summary>
    /// Gets the number of waiting tests currently in the index.
    /// </summary>
    public int Count => _allTests.Count;

    /// <summary>
    /// Whether the test is still waiting.
    /// </summary>
    public bool Contains(WaitingTest waitingTest) => _allTests.Contains(waitingTest);

    /// <summary>
    /// Whether any waiting test wants <paramref name="key"/>.
    /// </summary>
    public bool HasWaiterFor(string key) => _keyToTests.ContainsKey(key);

    /// <summary>
    /// The waiting test that queued first among those that want <paramref name="key"/>,
    /// or <c>null</c>.
    /// </summary>
    public WaitingTest? EarliestWaiterFor(string key)
        => _keyToTests.TryGetValue(key, out var tests) ? tests.Min : null;

    /// <summary>
    /// Adds a waiting test to all key indexes.
    /// </summary>
    public void Add(WaitingTest waitingTest)
    {
        _allTests.Add(waitingTest);
        waitingTest.IndexOrder = ++_nextIndexOrder;

        var keys = waitingTest.ConstraintKeys;
        var keyCount = keys.Count;
        for (var i = 0; i < keyCount; i++)
        {
            var key = keys[i];
            if (!_keyToTests.TryGetValue(key, out var tests))
            {
                tests = new SortedSet<WaitingTest>(BySequence.Instance);
                _keyToTests[key] = tests;
            }

            var added = tests.Add(waitingTest);
            // The order is total, so this can only fire if the same waiter is added twice, or
            // names one key twice — not for two distinct waiters compared equal.
            Debug.Assert(added, "This waiting test is already in the queue for this key.");
        }
    }

    /// <summary>
    /// Removes a waiting test from all key indexes.
    /// </summary>
    public void Remove(WaitingTest waitingTest)
    {
        if (!_allTests.Remove(waitingTest))
        {
            return;
        }

        var keys = waitingTest.ConstraintKeys;
        var keyCount = keys.Count;
        for (var i = 0; i < keyCount; i++)
        {
            var key = keys[i];
            if (_keyToTests.TryGetValue(key, out var tests))
            {
                tests.Remove(waitingTest);
                if (tests.Count == 0)
                {
                    _keyToTests.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// Populates the supplied set with a deduplicated collection of waiting tests
    /// that are associated with any of the released keys. These are candidates that
    /// might be unblocked (but still need to be checked against locked keys).
    /// The caller owns the lifetime of <paramref name="candidates"/> (typically rented
    /// from a pool) so this method avoids allocating a fresh set per key release.
    /// </summary>
    public void GetCandidatesForReleasedKeys(IReadOnlyList<string> releasedKeys, HashSet<WaitingTest> candidates)
    {
        var keyCount = releasedKeys.Count;
        for (var i = 0; i < keyCount; i++)
        {
            if (_keyToTests.TryGetValue(releasedKeys[i], out var tests))
            {
                // HashSet.UnionWith handles deduplication
                candidates.UnionWith(tests);
            }
        }
    }

    /// <summary>
    /// Populates the supplied set with the only waiting tests that releasing
    /// <paramref name="releasedKeys"/> can start: the earliest waiter for each released key.
    /// </summary>
    /// <remarks>
    /// This rests on the admission rule in ConstraintKeyGate.StartCandidates: a waiting test may
    /// start only if it is the earliest waiter for every key it wants. A later waiter for a
    /// released key is therefore rejected, because the earliest waiter for that key wants it too;
    /// and a waiter that is earliest for none of the released keys is rejected on a key it is not
    /// earliest for, which this release did not change. So the tests left out are exactly the
    /// ones that rule would have rejected, and a release costs a pass over the keys rather than a
    /// pass over all their waiters. Changing that rule means changing this.
    /// </remarks>
    public void GetEarliestCandidatesForReleasedKeys(IReadOnlyList<string> releasedKeys, HashSet<WaitingTest> candidates)
    {
        var keyCount = releasedKeys.Count;
        for (var i = 0; i < keyCount; i++)
        {
            if (_keyToTests.TryGetValue(releasedKeys[i], out var tests) && tests.Min is { } earliest)
            {
                candidates.Add(earliest);
            }
        }
    }
}
