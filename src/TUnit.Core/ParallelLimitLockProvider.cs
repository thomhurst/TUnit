using TUnit.Core.Data;
using TUnit.Core.Interfaces;

namespace TUnit.Core;

public class ParallelLimitLockProvider
{
    private readonly ThreadSafeDictionary<Type, ParallelLimitLock> _locks = new();

    // Written under the lock, read without one by the thread that adjusts the limits.
    private readonly Lock _adaptiveLocksLock = new();
    private volatile ParallelLimitLock[] _adaptiveLocks = [];
    private volatile ParallelLimitLock[] _allLocks = [];

    /// <summary>
    /// Whether the limit of a [ParallelLimiter] that is not an <see cref="IAdaptiveParallelLimit"/>
    /// may be lowered while tests run, and never raised: adaptive parallelism treats the
    /// declared limit as a ceiling. Set before the first lock is created.
    /// </summary>
    internal bool FixedLimitsAreCeilings { get; set; }

    internal ParallelLimitLock GetLock(IParallelLimit parallelLimit)
    {
        if (parallelLimit.Limit <= 0)
        {
            throw new Exception("Parallel Limit must be positive");
        }

        return _locks.GetOrAdd(parallelLimit.GetType(), _ => CreateLock(parallelLimit));
    }

    /// <summary>
    /// The locks created so far that adaptive parallelism follows, in the order they were
    /// created: those whose limit can be adjusted, and those it only reports on.
    /// </summary>
    internal ParallelLimitLock[] AdaptiveLocks => _adaptiveLocks;

    /// <summary>
    /// Every [ParallelLimiter] lock created so far, including fixed locks when adaptive
    /// parallelism is off, so shared parallel budgets can see queued limiter backlog.
    /// </summary>
    internal ParallelLimitLock[] AllLocks => _allLocks;

    /// <summary>
    /// Called each time a lock that adaptive parallelism follows is created.
    /// </summary>
    internal Action? AdaptiveLockCreated { get; set; }

    private ParallelLimitLock CreateLock(IParallelLimit parallelLimit)
    {
        var parallelLimitLock = ParallelLimitLock.Create(parallelLimit, FixedLimitsAreCeilings);

        lock (_adaptiveLocksLock)
        {
            _allLocks = [.. _allLocks, parallelLimitLock];

            if (parallelLimitLock.IsObserved)
            {
                _adaptiveLocks = [.. _adaptiveLocks, parallelLimitLock];
            }
        }

        if (parallelLimitLock.IsObserved)
        {
            AdaptiveLockCreated?.Invoke();
        }

        return parallelLimitLock;
    }
}

/// <summary>
/// The lock behind one [ParallelLimiter] type: at most <see cref="CurrentLimit"/> tests are
/// inside it at once.
/// </summary>
internal sealed class ParallelLimitLock
{
    private readonly ResizableSemaphore _semaphore;

    // Guarded together so readers always observe finished, failed, and contention counts
    // as one coherent snapshot without a contention increment ever preceding its failure count.
    private readonly Lock _countsLock = new();
    private long _finished;
    private long _failed;
    private long _contentionFailures;
    private long _limitChanges;

    // Tests of this limiter that are queued behind its workers and have not started.
    private int _backlog;

    private ParallelLimitLock(Type limitType, int initial, int minimum, int maximum, bool observed = false)
    {
        LimitType = limitType;
        Initial = initial;
        Minimum = minimum;
        Maximum = maximum;
        IsObserved = observed || minimum < maximum;

        // Resizable also when the limit cannot move: that is what makes the semaphore count
        // the tests that wait for it, which is how a limit of 1 shows up as what held a run back.
        _semaphore = new ResizableSemaphore(initial, maximum, resizable: IsObserved);
    }

    /// <param name="parallelLimit">The limiter the lock is for.</param>
    /// <param name="fixedLimitIsCeiling">
    /// Whether a limit that is not an <see cref="IAdaptiveParallelLimit"/> may be lowered
    /// while tests run. It is never raised: a declared limit can be a hard cap, such as the
    /// connections a database accepts, and exceeding it fails tests.
    /// </param>
    public static ParallelLimitLock Create(IParallelLimit parallelLimit, bool fixedLimitIsCeiling = false)
    {
        var limit = parallelLimit.Limit;

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
        if (parallelLimit is IAdaptiveParallelLimit adaptive)
        {
            var minimum = Math.Max(1, Math.Min(adaptive.MinimumLimit, limit));
            var maximum = Math.Max(adaptive.MaximumLimit, limit);

            // The bounds are the user's, also when they leave the limit no room: MinimumLimit
            // is documented as the lowest limit TUnit goes to, so equal bounds pin it. Where
            // adaptive parallelism is on, such a limiter is still followed, so the summary
            // can say when tests waited for it.
            return new ParallelLimitLock(parallelLimit.GetType(), limit, minimum, maximum, observed: fixedLimitIsCeiling)
            {
                IsDeclaredAdaptive = true,
            };
        }
#pragma warning restore TUNITEXP001

        return new ParallelLimitLock(parallelLimit.GetType(), limit, fixedLimitIsCeiling ? 1 : limit, limit, observed: fixedLimitIsCeiling);
    }

