using TUnit.Core;
using TUnit.Engine.Services;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Something a test holds while it runs, which can keep other tests from starting: a session
/// slot, a [ParallelLimiter] place, a [NotInParallel] key, the <see cref="SchedulingMode"/> or a
/// scope that is being opened. A test takes all of its resources at once, or none: the
/// <see cref="TestDispatcher"/> parks it on the first one that is not free, and moves that
/// resource's waiters back to the ready set when it is given back (see <see cref="WakeInto"/>).
/// </summary>
/// <remarks>Only the dispatcher loop uses resources.</remarks>
internal abstract class SchedulerResource
{
    private readonly List<SchedulerNode> _waiters = [];

    // Waiters of which at most one can take the resource (see TakesAlone), best ranked first.
    private SortedSet<SchedulerNode>? _aloneWaiters;

    /// <summary>
    /// Whether a test that cannot take the resource waits on it. A test that gets no session
    /// slot stays ready instead: every test needs one, so no later test can start either.
    /// </summary>
    public virtual bool ParksWaiters => true;

    /// <summary>
    /// Whether no test at all can take the resource now, asked when a test parks on it. A test
    /// woken ahead of the other waiters that parks on it again then leaves them parked: the
    /// test that took it wakes the next when it gives it back.
    /// </summary>
    public virtual bool IsTakenForAll => false;

    /// <summary>Whether tests wait on the resource.</summary>
    protected bool HasWaiters => _waiters.Count > 0 || _aloneWaiters is { Count: > 0 };

    /// <summary>The name of the wait in the --parallel-constraint-report, if it is reported.</summary>
    public virtual string? ReportName => null;

    /// <summary>Whether <paramref name="node"/> may take the resource now. Changes nothing.</summary>
    public abstract bool IsFreeFor(SchedulerNode node);

    /// <summary>
    /// Takes the resource for <paramref name="node"/>, after <see cref="IsFreeFor"/> said it
    /// may. Only a limit lowered meanwhile, or places that cancelled fixtures or other requests
    /// took meanwhile, can still make it fail.
    /// </summary>
    public virtual bool TryTake(SchedulerNode node) => true;

    /// <summary>Gives back a resource taken for a test that then did not start.</summary>
    public virtual void Untake(SchedulerNode node)
    {
    }

    /// <summary>Gives the resource back when the test completes; true when its waiters may now take it.</summary>
    public abstract bool Release(SchedulerNode node);

    public void AddWaiter(SchedulerNode node)
    {
        if (TakesAlone(node))
        {
            (_aloneWaiters ??= new SortedSet<SchedulerNode>(SchedulerNode.ReadyOrder)).Add(node);
        }
        else
        {
            _waiters.Add(node);
        }

        OnParked(node);
    }

    /// <summary>
    /// Moves the waiters to <paramref name="ready"/> and returns how many there were. Of those
    /// at most one of which can take the resource, only the best ranked: it is marked
    /// <see cref="SchedulerNode.WokenAhead"/>, and the others stay parked unless it does not
    /// start (the dispatcher then wakes them with <see cref="WakeAllInto"/>). A long queue of
    /// global [NotInParallel] tests, of tests sharing a key or of tests waiting for a
    /// [ParallelLimiter], is then not tried again, in full, each time one of them ends.
    /// </summary>
    public int WakeInto(SortedSet<SchedulerNode> ready)
    {
        var count = WakeWaitersInto(ready);
        if (_aloneWaiters is { Count: > 0 } alone)
        {
            var next = alone.Min!;
            alone.Remove(next);
            next.WokenAhead = this;
            Wake(next, ready);
            count++;
        }

        return count;
    }

    /// <summary>Moves every waiter to <paramref name="ready"/> and returns how many there were.</summary>
    public int WakeAllInto(SortedSet<SchedulerNode> ready)
    {
        var count = WakeWaitersInto(ready);
        if (_aloneWaiters is { Count: > 0 } alone)
        {
            foreach (var node in alone)
            {
                Wake(node, ready);
            }

            count += alone.Count;
            alone.Clear();
        }

        return count;
    }

