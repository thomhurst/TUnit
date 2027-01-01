using TUnit.Core;
using TUnit.Engine.Services;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Something a test holds while it runs, which can keep other tests from starting: a session
/// slot, a [ParallelLimiter] place, a [NotInParallel] key, the <see cref="SchedulingMode"/> or a
/// scope that is being opened. A test takes all of its resources at once, or none: the
/// <see cref="TestDispatcher"/> parks it on the first one that is not free, and moves that
/// resource's waiters back to the ready set when it is given back.
/// </summary>
/// <remarks>Only the dispatcher loop uses resources.</remarks>
internal abstract class SchedulerResource
{
    private readonly List<SchedulerNode> _waiters = [];

    public IReadOnlyList<SchedulerNode> Waiters => _waiters;

    /// <summary>
    /// Whether a test that cannot take the resource waits on it. A test that gets no session
    /// slot stays ready instead: every test needs one, so no later test can start either.
    /// </summary>
    public virtual bool ParksWaiters => true;

    /// <summary>The name of the wait in the --parallel-constraint-report, if it is reported.</summary>
    public virtual string? ReportName => null;

    /// <summary>Whether <paramref name="node"/> may take the resource now. Changes nothing.</summary>
    public abstract bool IsFreeFor(SchedulerNode node);

