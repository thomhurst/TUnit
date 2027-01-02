using System.Diagnostics;
using TUnit.Core;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// The limits the session-wide parallel test budget moves between. A fixed budget has all
/// three equal.
/// </summary>
/// <param name="SharedBudget">
/// The number of parallel tests that this process splits with the other test processes on the
/// machine that share its budget, or 0 when it shares none. It is the limit a run without
/// adaptive parallelism would use, so processes that are configured alike agree on it
/// whatever adaptive bounds each of them has.
/// </param>
internal readonly record struct ParallelismLimits(int Initial, int Minimum, int Maximum, int SharedBudget = 0)
{
    public bool ReportConstraints { get; init; }
    public bool AuditConstraints { get; init; }
    public bool PreferKeyedChains { get; init; }
    public string? ProfilePath { get; init; }

    public static ParallelismLimits Fixed(int maxParallelism) => new(maxParallelism, maxParallelism, maxParallelism);

    /// <summary>
    /// Whether the limit moves with machine load and throughput.
    /// </summary>
    public bool IsAdaptive => Minimum < Maximum;

    /// <summary>
    /// Whether the budget is shared with other test processes on the machine, so this
    /// process's part of it changes as they start and finish.
    /// </summary>
    public bool IsShared => SharedBudget > 0;

    /// <summary>
    /// Whether the number of slots can change while tests run, for either reason.
    /// </summary>
    public bool IsResizable => IsAdaptive || IsShared;
}

/// <summary>
/// The session-wide --maximum-parallel-tests budget. The unconstrained phase, the keyed
/// NotInParallel phase and dynamic test batches can all run at the same time, so they
/// must draw from one budget for the configured cap to hold across all of them (#7074).
/// </summary>
/// <remarks>
/// <para>
/// Take a slot only immediately before entering <see cref="TestRunner"/>: never while
/// waiting on constraint keys. A dependency that a slot holder reaches first runs inline
/// within that holder's slot (via the <see cref="TestRunner"/> dedup ledger).
/// </para>
/// <para>
/// A slot holder never waits for anything a test without a slot may hold. Before it waits
/// for a [ParallelLimiter], or for a test that is already running, <see cref="TestRunner"/>
/// gives the slot back (<see cref="ReleaseWhileWaiting"/>) and takes one again afterwards.
/// So a waiting test leaves its slot to a test that can run (#7890). It does the same while it
/// queues for the global [NotInParallel] lock, and takes the slot again inside the lock (#8223).
/// </para>
/// <para>
/// A test that waits for a shared fixture or a Before hook which another test is running does
/// the same (<see cref="AwaitSharedWorkAsync"/>). The test that runs it keeps its slot, so the
/// budget still bounds the work itself.
/// </para>
/// <para>
/// With adaptive parallelism the budget is resized while tests run (see
/// <see cref="SetLimit"/>). It never exceeds <see cref="MaxParallelism"/>.
/// </para>
/// </remarks>
internal sealed class MaxParallelismLimiter
{
    private readonly Lazy<ParallelismLimits> _limits;
    private readonly Lazy<ResizableSemaphore> _semaphore;
    private readonly Lock _resizeLock = new();

    // What adaptive parallelism asked for, and the most this process may use of a budget it
    // shares with other test processes. The lower of the two is the number of slots.
    // Guarded by _resizeLock.
    private int _requestedLimit;
    private int _ceiling = int.MaxValue;

    // This process's part of a shared budget when the limit is adaptive, and whether the
    // part is what last set the limit: true until adaptive parallelism sets one of its own.
    // Guarded by _resizeLock.
    private int _share = int.MaxValue;
    private bool _limitSetByShare;

    // How many test processes share that budget, this one included.
    private int _shareMembers = 1;

    // Pressure-activated soft ceiling published by CI auto-coordination when sibling
    // processes collectively saturate the machine's CPUs (int.MaxValue when inactive).
    private int _adaptiveSharedCeiling = int.MaxValue;

    private long _slotChanges;
    private int _backlog;
    private int _dependencyWaits;
    private double _ownCpuCores;
    private double _collectiveBudgetCpuShare;
    private double _currentMachineCpuUtilization;
    private int _stableMeasuredLimit;

