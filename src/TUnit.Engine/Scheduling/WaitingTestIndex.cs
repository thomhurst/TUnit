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
    // Maps each constraint key to the set of tests waiting on that key
    private readonly Dictionary<string, HashSet<WaitingTest>> _keyToTests = new();

    // Master set of all waiting tests (for fast membership checks and count)
    private readonly HashSet<WaitingTest> _allTests = new();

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
    {
        if (!_keyToTests.TryGetValue(key, out var tests))
        {
            return null;
        }

        WaitingTest? earliest = null;
        foreach (var test in tests)
        {
            if (earliest is null || test.Sequence < earliest.Sequence)
            {
                earliest = test;
            }
        }

        return earliest;
    }

    /// <summary>
    /// Adds a waiting test to all key indexes.
    /// </summary>
    public void Add(WaitingTest waitingTest)
    {
        _allTests.Add(waitingTest);

        var keys = waitingTest.ConstraintKeys;
        var keyCount = keys.Count;
        for (var i = 0; i < keyCount; i++)
        {
            var key = keys[i];
            if (!_keyToTests.TryGetValue(key, out var tests))
            {
                tests = new HashSet<WaitingTest>();
                _keyToTests[key] = tests;
            }
            tests.Add(waitingTest);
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
}
