using System.Threading.Channels;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Services;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Runs a graph of tests. A single actor: one mailbox, read by one loop that owns every piece
/// of scheduling state (the graph, the ready set, the [NotInParallel] keys, the mode and the
/// waiters). Workers are stateless: each runs one test and posts its completion back.
/// </summary>
/// <remarks>
/// <para>
/// A test becomes ready only when every test it depends on has completed, so a test never
/// holds a resource while it waits for another test. When it starts it takes all of its
/// resources at once: a session slot (<see cref="MaxParallelismLimiter"/>), a place in its
/// [ParallelLimiter], its [NotInParallel] keys and the <see cref="SchedulingMode"/>. A test
/// that cannot take one of them is parked on that resource until a running test releases it.
/// Only a test that lacks a session slot stays in the ready set, because every test needs one.
/// </para>
/// <para>
/// Phases of the old scheduler are kept as an ordering rule, not as barriers: a test may take
/// a mode nobody holds only when no test of an earlier phase is ready or parked. Tests still
/// waiting for their dependencies do not count, so a dependency across phases cannot deadlock.
/// </para>
/// </remarks>
internal sealed class TestDispatcher
{
    private enum SignalKind : byte
    {
        Completed,
        Wake,
        Kick,
        Cancel,
        ScopeOpened,
    }

    private readonly record struct Signal(SignalKind Kind, SchedulerNode? Node = null, object? Scope = null);

    private enum Outcome : byte
    {
        Started,
        Parked,
        NoSlot,
    }

    private const int PhaseCount = 3;

    private static readonly IComparer<SchedulerNode> ReadyOrder = Comparer<SchedulerNode>.Create(static (a, b) =>
    {
        var phase = a.Phase.CompareTo(b.Phase);
        return phase != 0 ? phase : a.Rank.CompareTo(b.Rank);
    });

    private readonly TestRunner _runner;
    private readonly MaxParallelismLimiter _global;
    private readonly IDynamicTestQueue _dynamicQueue;
    private readonly Func<List<AbstractExecutableTest>, ValueTask<List<SchedulerNode>>> _planDynamicTests;
    // Fails tests that cannot run: with the error that stopped them, or null when a test they
    // depend on can never complete.
    private readonly Func<List<AbstractExecutableTest>, Exception?, ValueTask> _reportUnschedulable;
    private readonly TUnitFrameworkLogger _logger;