    /// <summary>
    /// Raised after the number of slots has changed, on the thread that changed it. Each
    /// set of workers follows it, so a budget that never moves has as many workers as slots.
    /// </summary>
    public event Action? LimitChanged;

    /// <summary>
    /// The cap used when nothing configures one, and for "unlimited" (0). A higher cap gains
    /// throughput only when nothing downstream limits concurrency. When a database pool, a
    /// container or a blocking call is the bottleneck, extra concurrent tests add no throughput:
    /// they wait inside their bodies, which inflates body time toward [Timeout].
    /// </summary>
    public static int DefaultMaxParallelism => Environment.ProcessorCount * 2;

    public MaxParallelismLimiter(Func<int> resolveMaxParallelism)
        : this(() => ParallelismLimits.Fixed(resolveMaxParallelism()))
    {
    }

    public MaxParallelismLimiter(Func<ParallelismLimits> resolveLimits)
    {
        _limits = new Lazy<ParallelismLimits>(resolveLimits);
        _semaphore = new Lazy<ResizableSemaphore>(() =>
        {
            var limits = _limits.Value;
            _requestedLimit = limits.Initial;
            return new ResizableSemaphore(limits.Initial, limits.Maximum, limits.IsResizable);
        });
    }

    public ConstraintReport? Report { get; set; }
    public AdaptiveExecutionProfile? Profile { get; set; }
    private KeyedSlotQueue? _slotQueue;

    public void EnableKeyedAdmission()
    {
        if (Limits.PreferKeyedChains && _slotQueue is null)
        {
            Interlocked.CompareExchange(ref _slotQueue, new KeyedSlotQueue(_semaphore.Value), null);
        }
    }

    public ParallelismLimits Limits => _limits.Value;

    /// <summary>
    /// The most tests that ever run at once: the configured cap, or the adaptive ceiling.
    /// </summary>
    public int MaxParallelism => _limits.Value.Maximum;

    /// <summary>
    /// The number of tests that may run at once right now.
    /// </summary>
    public int CurrentLimit => _semaphore.Value.CurrentLimit;

    /// <summary>
    /// How many times the number of slots has changed. Two readings that differ mean it
    /// changed in between, even when it has since come back to what it was.
    /// </summary>
    public long SlotChanges => Volatile.Read(ref _slotChanges);

    /// <summary>
    /// The number of slots no test holds right now. Zero means the limit is what holds tests back.
    /// </summary>
    public int AvailableSlots => _semaphore.Value.AvailableSlots;

    /// <summary>
    /// The number of slots tests hold right now.
    /// </summary>
    public int HeldSlots => _semaphore.Value.HeldSlots;

    /// <summary>
    /// The number of tests waiting for a slot right now. A fixed budget does not count.
    /// </summary>
    public int Waiting => _semaphore.Value.Waiting;

    /// <summary>
    /// Counts the caller as waiting for a slot when <paramref name="wait"/> has to queue.
    /// The caller awaits the task itself and hands the result to <see cref="EndWait"/>.
    /// </summary>
    public bool BeginWait(Task wait) => _semaphore.Value.BeginWait(wait);

    /// <param name="counted">What <see cref="BeginWait"/> returned for the wait.</param>
    public void EndWait(bool counted) => _semaphore.Value.EndWait(counted);

    /// <summary>
    /// The number of tests with no [ParallelLimiter] of their own that are queued behind this
    /// budget's workers and have not started. Counted only under a budget that can be resized.
    /// Tests queued behind a limiter are counted by its lock.
    /// </summary>
    public int Backlog => Volatile.Read(ref _backlog);

    public void AddBacklog(int tests) => Interlocked.Add(ref _backlog, tests);

    /// <summary>
    /// Whether every slot is held while more tests could start at once: the budget, and
    /// nothing else, is what holds them back.
    /// </summary>
    /// <param name="limiterTestsQueued">
    /// Whether tests are queued behind a [ParallelLimiter] that has places free. Those wait
    /// for a slot of this budget: their lane has no more workers than the budget has slots.
    /// </param>
    public bool HasUnmetDemand(bool limiterTestsQueued = false)
        => AvailableSlots == 0 && (Backlog > 0 || Waiting > 0 || limiterTestsQueued);