    public Type LimitType { get; }

    /// <summary>The limit the run starts at.</summary>
    public int Initial { get; }

    public int Minimum { get; }

    public int Maximum { get; }

    /// <summary>
    /// Whether the limit may be changed while tests run.
    /// </summary>
    public bool IsAdaptive => Minimum < Maximum;

    /// <summary>
    /// Whether adaptive parallelism follows this lock: it counts the tests that wait for it
    /// and that leave it. True for every lock whose limit can change, and for a declared
    /// limit of 1 under adaptive parallelism, which cannot go lower but can still be what
    /// holds a run back.
    /// </summary>
    public bool IsObserved { get; }

    /// <summary>
    /// Whether the limiter is an <see cref="IAdaptiveParallelLimit"/>, whose own bounds
    /// decide how far the limit can move.
    /// </summary>
    public bool IsDeclaredAdaptive { get; private init; }

    public int CurrentLimit => _semaphore.CurrentLimit;

    /// <summary>
    /// How many times this limiter's slot count has changed. Used to distinguish tests
    /// admitted under the current limit from tests that were already running before a change.
    /// </summary>
    public long LimitChanges => Volatile.Read(ref _limitChanges);

    /// <summary>
    /// Whether as many tests are inside the lock as it admits, so the limit is what holds
    /// the others back.
    /// </summary>
    public bool IsFull => _semaphore.AvailableSlots == 0;

    /// <summary>
    /// The number of tests inside the lock right now.
    /// </summary>
    public int HeldPlaces => _semaphore.HeldSlots;

    /// <summary>
    /// The number of tests waiting to enter the lock right now. Counted only when <see cref="IsObserved"/>.
    /// </summary>
    public int Waiting => _semaphore.Waiting;

    /// <inheritdoc cref="ResizableSemaphore.BeginWait"/>
    public bool BeginWait(Task wait) => _semaphore.BeginWait(wait);

    /// <inheritdoc cref="ResizableSemaphore.EndWait"/>
    public void EndWait(bool counted) => _semaphore.EndWait(counted);

    /// <summary>
    /// The number of this limiter's tests that are queued behind its workers and have not
    /// started. Counted only for a lock whose tests are started by workers that follow a limit.
    /// </summary>
    public int Backlog => Volatile.Read(ref _backlog);

    public void AddBacklog(int tests) => Interlocked.Add(ref _backlog, tests);

    /// <summary>
    /// Whether the lock is full while more of its tests could start at once: this limit, and
    /// nothing else, is what holds them back.
    /// </summary>
    public bool HasUnmetDemand => IsFull && (Backlog > 0 || Waiting > 0);

    /// <summary>
    /// The number of tests that have left the lock, and how many of them failed, read
    /// together. Counted only when <see cref="IsObserved"/>.
    /// </summary>
    public (long Finished, long Failed) ReadCounts()
    {
        lock (_countsLock)
        {
            return (_finished, _failed);
        }
    }

    /// <summary>
    /// Reads finished, failed, and contention/timeout failure counts for this limiter alone
    /// as one coherent snapshot.
    /// </summary>
    public (long Finished, long Failed, long ContentionFailed) ReadCountsWithContention()
    {
        lock (_countsLock)
        {
            return (_finished, _failed, _contentionFailures);
        }
    }

    /// <summary>
    /// Takes a place without waiting. The task is already complete, with <c>false</c> when
    /// the lock is full.
    /// </summary>
    public Task<bool> TryEnterAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(0, cancellationToken);

    public Task EnterAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(cancellationToken);

    /// <summary>
    /// Takes a place if one is free, without waiting.
    /// </summary>
    public bool TryEnter() => _semaphore.TryTake();

    /// <summary>
    /// Gives back a place taken with <see cref="TryEnter"/> by a test that did not start,
    /// without counting it as a finished test.
    /// </summary>
    public void ReleaseUnused() => _semaphore.Release(count: false);

    /// <param name="testFailed">Whether the test that leaves failed. Counted only when <see cref="IsObserved"/>.</param>
    /// <param name="isContentionFailure">Whether the failure looks like a timeout or transient resource contention.</param>
    public void Exit(bool testFailed, bool isContentionFailure = false)
    {
        if (IsObserved)
        {
            lock (_countsLock)
            {
                _finished++;
                if (testFailed)
                {
                    _failed++;
                }

                if (isContentionFailure)
                {
                    _contentionFailures++;
                }
            }
        }

        _semaphore.Release();
    }

    /// <summary>
    /// Changes the limit, kept within <see cref="Minimum"/> and <see cref="Maximum"/>, and returns it.
    /// </summary>
    public int SetLimit(int limit)
    {
        var previous = _semaphore.CurrentLimit;
        var current = _semaphore.SetLimit(Math.Min(Math.Max(limit, Minimum), Maximum));

        if (current != previous)
        {
            Interlocked.Increment(ref _limitChanges);
            LimitChanged?.Invoke();
        }

        return current;
    }

    /// <summary>
    /// Raised after the limit has changed, on the thread that changed it. The workers that
    /// start this limiter's tests follow it.
    /// </summary>
    public event Action? LimitChanged;
}