    /// <summary>
    /// Whether at most one waiter like <paramref name="node"/> can take the resource once it is
    /// given back, so waking one at a time loses nothing.
    /// </summary>
    protected virtual bool TakesAlone(SchedulerNode node) => false;

    protected virtual void OnParked(SchedulerNode node)
    {
    }

    protected virtual void OnWaking(SchedulerNode node)
    {
    }

    private int WakeWaitersInto(SortedSet<SchedulerNode> ready)
    {
        foreach (var node in _waiters)
        {
            Wake(node, ready);
        }

        var count = _waiters.Count;
        _waiters.Clear();
        return count;
    }

    private void Wake(SchedulerNode node, SortedSet<SchedulerNode> ready)
    {
        OnWaking(node);
        node.State = NodeState.Ready;
        ready.Add(node);
    }
}

/// <summary>The session's slots (<see cref="MaxParallelismLimiter"/>): one per running test.</summary>
internal sealed class SessionSlots(MaxParallelismLimiter global) : SchedulerResource
{
    public override bool ParksWaiters => false;

    public override bool IsFreeFor(SchedulerNode node) => global.AvailableSlots > 0;

    public override bool TryTake(SchedulerNode node) => global.TryTake();

    public override void Untake(SchedulerNode node) => global.ReleaseUnused();

    public override bool Release(SchedulerNode node)
    {
        global.Release();
        return false;
    }
}

/// <summary>
/// A [ParallelLimiter]: its places, less those that cancelled fixtures still occupy and, while
/// they occupy some, those that tests of other requests in the process hold (see
/// <see cref="DispatchedFixtureCleanup"/>). When the fixtures occupy every place, a test runs
/// only to report a skip, rather than wait for a fixture that may never finish.
/// </summary>
internal sealed class LimiterResource(ParallelLimitLock limiter) : SchedulerResource
{
    private const string OccupiedSkipReason = "Cancelled fixtures still occupy every slot of this parallel limiter.";

    public override string ReportName => ConstraintReport.LimiterName(limiter);

    // Whether a place is free does not depend on the test that asks. Places that free other
    // than by a test leaving come with the dispatcher's Kick signal.
    public override bool IsTakenForAll => true;

    public override bool IsFreeFor(SchedulerNode node)
        => !limiter.IsFull && DispatchedFixtureCleanup.TryEnterLimiter(limiter, enter: false, out _);

    // Decides again, at once: the limit or the fixtures may have changed since IsFreeFor.
    public override bool TryTake(SchedulerNode node)
    {
        if (!limiter.TryEnter())
        {
            return false;
        }

        if (!DispatchedFixtureCleanup.TryEnterLimiter(limiter, enter: true, out var onlySkip))
        {
            limiter.ReleaseUnused();
            return false;
        }

        if (onlySkip && string.IsNullOrEmpty(node.Test.Context.SkipReason))
        {
            node.Test.Context.SkipReason = OccupiedSkipReason;
        }

        return true;
    }

    public override void Untake(SchedulerNode node)
    {
        // The test did not start after all: take back only a skip reason this place gave it.
        if (ReferenceEquals(node.Test.Context.SkipReason, OccupiedSkipReason))
        {
            node.Test.Context.SkipReason = null;
        }

        DispatchedFixtureCleanup.ExitLimiter(limiter);
        limiter.ReleaseUnused();
    }

    // An adaptive limiter counts failures: a raise of its limit that is followed by failing
    // tests is put back.
    public override bool Release(SchedulerNode node)
    {
        DispatchedFixtureCleanup.ExitLimiter(limiter);
        limiter.Exit(testFailed: node.LimiterFailed, isContentionFailure: node.LimiterContention);
        return true;
    }

    // Counted as held back by the limiter, which is how adaptive parallelism knows that this
    // limit holds tests back.
    protected override void OnParked(SchedulerNode node) => limiter.AddBacklog(1);

