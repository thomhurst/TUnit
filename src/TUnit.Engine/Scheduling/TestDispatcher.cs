using System.Threading.Channels;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Services;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Runs a graph of tests. A single actor: one mailbox, read by one loop that owns every piece
/// of scheduling state (the graph, the ready set and the resources). Workers are stateless:
/// each runs one test and posts its completion back.
/// </summary>
/// <remarks>
/// A test becomes ready only when every test it depends on has completed, so a test never
/// holds a resource while it waits for another test. When it starts it takes all of its
/// resources at once (see <see cref="SchedulerResource"/>). A test that cannot take one of them
/// is parked on that resource until a running test gives it back. Only a test that lacks a
/// session slot stays in the ready set, because every test needs one.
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

    private readonly record struct Signal(SignalKind Kind, SchedulerNode? Node = null, ScopeResource? Scope = null);

    private enum Outcome : byte
    {
        Started,
        Parked,
        NoSlot,
    }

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

    // One delegate for the run: Task.Run with a lambda would make a closure and a delegate per test.
    private readonly Func<object?, Task> _runNode;

    // --- Owned by the dispatcher loop ---
    private readonly Dictionary<AbstractExecutableTest, SchedulerNode> _nodes = new(TUnit.Core.Helpers.ReferenceEqualityComparer<AbstractExecutableTest>.Instance);
    private readonly SortedSet<SchedulerNode> _ready = new(SchedulerNode.ReadyOrder);
    private readonly CancellationTokenSource _runEnded = new();
    private readonly RunResources _resources;
    private readonly ModeResource _mode;
    private readonly List<SchedulerNode> _scratch = [];
    private readonly List<SchedulerNode> _starting = [];

    // Resources whose test woken ahead of their other waiters parked instead of starting.
    private readonly List<SchedulerResource> _wakeRest = [];

    private int _running;
    private int _waiting;
    private int _parked;
    private int _reportedBacklog;
    private bool _cancelled;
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
        _runner = runner;
        _global = global;
        _dynamicQueue = dynamicQueue;
        _planDynamicTests = planDynamicTests;
        _reportUnschedulable = reportUnschedulable;
        _logger = logger;
        _kick = () => Post(new Signal(SignalKind.Kick));
        _runNode = node => RunNodeAsync((SchedulerNode) node!);
        _resources = new RunResources(
            global,
            scopes ?? FixtureOpenings.Instance,
            _kick,
            scope => Post(new Signal(SignalKind.ScopeOpened, Scope: scope)),
            _runEnded.Token);
        _mode = _resources.Mode;
    }

    /// <summary>
    /// Whether the run stopped on cancellation with tests it had not started, or dynamic tests
    /// it had not taken in yet.
    /// </summary>
    public bool StoppedWithTestsLeft { get; private set; }

    /// <summary>
    /// Runs <paramref name="nodes"/>, and every dynamic test added while they run, until
    /// nothing is left or the run is cancelled. Returns once no test is running.
    /// </summary>
    public async Task RunAsync(IReadOnlyList<SchedulerNode> nodes, CancellationToken cancellationToken)
    {
        _cancellationToken = cancellationToken;
#if NET
        // Sized once for the run's tests, rather than grown step by step as they are added.
        _nodes.EnsureCapacity(nodes.Count);
#endif
        AddNodes(nodes);

        // A limit that changes, or a cancelled fixture that stops occupying a limiter's place,
        // lets the tests waiting for a limiter look again.
        _global.LimitChanged += _kick;
        DispatchedFixtureCleanup.DetachedChanged += _kick;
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
                        StoppedWithTestsLeft |= _ready.Count + _parked + _waiting + _dynamicQueue.PendingCount > 0;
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
                            // Nothing is left: close the queue, so a test added from now on is
                            // refused. One added before it closed still runs.
                            if (!_dynamicQueue.IsCompleted)
                            {
                                _dynamicQueue.Complete();
                                continue;
                            }

                            break;
                        }

                        await FailUnschedulableAsync().ConfigureAwait(false);
                        continue;
                    }

                    if (_ready.Count == 0 && !unparkedWhileIdle)
                    {
                        unparkedWhileIdle = true;
                        WakeAll();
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
            DispatchedFixtureCleanup.DetachedChanged -= _kick;
            _resources.StopListening();

            // Also a cancelled or failed run takes no more tests. The scheduler reports and
            // releases those still queued.
            if (!_dynamicQueue.IsCompleted)
            {
                _dynamicQueue.Complete();
            }

            pumpCancellation.Cancel();
            await pump.ConfigureAwait(false);
            _runEnded.Cancel();
            UpdateGlobalBacklog(0);

            // Tests a cancelled run leaves parked stop waiting: for the report, adaptive
            // parallelism and their limiters' backlog.
            WakeAll();
            foreach (var node in _ready)
            {
                EndWaits(node);
            }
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
                // A raised limit, or a cancelled fixture that left, can free several places.
                foreach (var limiter in _resources.Limiters)
                {
                    _parked -= limiter.WakeAllInto(_ready);
                }

                break;
            case SignalKind.Cancel:
                _cancelled = true;
                break;
            case SignalKind.ScopeOpened:
                signal.Scope!.OpeningEnded();
                Wake(signal.Scope);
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

        List<SchedulerNode> planned;
        try
        {
            planned = await _planDynamicTests(tests).ConfigureAwait(false);

            // After planning, which keeps the tests for cleanup, and inside the try: the batch
            // is off the queue, so a failing log must fail its tests too, or they would get no
            // result.
            if (_logger.IsTraceEnabled)
            {
                await _logger.LogTraceAsync($"Scheduling {tests.Count} dynamic test(s)").ConfigureAwait(false);
            }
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
                if (node.Test.AddedBy is { } adder && _nodes.TryGetValue(adder, out var adderNode))
                {
                    node.Adder = adderNode;
                }

                ChangePendingAddedTests(node, +1);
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
            // Still waiting: a completed placeholder node readies its dependents itself.
            if (node.PendingPredecessors == 0 && node.State == NodeState.Waiting)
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

        node.Resources = _resources.For(node);
        node.State = NodeState.Ready;
        _mode.Readied(node);
        _ready.Add(node);
    }

    private void StartWhatCanStart()
    {
        // The token, not only the Cancel signal: that is posted after the token is cancelled and
        // may still wait in the mailbox, also before the first pass.
        _cancelled |= _cancellationToken.IsCancellationRequested;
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
        bool wokeRest;
        do
        {
            // In rank order. Taken from the set one at a time: an enumerator of it allocates.
            _starting.Clear();
            while (_ready.Count > 0)
            {
                var node = _ready.Min!;
                var outcome = TryAcquire(node);
                if (outcome == Outcome.NoSlot)
                {
                    // Every test needs a session slot, so no later test can start either.
                    exhausted = true;
                    break;
                }

                _ready.Remove(node);
                if (outcome == Outcome.Started)
                {
                    _starting.Add(node);
                }
            }

            // Starting a test can let parked tests of a later phase try again: look at them now.
            foreach (var node in _starting)
            {
                Start(node);
            }

            // A test woken ahead of the other waiters did not start: they look now.
            wokeRest = _wakeRest.Count > 0;
            foreach (var resource in _wakeRest)
            {
                _parked -= resource.WakeAllInto(_ready);
            }

            _wakeRest.Clear();
        }
        while (!exhausted && (_starting.Count > 0 || wokeRest) && _ready.Count > 0);

        UpdateGlobalBacklog(exhausted ? _ready.Count : 0);
    }

    /// <summary>
    /// Takes every resource of the node, or none: it parks on the first one that is not free.
    /// </summary>
    private Outcome TryAcquire(SchedulerNode node)
    {
        var resources = node.Resources;
        foreach (var resource in resources)
        {
            if (!resource.IsFreeFor(node))
            {
                return Blocked(node, resource);
            }
        }

        // Taken last to first: only the limiter place and the session slot, which come last, can
        // still be refused (see SchedulerResource.TryTake), and nothing else is taken by then.
        for (var i = resources.Length - 1; i >= 0; i--)
        {
            if (!resources[i].TryTake(node))
            {
                for (var taken = i + 1; taken < resources.Length; taken++)
                {
                    resources[taken].Untake(node);
                }

                return Blocked(node, resources[i]);
            }
        }

        return Outcome.Started;
    }

    private Outcome Blocked(SchedulerNode node, SchedulerResource resource)
    {
        // A test that wakes and waits for something else no longer waits for what it waited
        // for before.
        if (!ReferenceEquals(node.ParkedOn, resource))
        {
            EndWaits(node);
        }

        if (!resource.ParksWaiters)
        {
            return Outcome.NoSlot;
        }

        node.State = NodeState.Parked;
        _parked++;
        if (node.WokenAhead is { } wokenFrom)
        {
            node.WokenAhead = null;

            // Not when a test ranked before it took that resource meanwhile (a test that has just
            // become ready, say): the others could not take it either.
            if (!ReferenceEquals(wokenFrom, resource) || !resource.IsTakenForAll)
            {
                _wakeRest.Add(wokenFrom);
            }
        }

        if (node.ParkedOn is null)
        {
            node.ParkedOn = resource;
            if (_global.Report is { } report && resource.ReportName is { } name)
            {
                node.ReportedWait = report.Wait(name, node.Test.TestId);
            }
        }

        resource.AddWaiter(node);

        // Waking dropped the test's claims on its other keys (see KeyResource). A key it did not
        // claim again, and that no test holds, is never given back: its waiters look now.
        if (node.Keys.Count > 1)
        {
            foreach (var other in node.Resources)
            {
                if (other is KeyResource { IsUnclaimedWithWaiters: true })
                {
                    _wakeRest.Add(other);
                }
            }
        }

        return Outcome.Parked;
    }

    private void EndWaits(SchedulerNode node)
    {
        if (node.WaitingForKey is { } key)
        {
            _global.Activity.EndKeyWait(node.KeyWaitStartedAt, key);
            node.WaitingForKey = null;
        }

        node.ReportedWait?.Dispose();
        node.ReportedWait = null;
        node.ParkedOn = null;
    }

    private void Wake(SchedulerResource resource) => _parked -= resource.WakeInto(_ready);

    // Nothing runs, so nothing holds a key or a mode: only a limiter that cancelled fixtures of
    // another request still occupy can hold a test back. Every parked test looks once more.
    private void WakeAll()
    {
        foreach (var resource in _resources.All())
        {
            _parked -= resource.WakeAllInto(_ready);
        }
    }

    private void Start(SchedulerNode node)
    {
        node.State = NodeState.Running;
        node.WokenAhead = null;
        _running++;

        if (_mode.Started(node))
        {
            Wake(_mode);
        }

        EndWaits(node);
        // What Task.Run does, with the node passed as state.
        node.Test.ExecutionTask = Task.Factory.StartNew(_runNode, node, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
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

        // Started, but the run was cancelled before the test began: it is left too.
        if (!node.Test.HasStartedExecution)
        {
            StoppedWithTestsLeft = true;
        }

        ChangePendingAddedTests(node, -1);
        foreach (var resource in node.Resources)
        {
            if (resource.Release(node))
            {
                Wake(resource);
            }
        }

        node.Resources = [];
        node.Scopes = [];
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
    /// Counts the dynamic tests <paramref name="node"/>'s adder added that have not completed.
    /// A running adder that starts waiting for them may lend its mode (see
    /// <see cref="SchedulerNode.MayBorrowFrom(HashSet{SchedulerNode})"/>).
    /// </summary>
    private void ChangePendingAddedTests(SchedulerNode node, int change)
    {
        if (node.Adder is not { } adder)
        {
            return;
        }

        adder.PendingAddedTests += change;
        if (change > 0 && adder.PendingAddedTests == 1 && adder.State == NodeState.Running)
        {
            Wake(_mode);
        }
    }
}