    /// <summary>
    /// What the scheduler is doing that no parallel limit can change, for the adaptive
    /// parallelism summary.
    /// </summary>
    public ParallelismActivity Activity { get; } = new();

    /// <summary>
    /// Per-test execution telemetry (latency gradient, [Before(Test)] hook wait attribution,
    /// contention failures, and optional execution profiling).
    /// </summary>
    public TestExecutionTelemetry Telemetry { get; } = new();

    /// <summary>
    /// Most recent observed CPU cores consumed by this test process and its child processes.
    /// Published to <see cref="SharedParallelBudget"/> for collective CPU attribution.
    /// </summary>
    public double OwnCpuCores => Volatile.Read(ref _ownCpuCores);

    /// <summary>
    /// Most recent observed machine CPU utilization (0..1), shared with <see cref="ThreadPoolStarvationMonitor"/>
    /// so it does not add threads while the machine is CPU-saturated.
    /// </summary>
    public double CurrentMachineCpuUtilization => Volatile.Read(ref _currentMachineCpuUtilization);

    /// <summary>
    /// Collective CPU share (0..1) of all sibling test processes sharing a parallel budget.
    /// </summary>
    public double CollectiveBudgetCpuShare => Volatile.Read(ref _collectiveBudgetCpuShare);

    /// <summary>
    /// Last stable adaptive limit measured under parallel demand (excluding sequential phases,
    /// externally imposed shared-budget share reductions, and unfinished trials), or <c>null</c>
    /// if no such sample was observed.
    /// </summary>
    public int? StableMeasuredLimit
    {
        get
        {
            var value = Volatile.Read(ref _stableMeasuredLimit);
            return value > 0 ? value : null;
        }
    }

    public void RecordStableMeasuredLimit(int limit)
    {
        if (limit > 0)
        {
            Volatile.Write(ref _stableMeasuredLimit, limit);
        }
    }