    /// <summary>
    /// Takes the resource for <paramref name="node"/>, after <see cref="IsFreeFor"/> said it
    /// may. Only a limit lowered meanwhile can still make it fail.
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
        _waiters.Add(node);
        OnParked(node);
    }

    /// <summary>Moves the waiters to <paramref name="ready"/> and returns how many there were.</summary>
    public int WakeInto(SortedSet<SchedulerNode> ready)
    {
        if (_waiters.Count == 0)
        {
            return 0;
        }

        OnWaking(_waiters);
        foreach (var node in _waiters)
        {
            node.State = NodeState.Ready;
            ready.Add(node);
        }

        var count = _waiters.Count;
        _waiters.Clear();
        return count;
    }

    protected virtual void OnParked(SchedulerNode node)
    {
    }

    protected virtual void OnWaking(List<SchedulerNode> waiters)
    {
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
/// A [ParallelLimiter]: its places, less those that cancelled fixtures still occupy (see
/// <see cref="DispatchedFixtureCleanup"/>).
/// </summary>
internal sealed class LimiterResource(ParallelLimitLock limiter, Action kick) : SchedulerResource
{
    private bool _awaitingCapacityChange;

    public ParallelLimitLock Limiter => limiter;

    public override string ReportName => ConstraintReport.LimiterName(limiter);

    public override bool IsFreeFor(SchedulerNode node) => !limiter.IsFull;

    public override bool TryTake(SchedulerNode node)
    {
        if (!limiter.TryEnter())
        {
            return false;
        }

        switch (DispatchedFixtureCleanup.TryEnterLimiter(limiter, out var capacityChanged))
        {
            case DispatchedFixtureCleanup.LimiterAdmission.Entered:
                node.HoldsDetachedLimiterPlace = true;
                return true;
            case DispatchedFixtureCleanup.LimiterAdmission.Never:
                node.Test.Context.SkipReason ??= "Cancelled fixtures still occupy every slot of this parallel limiter.";
                return true;
            default:
                limiter.ReleaseUnused();
                if (!_awaitingCapacityChange)
                {
                    _awaitingCapacityChange = true;
                    _ = capacityChanged!.ContinueWith(
                        static (_, state) => ((Action) state!)(),
                        kick,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }

                return false;
        }
    }

    public override void Untake(SchedulerNode node)
    {
        ExitDetachedPlace(node);
        limiter.ReleaseUnused();
    }

    public override bool Release(SchedulerNode node)
    {
        try
        {
            ExitDetachedPlace(node);
        }
        finally
        {
            // An adaptive limiter counts failures: a raise of its limit that is followed by
            // failing tests is put back.
            limiter.Exit(testFailed: node.LimiterFailed, isContentionFailure: node.LimiterContention);
        }

        return true;
    }

    public void CapacityMayHaveChanged() => _awaitingCapacityChange = false;

    // Counted as held back by the limiter, which is how adaptive parallelism knows that this
    // limit holds tests back.
    protected override void OnParked(SchedulerNode node) => limiter.AddBacklog(1);

    protected override void OnWaking(List<SchedulerNode> waiters) => limiter.AddBacklog(-waiters.Count);

    private void ExitDetachedPlace(SchedulerNode node)
    {
        if (node.HoldsDetachedLimiterPlace)
        {
            node.HoldsDetachedLimiterPlace = false;
            DispatchedFixtureCleanup.ExitLimiter(limiter);
        }
    }
}

/// <summary>A [NotInParallel] key: one test at a time.</summary>
/// <remarks>
/// A test with several keys that waits for one of them claims the others: a test ranked after
/// it cannot take them meanwhile, or it could be overtaken again and again (#7088 order).
/// Waiters look again in rank order when the key is given back, and claim again if they park
/// again.
/// </remarks>
internal sealed class KeyResource(string key, ParallelismActivity activity) : SchedulerResource
{
    private SchedulerNode? _holder;
    private SchedulerNode? _claimant;

    public override string ReportName => ConstraintReport.KeyName(key);

    public override bool IsFreeFor(SchedulerNode node)
        => _holder is null && (_claimant is null || !_claimant.StartsBefore(node));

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

    protected override void OnWaking(List<SchedulerNode> waiters)
    {
        foreach (var waiter in waiters)
        {
            if (waiter.Keys.Count <= 1)
            {
                continue;
            }

            foreach (var resource in waiter.Resources)
            {
                if (resource is KeyResource other && ReferenceEquals(other._claimant, waiter))
                {
                    other._claimant = null;
                }
            }
        }
    }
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
internal sealed class ScopeResource(object scope, IScopeOpenings openings, Action<ScopeResource> openingEnded) : SchedulerResource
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

        return _opener is null || ReferenceEquals(_opener, node) || node.WasAddedBy(_opener);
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

    // The first waiter asks to hear when the opening ends.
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
            CancellationToken.None,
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
/// <remarks>
/// The running test that added a dynamic test does not count against it: that test can be
/// waiting for it, and keeping it out would then block both for good (#8223).
/// </remarks>
internal sealed class ModeResource(ParallelismActivity activity) : SchedulerResource
{
    private const int PhaseCount = 3;

    // The running tests of each mode (see SchedulerNode.ModeKey): one of them and how many.
    private readonly Dictionary<string, Holding> _holders = new(StringComparer.Ordinal);

    // Per planning batch: ready or parked nodes in each phase. A later batch does not wait for
    // an earlier one's phases, which can depend on the test that added it (#8095).
    private readonly Dictionary<int, int[]> _activeByPhase = [];

    public override bool IsFreeFor(SchedulerNode node)
    {
        var modeKey = node.ModeKey;
        var adderModeKey = node.Adder is { State: NodeState.Running } adder ? adder.ModeKey : null;
        var joinsHeldMode = false;
        foreach (var pair in _holders)
        {
            // The adder's mode, held only by tests waiting for tests they added: the dynamic test
            // runs beside them, or they could wait for each other's dynamic tests forever.
            if (pair.Value.Adders == pair.Value.Count && string.Equals(pair.Key, adderModeKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (!node.CanRunBeside(pair.Value.Holder))
            {
                return false;
            }

            joinsHeldMode |= string.Equals(pair.Key, modeKey, StringComparison.Ordinal);
        }

        return joinsHeldMode || !EarlierPhaseActive(node);
    }

    public override bool TryTake(SchedulerNode node)
    {
        if (_holders.TryGetValue(node.ModeKey, out var holding))
        {
            holding.Count++;
        }
        else
        {
            _holders[node.ModeKey] = holding = new Holding(node);
        }

        if (node.PendingAddedTests > 0)
        {
            holding.Adders++;
        }

        if (node.Mode == SchedulingMode.Exclusive)
        {
            activity.EnterSequentialPhase();
        }

        return true;
    }

    public override bool Release(SchedulerNode node)
    {
        var holding = _holders[node.ModeKey];
        var holders = --holding.Count;
        if (node.PendingAddedTests > 0)
        {
            holding.Adders--;
        }

        if (holders == 0)
        {
            _holders.Remove(node.ModeKey);
        }

        if (node.Mode == SchedulingMode.Exclusive)
        {
            activity.ExitSequentialPhase();
        }

        // Left with only adders of dynamic tests, they no longer hold those tests back.
        return holders == 0 || holding.Adders == holders;
    }

    public void Readied(SchedulerNode node) => ActivePhases(node.Batch)[node.Phase]++;

    /// <summary>Whether the node was the last of its phase: a later phase may then take a mode nobody holds.</summary>
    public bool Started(SchedulerNode node) => --ActivePhases(node.Batch)[node.Phase] == 0;

    /// <summary>
    /// A running holder started or stopped waiting for tests it added; true when the holders
    /// of its mode are now all adders, whose dynamic tests may then run beside them.
    /// </summary>
    public bool AddedTestsChanged(SchedulerNode holder, bool hasSome)
    {
        var holding = _holders[holder.ModeKey];
        holding.Adders += hasSome ? 1 : -1;
        return holding.Adders == holding.Count;
    }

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

    private sealed class Holding(SchedulerNode holder)
    {
        // Any running node of the mode: they all share its mode, group and batch.
        public SchedulerNode Holder { get; } = holder;

        public int Count { get; set; } = 1;

        // Holders that wait for dynamic tests they added which have not completed yet.
        public int Adders { get; set; }
    }
}