    private readonly Channel<Signal> _mailbox = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
    });

    private readonly SemaphoreSlim _wakeHandled = new(0);
    private readonly Action _kick;

    // --- Owned by the dispatcher loop ---
    private readonly Dictionary<AbstractExecutableTest, SchedulerNode> _nodes = new(TUnit.Core.Helpers.ReferenceEqualityComparer<AbstractExecutableTest>.Instance);
    private readonly SortedSet<SchedulerNode> _ready = new(ReadyOrder);
    private readonly Dictionary<string, List<SchedulerNode>> _keyWaiters = new(StringComparer.Ordinal);

    // A test with several keys that waits for one of them claims the others: a test ranked after
    // it cannot take them meanwhile, or it could be overtaken again and again (#7088 order).
    private readonly Dictionary<string, SchedulerNode> _keyClaims = new(StringComparer.Ordinal);
    private readonly Dictionary<ParallelLimitLock, List<SchedulerNode>> _limiterWaiters = [];
    private readonly List<SchedulerNode> _modeWaiters = [];

    private readonly IScopeOpenings _scopes;

    // Scopes (shared fixtures, classes and assemblies with Before hooks) whose opening a running
    // test has claimed, and the tests waiting for an opening to end.
    private readonly Dictionary<object, SchedulerNode> _scopeOpeners = new(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance);
    private readonly Dictionary<object, List<SchedulerNode>> _scopeWaiters = new(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance);
    private readonly HashSet<string> _heldKeys = new(StringComparer.Ordinal);
    private readonly HashSet<ParallelLimitLock> _subscribedLimiters = [];
    // Per planning batch: ready or waiting nodes in each phase. Phases order the nodes of one
    // batch; a later batch does not wait for an earlier one's phases, which can depend on the
    // test that added it (#8095). Modes still keep batches' groups apart.
    private readonly Dictionary<int, int[]> _activeByPhase = [];
    private readonly List<SchedulerNode> _scratch = [];
    private readonly List<SchedulerNode> _starting = [];

    // The running tests of each mode (see SchedulerNode.ModeKey): one of them and how many.
    private readonly Dictionary<string, ModeHolding> _modeHolders = new(StringComparer.Ordinal);
    private int _running;
    private int _waiting;
    private int _parked;
    private int _reportedBacklog;
    private bool _cancelled;
    private bool _awaitingCapacityChange;
    private CancellationToken _cancellationToken;

    public TestDispatcher(
        TestRunner runner,
        MaxParallelismLimiter global,
        IDynamicTestQueue dynamicQueue,
        Func<List<AbstractExecutableTest>, ValueTask<List<SchedulerNode>>> planDynamicTests,
        Func<List<AbstractExecutableTest>, Exception?, ValueTask> reportUnschedulable,
        TUnitFrameworkLogger logger,
        IScopeOpenings? scopes = null)
    {
        _scopes = scopes ?? FixtureOpenings.Instance;
        _runner = runner;
        _global = global;
        _dynamicQueue = dynamicQueue;
        _planDynamicTests = planDynamicTests;
        _reportUnschedulable = reportUnschedulable;
        _logger = logger;
        _kick = () => Post(new Signal(SignalKind.Kick));
    }

    /// <summary>
    /// Runs <paramref name="nodes"/>, and every dynamic test added while they run, until
    /// nothing is left or the run is cancelled. Returns once no test is running.
    /// </summary>
    /// <summary>
    /// Whether the run stopped on cancellation with tests it had not started, or dynamic tests
    /// it had not taken in yet.
    /// </summary>
    public bool StoppedWithTestsLeft { get; private set; }

    public async Task RunAsync(IReadOnlyList<SchedulerNode> nodes, CancellationToken cancellationToken)
    {
        _cancellationToken = cancellationToken;
        AddNodes(nodes);

        _global.LimitChanged += _kick;
        using var pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pump = PumpDynamicQueueAsync(pumpCancellation.Token);
        var registration = cancellationToken.Register(static state => ((TestDispatcher) state!).Post(new Signal(SignalKind.Cancel)), this);

        try
        {
            var unparkedWhileIdle = false;
            while (true)
            {
                StartWhatCanStart();

                if (_running == 0)
                {
                    if (_cancelled)
                    {
                        StoppedWithTestsLeft = _ready.Count + _parked + _waiting + _dynamicQueue.PendingCount > 0;
                        break;
                    }

                    // A running test enqueues a dynamic test before it completes, so once nothing
                    // runs, the queue holds every test still to come.
                    if (_dynamicQueue.PendingCount > 0)
                    {
                        await DrainDynamicQueueAsync().ConfigureAwait(false);
                        continue;
                    }

                    if (_ready.Count == 0 && _parked == 0)
                    {
                        if (_waiting == 0)
                        {
                            break;
                        }

                        await FailUnschedulableAsync().ConfigureAwait(false);
                        continue;
                    }

                    // Nothing runs, so nothing holds a key or a mode: only a limiter that
                    // cancelled fixtures of another request still occupy can hold a test back.
                    // Look at every parked test once more before waiting for that to change.
                    if (_ready.Count == 0 && !unparkedWhileIdle)
                    {
                        unparkedWhileIdle = true;
                        UnparkAll();
                        continue;
                    }
                }

                unparkedWhileIdle = false;

                await _mailbox.Reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false);
                while (_mailbox.Reader.TryRead(out var signal))
                {
                    await HandleAsync(signal).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // Returning lets the session run its After hooks and dispose shared fixtures: not
            // while tests still run. Start nothing more and wait for those first.
            await WaitForRunningTestsAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
#if NET
            await registration.DisposeAsync().ConfigureAwait(false);
#else
            registration.Dispose();
#endif
            _global.LimitChanged -= _kick;
            foreach (var limiter in _subscribedLimiters)
            {
                limiter.LimitChanged -= _kick;
            }

            pumpCancellation.Cancel();
            await pump.ConfigureAwait(false);
            UpdateGlobalBacklog(0);
        }
    }

    private void Post(Signal signal) => _mailbox.Writer.TryWrite(signal);

    private async ValueTask WaitForRunningTestsAsync()
    {
        _cancelled = true;
        while (_running > 0)
        {
            await _mailbox.Reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false);
            while (_mailbox.Reader.TryRead(out var signal))
            {
                switch (signal.Kind)
                {
                    case SignalKind.Completed:
                        Complete(signal.Node!);
                        break;
                    case SignalKind.Wake:
                        _wakeHandled.Release();
                        break;
                }
            }
        }
    }

    private async Task PumpDynamicQueueAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _dynamicQueue.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Post(new Signal(SignalKind.Wake));
                await _wakeHandled.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The run is over or was cancelled; queued tests are reported by the scheduler.
        }
        catch (ChannelClosedException)
        {
        }
    }

    private async ValueTask HandleAsync(Signal signal)
    {
        switch (signal.Kind)
        {
            case SignalKind.Completed:
                Complete(signal.Node!);
                break;
            case SignalKind.Wake:
                try
                {
                    if (!_cancelled)
                    {
                        await DrainDynamicQueueAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    _wakeHandled.Release();
                }

                break;
            case SignalKind.Kick:
                _awaitingCapacityChange = false;
                UnparkLimiterWaiters();
                break;
            case SignalKind.Cancel:
                _cancelled = true;
                break;
            case SignalKind.ScopeOpened:
                UnparkScopeWaiters(signal.Scope!);
                break;
        }
    }

    private async ValueTask DrainDynamicQueueAsync()
    {
        List<AbstractExecutableTest>? tests = null;
        while (_dynamicQueue.TryDequeue(out var test))
        {
            if (test is not null)
            {
                (tests ??= []).Add(test);
            }
        }

        if (tests is null)
        {
            return;
        }

        if (_logger.IsTraceEnabled)
        {
            await _logger.LogTraceAsync($"Scheduling {tests.Count} dynamic test(s)").ConfigureAwait(false);
        }

        List<SchedulerNode> planned;
        try
        {
            planned = await _planDynamicTests(tests).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_cancellationToken.IsCancellationRequested)
        {
            // These tests cannot be scheduled: each fails with the error. The others run on.
            await _reportUnschedulable(tests, ex).ConfigureAwait(false);
            return;
        }

        AddNodes(planned);
    }

    private void AddNodes(IReadOnlyList<SchedulerNode> nodes)
    {
        _scratch.Clear();
        foreach (var node in nodes)
        {
            if (_nodes.TryAdd(node.Test, node))
            {
                _scratch.Add(node);
                _waiting++;
                ChangePendingAddedTests(node, +1);

                if (node.Limiter is { } limiter && _subscribedLimiters.Add(limiter))
                {
                    limiter.LimitChanged += _kick;
                }
            }
        }

        foreach (var node in _scratch)
        {
            foreach (var dependency in node.Test.Dependencies)
            {
                if (_nodes.TryGetValue(dependency.Test, out var predecessor)
                    && !ReferenceEquals(predecessor, node)
                    && predecessor.State != NodeState.Done)
                {
                    (predecessor.Successors ??= []).Add(node);
                    node.PendingPredecessors++;
                }
            }
        }

        // Copied: MakeReady may complete placeholder nodes, which reuses the scratch list.
        var added = _scratch.ToArray();
        foreach (var node in added)
        {
            if (node.PendingPredecessors == 0)
            {
                MakeReady(node);
            }
        }
    }

    private void MakeReady(SchedulerNode node)
    {
        _waiting--;

        // A test whose data produced no cases has nothing to run; its dependents go on.
        if (node.Test is DeferredEnumerationExecutableTest { ExpansionCompletedWithoutChildren: true })
        {
            node.State = NodeState.Done;
            CompleteSuccessors(node);
            return;
        }

        foreach (var dependency in node.Test.Dependencies)
        {
            if (dependency.Test.State != TestState.Passed && !dependency.ProceedOnFailure)
            {
                // The coordinator reports the skip without a slot. It still takes the test's keys
                // and mode: as the last test of its class it runs After(Class) hooks and
                // disposes fixtures, which must not overlap what the constraints keep apart.
                if (string.IsNullOrEmpty(node.Test.Context.SkipReason))
                {
                    node.Test.Context.SkipReason = "Skipped due to failed dependencies";
                }

                node.OnlyReportsSkip = true;
                break;
            }
        }

        node.State = NodeState.Ready;
        ActivePhases(node.Batch)[node.Phase]++;
        _ready.Add(node);
    }

    private void StartWhatCanStart()
    {
        if (_cancelled)
        {
            return;
        }

        if (_ready.Count == 0)
        {
            UpdateGlobalBacklog(0);
            return;
        }

        var exhausted = false;
        do
        {
            _scratch.Clear();
            _starting.Clear();
            foreach (var node in _ready)
            {
                var outcome = TryAcquire(node);
                if (outcome == Outcome.NoSlot)
                {
                    // Every test needs a session slot, so no later test can start either.
                    exhausted = true;
                    break;
                }

                _scratch.Add(node);
                if (outcome == Outcome.Started)
                {
                    _starting.Add(node);
                }
            }

            foreach (var node in _scratch)
            {
                _ready.Remove(node);
            }

            // Starting a test can let parked tests of a later phase try again: look at them now.
            foreach (var node in _starting)
            {
                Start(node);
            }
        }
        while (!exhausted && _starting.Count > 0 && _ready.Count > 0);

        UpdateGlobalBacklog(exhausted ? _ready.Count : 0);
    }

    private Outcome TryAcquire(SchedulerNode node)
    {
        if (!node.OnlyReportsSkip && ScopeBeingOpened(node) is { } scope)
        {
            ParkOnScope(node, scope);
            return Outcome.Parked;
        }

        foreach (var key in node.Keys)
        {
            if (_heldKeys.Contains(key)
                || (_keyClaims.TryGetValue(key, out var claimant) && ReadyOrder.Compare(claimant, node) < 0))
            {
                ParkOnKey(node, key);
                return Outcome.Parked;
            }
        }

        if (!ModeIsFree(node))
        {
            Park(node, _modeWaiters);
            return Outcome.Parked;
        }

        // A test that only reports a skip takes no slot and no limiter place.
        if (!node.OnlyReportsSkip)
        {
            // No free slot: stop before the limiter. A limiter place taken and handed back for
            // nothing signals the tests waiting for that limiter, which would then spin through
            // here while every slot stays busy.
            if (_global.AvailableSlots <= 0)
            {
                return Outcome.NoSlot;
            }

            var holdsDetachedPlace = false;
            if (node.Limiter is { } limiter)
            {
                if (!limiter.TryEnter())
                {
                    ParkOnLimiter(node, limiter);
                    return Outcome.Parked;
                }

                switch (DispatchedFixtureCleanup.TryEnterLimiter(limiter, out var capacityChanged))
                {
                    case DispatchedFixtureCleanup.LimiterAdmission.Entered:
                        holdsDetachedPlace = true;
                        break;
                    case DispatchedFixtureCleanup.LimiterAdmission.Never:
                        node.Test.Context.SkipReason ??= "Cancelled fixtures still occupy every slot of this parallel limiter.";
                        break;
                    default:
                        limiter.ReleaseUnused();
                        ParkOnLimiter(node, limiter);
                        if (!_awaitingCapacityChange)
                        {
                            _awaitingCapacityChange = true;
                            _ = capacityChanged!.ContinueWith(
                                static (_, state) => ((Action) state!)(),
                                _kick,
                                CancellationToken.None,
                                TaskContinuationOptions.ExecuteSynchronously,
                                TaskScheduler.Default);
                        }

                        return Outcome.Parked;
                }
            }

            if (!_global.TryTake())
            {
                if (node.Limiter is { } taken)
                {
                    if (holdsDetachedPlace)
                    {
                        DispatchedFixtureCleanup.ExitLimiter(taken);
                    }

                    taken.ReleaseUnused();
                }

                return Outcome.NoSlot;
            }

            node.HoldsGlobalSlot = true;
            node.HoldsLimiter = node.Limiter is not null;
            node.HoldsDetachedLimiterPlace = holdsDetachedPlace;
        }

        if (node.Keys.Count > 0)
        {
            foreach (var key in node.Keys)
            {
                _heldKeys.Add(key);
            }

            node.HoldsKeys = true;
        }

        var modeKey = node.ModeKey;
        if (_modeHolders.TryGetValue(modeKey, out var holding))
        {
            holding.Count++;
        }
        else
        {
            _modeHolders[modeKey] = holding = new ModeHolding(node);
        }

        if (node.PendingAddedTests > 0)
        {
            holding.Adders++;
        }

        node.HoldsMode = true;
        if (!node.OnlyReportsSkip)
        {
            ClaimScopes(node);
        }
        if (node.Mode == SchedulingMode.Exclusive)
        {
            _global.Activity.EnterSequentialPhase();
        }

        return Outcome.Started;
    }

    /// <summary>
    /// Whether every test that runs now may run beside <paramref name="node"/> (see
    /// <see cref="SchedulerNode.CanRunBeside"/>). A mode its batch does not hold yet is taken
    /// in phase order.
    /// </summary>
    /// <remarks>
    /// The running test that added a dynamic test does not count against it: that test can be
    /// waiting for it, and keeping it out would then block both for good (#8223).
    /// </remarks>
    private bool ModeIsFree(SchedulerNode node)
    {
        var modeKey = node.ModeKey;
        string? adderModeKey = null;
        if (node.Test.AddedBy is { } adder
            && _nodes.TryGetValue(adder, out var adderNode)
            && adderNode is { State: NodeState.Running, HoldsMode: true })
        {
            adderModeKey = adderNode.ModeKey;
        }

        var joinsHeldMode = false;
        foreach (var pair in _modeHolders)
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

        return joinsHeldMode || !EarlierPhaseActive(node.Batch, node.Phase);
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

    private bool EarlierPhaseActive(int batch, int phase)
    {
        var active = ActivePhases(batch);
        for (var i = 0; i < phase; i++)
        {
            if (active[i] > 0)
            {
                return true;
            }
        }

        return false;
    }

    private void ParkOnKey(SchedulerNode node, string key)
    {
        if (!_keyWaiters.TryGetValue(key, out var waiters))
        {
            _keyWaiters.Add(key, waiters = []);
        }

        if (node.WaitingForKey is null && _global.Activity.IsObserved)
        {
            node.WaitingForKey = key;
            node.KeyWaitStartedAt = _global.Activity.BeginKeyWait();
        }

        if (node.ReportedWait is null && _global.Report is { } report)
        {
            node.ReportedWait = report.Wait(ConstraintReport.KeyName(key), node.Test.TestId);
        }

        Park(node, waiters);

        if (node.Keys.Count > 1)
        {
            foreach (var claimed in node.Keys)
            {
                if (!_keyClaims.TryGetValue(claimed, out var claimant) || ReadyOrder.Compare(node, claimant) < 0)
                {
                    _keyClaims[claimed] = node;
                }
            }
        }
    }

    private void DropKeyClaims(List<SchedulerNode> waiters)
    {
        foreach (var waiter in waiters)
        {
            if (waiter.Keys.Count <= 1)
            {
                continue;
            }

            foreach (var key in waiter.Keys)
            {
                if (_keyClaims.TryGetValue(key, out var claimant) && ReferenceEquals(claimant, waiter))
                {
                    _keyClaims.Remove(key);
                }
            }
        }
    }

    private void ParkOnLimiter(SchedulerNode node, ParallelLimitLock limiter)
    {
        if (!_limiterWaiters.TryGetValue(limiter, out var waiters))
        {
            _limiterWaiters.Add(limiter, waiters = []);
        }

        // Counted as held back by the limiter, which is how adaptive parallelism knows that
        // this limit holds tests back.
        limiter.AddBacklog(1);

        if (node.ReportedWait is null && _global.Report is { } report)
        {
            node.ReportedWait = report.Wait(ConstraintReport.LimiterName(limiter), node.Test.TestId);
        }

        Park(node, waiters);
    }

    /// <summary>
    /// A scope of the node (shared fixture, or class/assembly with Before hooks) that another
    /// running test is opening, or has taken on to open: the node would only wait for it while
    /// holding a slot.
    /// </summary>
    /// <remarks>
    /// A keyed or global [NotInParallel] test does not wait here: its keys and its place in the
    /// exclusive order would go to a test declared after it. It takes them and waits for the
    /// opening while it runs, as before.
    /// </remarks>
    private object? ScopeBeingOpened(SchedulerNode node)
    {
        if (node.Keys.Count > 0 || node.Mode == SchedulingMode.Exclusive)
        {
            return null;
        }

        foreach (var scope in node.Scopes)
        {
            if (_scopes.Opening(scope) is { } opening)
            {
                if (!opening.IsCompleted)
                {
                    return scope;
                }
            }
            else if (_scopeOpeners.TryGetValue(scope, out var opener)
                && !ReferenceEquals(opener, node)
                && !WasAddedBy(node, opener))
            {
                return scope;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="opener"/> added the node, directly or through tests it added: it
    /// may be waiting for the node, so the node must not wait for its claim. The node then
    /// shares the opening as a test sharing a fixture did before the gate.
    /// </summary>
    private static bool WasAddedBy(SchedulerNode node, SchedulerNode opener)
    {
        for (var adder = node.Test.AddedBy; adder is not null; adder = adder.AddedBy)
        {
            if (ReferenceEquals(adder, opener.Test))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The starting node opens the scopes nobody has started: tests that share them wait for
    /// that instead of starting beside it.
    /// </summary>
    private void ClaimScopes(SchedulerNode node)
    {
        foreach (var scope in node.Scopes)
        {
            if (_scopes.Opening(scope) is null && !_scopeOpeners.ContainsKey(scope))
            {
                _scopeOpeners.Add(scope, node);
                (node.OpensScopes ??= []).Add(scope);
            }
        }
    }

    private void ParkOnScope(SchedulerNode node, object scope)
    {
        if (!_scopeWaiters.TryGetValue(scope, out var waiters))
        {
            _scopeWaiters.Add(scope, waiters = []);

            // The first waiter asks to hear when the opening ends. The opener finishing without
            // starting it also lets the waiters go (see ReleaseScopes).
            _ = _scopes.WhenOpeningEnds(scope).ContinueWith(
                static (_, state) =>
                {
                    var (dispatcher, opened) = ((TestDispatcher, object)) state!;
                    dispatcher.Post(new Signal(SignalKind.ScopeOpened, Scope: opened));
                },
                (this, scope),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        Park(node, waiters);
    }

    private void UnparkScopeWaiters(object scope)
    {
        if (_scopeWaiters.TryGetValue(scope, out var waiters))
        {
            _scopeWaiters.Remove(scope);
            Unpark(waiters);
        }
    }

    private void ReleaseScopes(SchedulerNode node)
    {
        if (node.OpensScopes is not { } opened)
        {
            return;
        }

        node.OpensScopes = null;
        foreach (var scope in opened)
        {
            _scopeOpeners.Remove(scope);

            // Opened, failed, still running detached, or never started: the waiters look again,
            // and wait for the opening itself if it still runs.
            UnparkScopeWaiters(scope);
        }
    }

    private void Park(SchedulerNode node, List<SchedulerNode> waiters)
    {
        node.State = NodeState.Parked;
        _parked++;
        waiters.Add(node);
    }

    private void Unpark(List<SchedulerNode>? waiters)
    {
        if (waiters is null || waiters.Count == 0)
        {
            return;
        }

        foreach (var node in waiters)
        {
            node.State = NodeState.Ready;
            _parked--;
            _ready.Add(node);
        }

        waiters.Clear();
    }

    private void UnparkLimiterWaiters()
    {
        foreach (var pair in _limiterWaiters)
        {
            pair.Key.AddBacklog(-pair.Value.Count);
            Unpark(pair.Value);
        }
    }

    private void UnparkAll()
    {
        UnparkLimiterWaiters();
        _keyClaims.Clear();
        foreach (var waiters in _keyWaiters.Values)
        {
            Unpark(waiters);
        }

        Unpark(_modeWaiters);

        foreach (var scope in _scopeWaiters.Keys.ToList())
        {
            UnparkScopeWaiters(scope);
        }
    }

    private void Start(SchedulerNode node)
    {
        node.State = NodeState.Running;
        _running++;

        if (--ActivePhases(node.Batch)[node.Phase] == 0)
        {
            // A later phase may now take a mode nobody holds.
            Unpark(_modeWaiters);
        }

        if (node.WaitingForKey is { } key)
        {
            _global.Activity.EndKeyWait(node.KeyWaitStartedAt, key);
            node.WaitingForKey = null;
        }

        node.ReportedWait?.Dispose();
        node.ReportedWait = null;

        node.Test.ExecutionTask = Task.Run(() => RunNodeAsync(node));
    }

    private async Task RunNodeAsync(SchedulerNode node)
    {
        try
        {
            await _runner.ExecuteTestAsync(node, _cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _logger.LogErrorAsync($"Unhandled exception while running test {node.Test.TestId}: {ex}").ConfigureAwait(false);
        }
        finally
        {
            Post(new Signal(SignalKind.Completed, node));
        }
    }

    private void Complete(SchedulerNode node)
    {
        node.State = NodeState.Done;
        _running--;
        ChangePendingAddedTests(node, -1);
        ReleaseScopes(node);
        node.Scopes = [];

        if (node.HoldsGlobalSlot)
        {
            node.HoldsGlobalSlot = false;
            _global.Release();
        }

        if (node is { HoldsLimiter: true, Limiter: { } limiter })
        {
            node.HoldsLimiter = false;
            try
            {
                if (node.HoldsDetachedLimiterPlace)
                {
                    node.HoldsDetachedLimiterPlace = false;
                    DispatchedFixtureCleanup.ExitLimiter(limiter);
                }
            }
            finally
            {
                // An adaptive limiter counts failures: a raise of its limit that is followed by
                // failing tests is put back.
                limiter.Exit(testFailed: node.LimiterFailed, isContentionFailure: node.LimiterContention);
            }

            if (_limiterWaiters.TryGetValue(limiter, out var limiterWaiters))
            {
                limiter.AddBacklog(-limiterWaiters.Count);
                Unpark(limiterWaiters);
            }
        }

        if (node.HoldsKeys)
        {
            node.HoldsKeys = false;
            foreach (var key in node.Keys)
            {
                _heldKeys.Remove(key);
                if (_keyWaiters.TryGetValue(key, out var keyWaiters))
                {
                    // They look again in rank order, and claim again if they park again.
                    DropKeyClaims(keyWaiters);
                    Unpark(keyWaiters);
                }
            }
        }

        if (node.HoldsMode)
        {
            node.HoldsMode = false;
            var modeKey = node.ModeKey;
            var holding = _modeHolders[modeKey];
            var holders = --holding.Count;
            if (node.PendingAddedTests > 0)
            {
                holding.Adders--;
            }

            if (holders == 0)
            {
                _modeHolders.Remove(modeKey);
            }

            // Left with only adders of dynamic tests, they no longer hold those tests back (see
            // ModeIsFree).
            if (holders == 0 || holding.Adders == holders)
            {
                Unpark(_modeWaiters);
            }

            if (node.Mode == SchedulingMode.Exclusive)
            {
                _global.Activity.ExitSequentialPhase();
            }
        }

        CompleteSuccessors(node);
    }

    private void CompleteSuccessors(SchedulerNode node)
    {
        if (node.Successors is not { } successors)
        {
            return;
        }

        node.Successors = null;
        foreach (var successor in successors)
        {
            if (--successor.PendingPredecessors == 0 && successor.State == NodeState.Waiting)
            {
                MakeReady(successor);
            }
        }
    }

    private void UpdateGlobalBacklog(int backlog)
    {
        if (backlog != _reportedBacklog)
        {
            _global.AddBacklog(backlog - _reportedBacklog);
            _reportedBacklog = backlog;
        }
    }

    // Nothing runs and nothing can start, yet tests still wait for dependencies: those
    // dependencies will never complete (a cycle among dynamic tests, for example). Report the
    // waiting tests instead of hanging.
    private async ValueTask FailUnschedulableAsync()
    {
        var stuck = new List<AbstractExecutableTest>();
        foreach (var node in _nodes.Values)
        {
            if (node.State == NodeState.Waiting)
            {
                node.State = NodeState.Done;
                stuck.Add(node.Test);
            }
        }

        _waiting = 0;
        await _reportUnschedulable(stuck, null).ConfigureAwait(false);
    }

    /// <summary>
    /// Counts the dynamic tests <paramref name="node"/>'s adder added that have not completed,
    /// and which holders of a mode have some.
    /// </summary>
    private void ChangePendingAddedTests(SchedulerNode node, int change)
    {
        if (node.Test.AddedBy is not { } adder || !_nodes.TryGetValue(adder, out var adderNode))
        {
            return;
        }

        var hadSome = adderNode.PendingAddedTests > 0;
        adderNode.PendingAddedTests += change;
        var hasSome = adderNode.PendingAddedTests > 0;
        if (hadSome == hasSome || !adderNode.HoldsMode)
        {
            return;
        }

        var holding = _modeHolders[adderNode.ModeKey];
        holding.Adders += hasSome ? 1 : -1;
        if (holding.Adders == holding.Count)
        {
            Unpark(_modeWaiters);
        }
    }

    private sealed class ModeHolding(SchedulerNode holder)
    {
        // Any running node of the mode: they all share its mode, group and batch.
        public SchedulerNode Holder { get; } = holder;

        public int Count { get; set; } = 1;

        // Holders that wait for dynamic tests they added which have not completed yet.
        public int Adders { get; set; }
    }
}