    /// <summary>
    /// Caps <see cref="StableMeasuredLimit"/> at <paramref name="limit"/> when the controller
    /// itself lowers the limit for memory pressure, GC contention, or failure backoff, so a
    /// run that ends while settling does not save a higher pre-reduction limit.
    /// </summary>
    public void CapStableMeasuredLimit(int limit)
    {
        if (limit <= 0)
        {
            return;
        }

        while (true)
        {
            var current = Volatile.Read(ref _stableMeasuredLimit);
            if (current > 0 && current <= limit)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _stableMeasuredLimit, limit, current) == current)
            {
                return;
            }
        }
    }

    public void UpdateRuntimeMetrics(double ownCpuCores, double machineCpuUtilization)
    {
        Volatile.Write(ref _ownCpuCores, ownCpuCores);
        Volatile.Write(ref _currentMachineCpuUtilization, machineCpuUtilization);
    }

    public void UpdateCollectiveBudgetCpuShare(double share)
    {
        Volatile.Write(ref _collectiveBudgetCpuShare, Math.Clamp(share, 0, 1));
    }

    /// <summary>
    /// Estimated number of parallel slots this process can productively use right now,
    /// respecting sequential phases and queued work, for demand-weighted shared budgets.
    /// </summary>
    /// <param name="additionalLimiterDemand">
    /// Queued tests behind [ParallelLimiter]s that still have free places beyond the tests
    /// already counted in <see cref="HeldSlots"/>.
    /// </param>
    public int EstimateDemandedSlots(int additionalLimiterDemand = 0)
    {
        if (Activity.InSequentialPhase)
        {
            return 1;
        }

        var demanded = HeldSlots + Backlog + Waiting + Math.Max(0, additionalLimiterDemand);
        return Math.Clamp(demanded, 0, Limits.Maximum);
    }

    /// <summary>
    /// The number of slots a resizable budget has had released since the session started: one
    /// per finished test. A fixed budget does not count.
    /// </summary>
    public long ReleasedSlots => _semaphore.Value.CountedReleases;

    /// <summary>
    /// Waits for a slot. An uncontended wait completes synchronously without allocating.
    /// </summary>
    public Task WaitAsync(CancellationToken cancellationToken, AbstractExecutableTest? test = null)
        => Volatile.Read(ref _slotQueue) is { } queue
            ? queue.WaitAsync(test is null ? default : TestPriority.ForAdmission(test), test?.SlotBacklog ?? 0, cancellationToken)
            : _semaphore.Value.WaitAsync(cancellationToken);

    /// <summary>
    /// Returns the slot of a test that has finished.
    /// </summary>
    public void Release() => _semaphore.Value.Release(count: true);

    /// <summary>
    /// Returns the slot of a test that is about to wait for something other than a slot: a
    /// [ParallelLimiter], the global [NotInParallel] lock, another test that is already running,
    /// or a shared fixture or hook that another test runs. A waiting test does no work, so its
    /// slot goes to a test that can. The caller waits for a slot again afterwards.
    /// </summary>
    public void ReleaseWhileWaiting() => _semaphore.Value.Release(count: false);

    /// <summary>
    /// Gives back the slot of a test that is about to wait, when it holds one.
    /// </summary>
    public bool TryGiveSlotBack(AbstractExecutableTest? slotOwner)
    {
        if (slotOwner is not { HoldsParallelSlot: true })
        {
            return false;
        }

        slotOwner.HoldsParallelSlot = false;
        ReleaseWhileWaiting();
        return true;
    }

    /// <summary>
    /// Takes a slot again after <see cref="TryGiveSlotBack"/>. A cancelled wait leaves
    /// <see cref="AbstractExecutableTest.HoldsParallelSlot"/> false, so the worker that owns
    /// the slot does not return one it no longer has.
    /// </summary>
    /// <remarks>
    /// Waits in the turn of the test's lane, like a test that starts. Hundreds of tests can
    /// return at once when a shared fixture is ready. If each of them queued for a slot itself,
    /// a keyed [NotInParallel] test or a lane with one worker would wait for all of them each
    /// time it needs a slot. The turn is held only while queued for a slot, and slots are held
    /// only by tests that run, so waiting for it cannot deadlock.
    /// </remarks>
    public async ValueTask TakeSlotAgainAsync(AbstractExecutableTest slotOwner, CancellationToken cancellationToken, Func<IDisposable>? observeSlotWait)
    {
        var wait = ParallelLimiterLanes.WaitForSlotAsync(this, slotOwner.SlotTurn, cancellationToken, slotOwner);
        using var slotWait = wait.IsCompleted ? null : observeSlotWait?.Invoke();
        var counted = BeginWait(wait);

        try
        {
            await wait.ConfigureAwait(false);
        }
        finally
        {
            EndWait(counted);
        }

        slotOwner.HoldsParallelSlot = true;
    }

    /// <summary>
    /// Awaits a shared fixture or a cached Before hook that another test is running, without
    /// holding a slot meanwhile. Only for a test that does none of that work itself: work done
    /// without a slot is not bounded by the budget.
    /// </summary>
    /// <exception cref="ParallelSlotWaitCanceledException">
    /// The run was cancelled before the test had a slot again. Also when the work itself failed:
    /// the test never started, and the tests that ran report that failure.
    /// </exception>
    public ValueTask AwaitSharedWorkAsync(Task work, AbstractExecutableTest? test)
    {
        if (work.IsCompleted || !TryGiveSlotBack(test?.SlotOwner))
        {
            return new ValueTask(work);
        }

        return AwaitSharedWorkWithoutSlotAsync(work, test!);
    }

    private async ValueTask AwaitSharedWorkWithoutSlotAsync(Task work, AbstractExecutableTest test)
    {
        var cancellationToken = test.SlotCancellationToken;
        var start = Stopwatch.GetTimestamp();

        try
        {
            BeginDependencyWait();

            try
            {
                // Never throws: the outcome is observed below, once the test has a slot again.
                await Task.WhenAny(work).ConfigureAwait(false);
            }
            finally
            {
                EndDependencyWait();
            }

            await TakeSlotAgainAsync(test.SlotOwner!, cancellationToken, test.ObserveSlotWait).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new ParallelSlotWaitCanceledException(cancellationToken);
        }
        finally
        {
            test.SharedWorkWaitTicks += Stopwatch.GetTimestamp() - start;
        }

        await work.ConfigureAwait(false);
    }

    /// <summary>
    /// The number of tests that have given their slot back to wait for another test that
    /// is already running, or for a shared fixture or hook that another test runs, and are
    /// still waiting. Each of them keeps a worker of its lane
    /// busy without using a slot, so a lane may have that many workers more than slots.
    /// </summary>
    public int DependencyWaits => Volatile.Read(ref _dependencyWaits);

    /// <summary>
    /// Raised when a test starts such a wait. A lane has as many workers as there are slots,
    /// so without another worker the slot that was just given back would stay free while
    /// the lane still has tests queued.
    /// </summary>
    public event Action? DependencyWaitStarted;

    /// <summary>
    /// Counts a test that has given its slot back with <see cref="ReleaseWhileWaiting"/> to
    /// wait for another test, or for its shared work. Paired with <see cref="EndDependencyWait"/>.
    /// </summary>
    /// <remarks>
    /// Not for a test that waits for its [ParallelLimiter]: another worker of its lane
    /// would find the same limiter full and give its slot back too.
    /// </remarks>
    /// <param name="beforeLimiter">
    /// The test that owns the slot, when it waits before it enters its [ParallelLimiter]: its lane
    /// can then use another worker, also beyond the limiter's own limit. Leave it out for shared
    /// work, which a test waits for while it is inside its limiter.
    /// </param>
    public void BeginDependencyWait(AbstractExecutableTest? beforeLimiter = null)
    {
        if (beforeLimiter?.LaneWaitsBeforeLimiter is { } laneWaits)
        {
            Interlocked.Increment(ref laneWaits.Value);
        }

        Interlocked.Increment(ref _dependencyWaits);
        DependencyWaitStarted?.Invoke();
    }

    public void EndDependencyWait(AbstractExecutableTest? beforeLimiter = null)
    {
        if (beforeLimiter?.LaneWaitsBeforeLimiter is { } laneWaits)
        {
            Interlocked.Decrement(ref laneWaits.Value);
        }

        Interlocked.Decrement(ref _dependencyWaits);
    }

    /// <summary>
    /// Resizes the budget, clamped to <see cref="Limits"/>, and returns the new number of
    /// slots, which <see cref="SetCeiling"/> may hold below the limit asked for. Growing takes
    /// effect at once. Shrinking takes free slots at once and the rest as running tests
    /// finish: a running test is never interrupted.
    /// </summary>
    public int SetLimit(int limit) => SetLimit(limit, expectedSlotChanges: null, out _, out _);

    /// <summary>
    /// Resizes the budget as <see cref="SetLimit(int)"/> does, and says what this call did.
    /// </summary>
    /// <param name="limit">The limit asked for.</param>
    /// <param name="expectedSlotChanges">
    /// What <see cref="SlotChanges"/> was when the limit was decided, or <c>null</c> to
    /// resize whatever happened since. With another count, the number of slots has been
    /// changed from elsewhere in the meantime, and the call changes nothing: a limit decided
    /// before this process's part of a shared budget shrank would otherwise undo the part,
    /// and the process would keep the slots it was meant to hand over.
    /// </param>
    /// <param name="previousSlots">The number of slots just before this call.</param>
    /// <param name="changed">
    /// Whether this call changed the number of slots, which then added one to
    /// <see cref="SlotChanges"/>. Decided under the lock every resize takes, so a change that
    /// another thread made just before is never taken for this call's.
    /// </param>
    public int SetLimit(int limit, long? expectedSlotChanges, out int previousSlots, out bool changed)
    {
        var limits = _limits.Value;
        var semaphore = _semaphore.Value;

        int slots;

        lock (_resizeLock)
        {
            previousSlots = semaphore.CurrentLimit;

            if (expectedSlotChanges is { } expected && expected != _slotChanges)
            {
                changed = false;
                return previousSlots;
            }

            _requestedLimit = Math.Min(Math.Max(limit, limits.Minimum), limits.Maximum);

            // From here the limit is adaptive parallelism's, also when it happens to be the
            // same number as the part.
            _limitSetByShare = false;
            slots = Apply(semaphore, out changed);
        }

        if (changed)
        {
            LimitChanged?.Invoke();
        }

        return slots;
    }

    /// <summary>
    /// The number of slots and how many times it has changed, read together. A resize adds
    /// to the count before it changes the slots, so two separate reads can pair a new count
    /// with the number of slots from before it.
    /// </summary>
    public (long SlotChanges, int Slots) ReadSlots()
    {
        var semaphore = _semaphore.Value;

        lock (_resizeLock)
        {
            return (_slotChanges, semaphore.CurrentLimit);
        }
    }

    /// <summary>
    /// Reads the slot-change count, current slot limit, and shared-budget member count
    /// together as one atomic snapshot under <see cref="_resizeLock"/>.
    /// </summary>
    public (long SlotChanges, int Slots, int ShareMembers) ReadSlotState()
    {
        var semaphore = _semaphore.Value;

        lock (_resizeLock)
        {
            return (_slotChanges, semaphore.CurrentLimit, _shareMembers);
        }
    }

    /// <summary>
    /// Sets the most slots this process may use of a budget it shares with other test
    /// processes, and returns the new number of slots. At least one slot always remains.
    /// </summary>
    public int SetCeiling(int ceiling)
    {
        var semaphore = _semaphore.Value;

        int slots;
        bool changed;

        lock (_resizeLock)
        {
            _ceiling = Math.Max(1, ceiling);
            slots = Apply(semaphore, out changed);
        }

        if (changed)
        {
            LimitChanged?.Invoke();
        }

        return slots;
    }

    /// <summary>
    /// Sets this process's part of a budget it shares with other test processes, and returns
    /// the new number of slots.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A fixed limit is held to its part for as long as the other processes run: nothing
    /// measures what more would do.
    /// </para>
    /// <para>
    /// An adaptive limit comes down to its part when the part shrinks, which makes room for
    /// the process that has just started, and is free to move from there. While nothing has
    /// moved it, it follows a part that grows again, up to the limit the run starts at. With the machine
    /// short of CPU because of the budget's members it stays at its part, which is what the
    /// budget is for. With headroom, or with CPUs that something else keeps busy, it
    /// returns to the limit it would have alone, and beyond that on a measured gain. An equal
    /// part that could never be exceeded took slots from a process that waited on I/O and gave
    /// them to one that could not use them, on a machine that was half idle (#7915).
    /// </para>
    /// </remarks>
    /// <param name="share">This process's part of the budget.</param>
    /// <param name="members">How many test processes share the budget, this one included.</param>
    public int SetShare(int share, int members = 1)
    {
        var memberCount = Math.Max(1, members);
        var limits = _limits.Value;

        if (!limits.IsAdaptive)
        {
            Volatile.Write(ref _shareMembers, memberCount);
            return SetCeiling(share);
        }

        var semaphore = _semaphore.Value;
        int slots;
        bool changed;

        lock (_resizeLock)
        {
            Volatile.Write(ref _shareMembers, memberCount);
            share = Math.Max(share, limits.Minimum);

            if (share < _share)
            {
                if (_requestedLimit > share)
                {
                    _requestedLimit = share;
                    _limitSetByShare = true;
                }
            }
            else if (share > _share && _limitSetByShare)
            {
                // Still where the part put it: nothing has moved it since, so it follows
                // the part back up, as far as the limit the run starts at. That does not
                // wait for adaptive parallelism, which may not be running (its warm-up, or
                // after an error) or may be held back by busy CPUs that the process which
                // just left was the cause of. A flag, not a comparison with the part: a
                // limit that adaptive parallelism lowered to the same number is its own,
                // and stays down.
                _requestedLimit = Math.Max(_requestedLimit, Math.Min(share, limits.Initial));
            }

            _share = share;
            slots = Apply(semaphore, out changed);
        }

        if (changed)
        {
            LimitChanged?.Invoke();
        }

        return slots;
    }

    /// <summary>
    /// The limit to fall back to when adaptive parallelism stops after an error: the limit
    /// the run starts at, and no more than this process's part of a budget it shares with
    /// other test processes. The part is not a ceiling for an adaptive limit, so falling
    /// back to the starting limit alone would take the slots of the other processes.
    /// </summary>
    /// <summary>
    /// How many test processes share the budget this process has a part of, this one
    /// included. 1 when it shares none.
    /// </summary>
    /// <summary>
    /// Soft concurrency ceiling published by pressure-activated shared-budget coordination
    /// when sibling processes collectively saturate the CPUs, or <see cref="int.MaxValue"/>
    /// when no shared cap is active.
    /// </summary>
    public int AdaptiveSharedCeiling => Volatile.Read(ref _adaptiveSharedCeiling);

    /// <summary>
    /// Updates the pressure-activated shared-budget ceiling without mutating the semaphore
    /// behind the adaptive controller's back. Passing <c>null</c> clears any shared cap.
    /// </summary>
    public void SetAdaptiveSharedCeiling(int? ceiling, int members)
    {
        var limits = _limits.Value;
        var memberCount = Math.Max(1, members);
        var resolved = ceiling is { } cap
            ? Math.Clamp(cap, limits.Minimum, limits.Maximum)
            : int.MaxValue;

        lock (_resizeLock)
        {
            Volatile.Write(ref _shareMembers, memberCount);
            Volatile.Write(ref _adaptiveSharedCeiling, resolved);
        }
    }

    public int ShareMembers => Volatile.Read(ref _shareMembers);

    public int FallbackLimit
    {
        get
        {
            var limits = _limits.Value;

            lock (_resizeLock)
            {
                return Math.Max(limits.Minimum, Math.Min(limits.Initial, _share));
            }
        }
    }

    /// <summary>
    /// Has the limit follow this process's part of a shared budget again, when it has one:
    /// for a limit that adaptive parallelism has stopped moving, after an error. Setting the
    /// fallback limit made the limit adaptive parallelism's own, which a part that grows
    /// does not raise, and the process would keep too few slots after the others had finished.
    /// </summary>
    public void FollowShare()
    {
        lock (_resizeLock)
        {
            _limitSetByShare = _share != int.MaxValue;
        }
    }

    /// <summary>
    /// Gives this process its whole limit back after it has left a budget it shared with
    /// other test processes, and returns the new number of slots. A fixed limit loses its
    /// ceiling. An adaptive limit that had come down to its part returns to the limit the
    /// run starts at: nothing else would raise it when adaptive parallelism is not running
    /// yet, or has stopped.
    /// </summary>
    public int ClearShare()
    {
        var limits = _limits.Value;

        if (!limits.IsAdaptive)
        {
            Volatile.Write(ref _shareMembers, 1);
            return SetCeiling(int.MaxValue);
        }

        var semaphore = _semaphore.Value;
        int slots;
        bool changed;

        lock (_resizeLock)
        {
            Volatile.Write(ref _shareMembers, 1);
            Volatile.Write(ref _adaptiveSharedCeiling, int.MaxValue);
            if (_share != int.MaxValue)
            {
                _requestedLimit = Math.Max(_requestedLimit, limits.Initial);
            }

            _share = int.MaxValue;
            _limitSetByShare = false;
            slots = Apply(semaphore, out changed);
        }

        if (changed)
        {
            LimitChanged?.Invoke();
        }

        return slots;
    }

    // Called with _resizeLock held.
    private int Apply(ResizableSemaphore semaphore, out bool changed)
    {
        var slots = Math.Min(_requestedLimit, _ceiling);
        changed = slots != semaphore.CurrentLimit;

        if (!changed)
        {
            return slots;
        }

        var nextChanges = _slotChanges + 1;
        Volatile.Write(ref _slotChanges, nextChanges);
        Telemetry.AdvanceSessionEpoch(nextChanges);
        return semaphore.SetLimit(slots);
    }
}