    protected override void OnWaking(SchedulerNode node) => limiter.AddBacklog(-1);

    // A place our test gives back goes to one test. A raised limit, or a cancelled fixture or
    // another request's test that leaves, can free several: the dispatcher's Kick signal then
    // wakes every waiter.
    protected override bool TakesAlone(SchedulerNode node) => true;
}

/// <summary>A [NotInParallel] key: one test at a time.</summary>
/// <remarks>
/// A test with several keys that waits for one of them claims the others: a test ranked after
/// it cannot take them meanwhile, or it could be overtaken again and again (#7088 order).
/// Waiters look again in rank order when the key is given back, and claim again if they park
/// again on a key. A claimant that parks on something else leaves its other keys unclaimed: the
/// dispatcher then wakes their waiters, as nothing else would. A claim does not hold back a test
/// added by a running test: the claimant may wait for that running test, which may wait for the
/// test it added.
/// </remarks>
internal sealed class KeyResource(string key, ParallelismActivity activity) : SchedulerResource
{
    private SchedulerNode? _holder;
    private SchedulerNode? _claimant;

    public override string ReportName => ConstraintReport.KeyName(key);

    // A claim holds back only some tests.
    public override bool IsTakenForAll => _holder is not null;

    /// <summary>
    /// Whether tests wait for the key although no test holds or claims it: a claim dropped when
    /// its test woke, and not made again when it parked on something else.
    /// </summary>
    public bool IsUnclaimedWithWaiters => _holder is null && _claimant is null && HasWaiters;

    public override bool IsFreeFor(SchedulerNode node)
        => _holder is null && (_claimant is null || !_claimant.StartsBefore(node) || node.AddedByRunningTest);

    public override bool TryTake(SchedulerNode node)
    {
        _holder = node;
        return true;
    }

    public override bool Release(SchedulerNode node)
    {
        _holder = null;
        return true;
    }

    protected override void OnParked(SchedulerNode node)
    {
        if (node.WaitingForKey is null && activity.IsObserved)
        {
            node.WaitingForKey = key;
            node.KeyWaitStartedAt = activity.BeginKeyWait();
        }

        if (node.Keys.Count <= 1)
        {
            return;
        }

        foreach (var resource in node.Resources)
        {
            if (resource is KeyResource other && (other._claimant is null || node.StartsBefore(other._claimant)))
            {
                other._claimant = node;
            }
        }
    }

    protected override void OnWaking(SchedulerNode node)
    {
        if (node.Keys.Count <= 1)
        {
            return;
        }

        foreach (var resource in node.Resources)
        {
            if (resource is KeyResource other && ReferenceEquals(other._claimant, node))
            {
                other._claimant = null;
            }
        }
    }

    // One test holds a key at a time.
    protected override bool TakesAlone(SchedulerNode node) => true;
}

/// <summary>
/// A scope that tests share and its first test opens: a shared fixture, or a class or assembly
/// with Before hooks. Other tests of the scope wait for the opening without holding a slot,
/// instead of starting beside it and waiting in the test.
/// </summary>
/// <remarks>
/// A keyed or global [NotInParallel] test does not wait here: its keys and its place in the
/// exclusive order would go to a test declared after it. It takes them and waits for the
/// opening while it runs.
/// </remarks>
internal sealed class ScopeResource(object scope, IScopeOpenings openings, Action<ScopeResource> openingEnded, CancellationToken runEnded) : SchedulerResource
{
    private SchedulerNode? _opener;
    private bool _watching;

    public override bool IsFreeFor(SchedulerNode node)
    {
        if (node.Keys.Count > 0 || node.Mode == SchedulingMode.Exclusive)
        {
            return true;
        }

        if (openings.Opening(scope) is { } opening)
        {
            return opening.IsCompleted;
        }

        return _opener is null || ReferenceEquals(_opener, node) || node.MayBorrowFrom(_opener);
    }

    /// <summary>The first test to start opens the scope: tests that share it wait for that.</summary>
    public override bool TryTake(SchedulerNode node)
    {
        if (_opener is null && openings.Opening(scope) is null)
        {
            _opener = node;
        }

        return true;
    }

    /// <summary>
    /// Opened, failed, still running detached, or never started: the waiters look again, and
    /// wait for the opening itself if it still runs.
    /// </summary>
    public override bool Release(SchedulerNode node)
    {
        if (!ReferenceEquals(_opener, node))
        {
            return false;
        }

        _opener = null;
        return true;
    }

    public void OpeningEnded() => _watching = false;

    // The first waiter asks to hear when the opening ends, for as long as the run lasts: an
    // opening that never ends must not keep the dispatcher alive.
    protected override void OnParked(SchedulerNode node)
    {
        if (_watching)
        {
            return;
        }

        _watching = true;
        _ = openings.WhenOpeningEnds(scope).ContinueWith(
            static (_, state) =>
            {
                var (resource, openingEnded) = ((ScopeResource, Action<ScopeResource>)) state!;
                openingEnded(resource);
            },
            (this, openingEnded),
            runEnded,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}

/// <summary>
/// Which tests may run beside each other (see <see cref="SchedulerNode.CanRunBeside"/>), and the
/// phase order within a planning batch: a test may take a mode nobody holds only when no test
/// of an earlier phase of its batch is ready or parked. Tests still waiting for their
/// dependencies do not count, so a dependency across phases cannot deadlock.
/// </summary>
internal sealed class ModeResource(ParallelismActivity activity) : SchedulerResource
{
    private const int PhaseCount = 3;

    // The running tests of each mode (see SchedulerNode.ModeKey).
    private readonly Dictionary<string, HashSet<SchedulerNode>> _holders = new(StringComparer.Ordinal);

    // The set of the last mode whose holders all left, for the next mode that gets holders:
    // tests that run one at a time ([NotInParallel]) would otherwise each make a new set.
    private HashSet<SchedulerNode>? _emptyHolders;

    // Per planning batch: ready or parked nodes in each phase. A later batch does not wait for
    // an earlier one's phases, which can depend on the test that added it (#8095).
    private readonly Dictionary<int, int[]> _activeByPhase = [];

    public override bool IsFreeFor(SchedulerNode node)
    {
        var joinsHeldMode = false;
        foreach (var pair in _holders)
        {
            if (node.MayBorrowFrom(pair.Value))
            {
                continue;
            }

            foreach (var holder in pair.Value)
            {
                // They all share its mode, group and batch.
                if (!node.CanRunBeside(holder))
                {
                    return false;
                }

                break;
            }

            joinsHeldMode |= string.Equals(pair.Key, node.ModeKey, StringComparison.Ordinal);
        }

        return joinsHeldMode || !EarlierPhaseActive(node);
    }

    public override bool TryTake(SchedulerNode node)
    {
        if (!_holders.TryGetValue(node.ModeKey, out var holders))
        {
            holders = _emptyHolders ?? [];
            _emptyHolders = null;
            _holders.Add(node.ModeKey, holders);
        }

        holders.Add(node);
        if (node.Mode == SchedulingMode.Exclusive)
        {
            activity.EnterSequentialPhase();
        }

        return true;
    }

    public override bool Release(SchedulerNode node)
    {
        var holders = _holders[node.ModeKey];
        holders.Remove(node);
        if (holders.Count == 0)
        {
            _holders.Remove(node.ModeKey);
            _emptyHolders = holders;
        }

        if (node.Mode == SchedulingMode.Exclusive)
        {
            activity.ExitSequentialPhase();
        }

        // Left with only tests waiting for tests they added, they lend the mode to those.
        return holders.Count == 0 || SchedulerNode.AllWaitForAddedTests(holders);
    }

    public void Readied(SchedulerNode node) => ActivePhases(node.Batch)[node.Phase]++;

    // A global [NotInParallel] test runs alone.
    protected override bool TakesAlone(SchedulerNode node) => node.Mode == SchedulingMode.Exclusive;

    /// <summary>Whether the node was the last of its phase: a later phase may then take a mode nobody holds.</summary>
    public bool Started(SchedulerNode node) => --ActivePhases(node.Batch)[node.Phase] == 0;

    private int[] ActivePhases(int batch)
    {
        if (!_activeByPhase.TryGetValue(batch, out var active))
        {
            active = new int[PhaseCount];
            _activeByPhase[batch] = active;
        }

        return active;
    }

    private bool EarlierPhaseActive(SchedulerNode node)
    {
        var active = ActivePhases(node.Batch);
        for (var i = 0; i < node.Phase; i++)
        {
            if (active[i] > 0)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// The resources of one run, made as its tests first ask for them. Only the dispatcher loop
/// uses them.
/// </summary>
internal sealed class RunResources(
    MaxParallelismLimiter global,
    IScopeOpenings openings,
    Action limitChanged,
    Action<ScopeResource> openingEnded,
    CancellationToken runEnded)
{
    private readonly SessionSlots _slots = new(global);
    private readonly Dictionary<string, KeyResource> _keys = new(StringComparer.Ordinal);
    private readonly Dictionary<ParallelLimitLock, LimiterResource> _limiters = [];
    private readonly Dictionary<object, ScopeResource> _scopes = new(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance);

    public ModeResource Mode { get; } = new(global.Activity);

    public IEnumerable<LimiterResource> Limiters => _limiters.Values;

    public IEnumerable<SchedulerResource> All()
    {
        foreach (var limiter in _limiters.Values)
        {
            yield return limiter;
        }

        foreach (var key in _keys.Values)
        {
            yield return key;
        }

        yield return Mode;
        foreach (var scope in _scopes.Values)
        {
            yield return scope;
        }
    }

    /// <summary>
    /// What the node takes, in the order it asks for them. A test that only reports a skip takes
    /// its keys and mode, because its teardown can run After(Class/Assembly) hooks and dispose
    /// fixtures, but no slot, limiter place or scope.
    /// </summary>
    public SchedulerResource[] For(SchedulerNode node)
    {
        // Sized exactly, as every node of the run gets one.
        var count = node.Keys.Count + 1;
        if (!node.OnlyReportsSkip)
        {
            count += node.Scopes.Count + (node.Limiter is null ? 1 : 2);
        }

        // By index: a foreach over the lists' interface would allocate an enumerator per test.
        var resources = new SchedulerResource[count];
        var next = 0;
        if (!node.OnlyReportsSkip)
        {
            for (var i = 0; i < node.Scopes.Count; i++)
            {
                var scope = node.Scopes[i];
                if (!_scopes.TryGetValue(scope, out var resource))
                {
                    _scopes.Add(scope, resource = new ScopeResource(scope, openings, openingEnded, runEnded));
                }

                resources[next++] = resource;
            }
        }

        for (var i = 0; i < node.Keys.Count; i++)
        {
            var key = node.Keys[i];
            if (!_keys.TryGetValue(key, out var resource))
            {
                _keys.Add(key, resource = new KeyResource(key, global.Activity));
            }

            resources[next++] = resource;
        }

        resources[next++] = Mode;
        if (!node.OnlyReportsSkip)
        {
            // The limiter before the slot: a test whose limiter is full waits for the limiter,
            // and is counted there, even when the session slots are full too. Counted as
            // waiting for a slot, it would let adaptive parallelism raise a limit that starts
            // no test.
            if (node.Limiter is { } limiter)
            {
                if (!_limiters.TryGetValue(limiter, out var resource))
                {
                    _limiters.Add(limiter, resource = new LimiterResource(limiter));
                    limiter.LimitChanged += limitChanged;
                }

                resources[next++] = resource;
            }

            resources[next++] = _slots;
        }

        return resources;
    }

    public void StopListening()
    {
        foreach (var limiter in _limiters.Keys)
        {
            limiter.LimitChanged -= limitChanged;
        }
    }
}
