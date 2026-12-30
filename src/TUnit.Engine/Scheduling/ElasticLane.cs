using System.Runtime.CompilerServices;
using TUnit.Core;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Runs one <see cref="ParallelLane"/> with a set of workers that follows a limit which can
/// change while the tests run.
/// </summary>
/// <remarks>
/// <para>
/// The lane has as many workers as the limit admits tests right now, so a worker that asks
/// for a slot finds one free, and the wait completes without going through the thread pool.
/// A limit that never moves then costs what a fixed one costs. Workers for the highest limit
/// the budget could ever reach would instead queue for the slots that exist: every test
/// start would pass through that queue, which is slower than a fixed limit on a busy machine
/// (#7915).
/// </para>
/// <para>
/// When the limit is raised, workers are added at once. When it is lowered, a worker leaves
/// after the test it is running: a running test is never interrupted.
/// </para>
/// </remarks>
internal sealed class ElasticLane
{
    private readonly AbstractExecutableTest[] _tests;
    private readonly int _mostWorkers;
    private readonly ParallelLimitLock? _limiterLock;
    private readonly MaxParallelismLimiter _limiter;
    private readonly SemaphoreSlim? _turn;
    private readonly Func<AbstractExecutableTest, CancellationToken, ValueTask> _executeTest;
    private readonly CancellationToken _cancellationToken;
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action _onLimitChanged;
    private readonly Func<Task> _work;

    // The execution context of whoever started the lane, for the workers that are added
    // later. Null when its flow was suppressed there.
    private ExecutionContext? _executionContext;

    // Guards _workers, _completed and _failure. Taken when a worker starts or leaves, and when
    // a limit changes: never for a test.
    private readonly Lock _workersLock = new();
    private int _workers;

    // Tests of this lane that wait for another test and have not entered the limiter yet.
    private readonly StrongBox<int> _waitsBeforeLimiter = new();
    private bool _completed;
    private IDisposable? _observedLane;
    private Exception? _failure;

    // Index of the last test a worker has taken. Past the end once every test is taken.
    private int _next = -1;

    // Tests no worker will take any more, after a failure. Guarded by _workersLock.
    private int _abandoned;

    private ElasticLane(
        ParallelLane lane,
        MaxParallelismLimiter limiter,
        SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken)
    {
        _tests = lane.Tests;
        _mostWorkers = lane.Workers;
        _limiterLock = lane.Limiter;
        _limiter = limiter;
        _turn = turn;
        _executeTest = executeTest;
        _cancellationToken = cancellationToken;
        _onLimitChanged = AddWorkers;
        _work = WorkAsync;
    }

    public static Task RunAsync(
        ParallelLane lane,
        MaxParallelismLimiter limiter,
        SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken)
    {
        if (lane.Tests.Length == 0)
        {
            return Task.CompletedTask;
        }

        return new ElasticLane(lane, limiter, turn, executeTest, cancellationToken).Start();
    }

    /// <summary>
    /// The number of workers the lane should have right now: what its [ParallelLimiter]
    /// admits, and no more than the session-wide budget has slots.
    /// </summary>
    private int WantedWorkers
    {
        get
        {
            var ownCap = _limiterLock?.CurrentLimit;
            var wanted = Math.Min(_limiter.CurrentLimit, ownCap ?? _mostWorkers);

            // A worker whose test waits for another test has given its slot back. One more
            // worker for each, so that slot is used while the lane has tests queued. They
            // retire again as the waits end. Counted for the whole session, so a lane can
            // have a worker more than it can use for a moment: it waits for a slot.
            // Summed as long: an adaptive lane reports int.MaxValue as its limit, and a sum
            // that wrapped negative would read as "one worker" exactly when the lane is
            // allowed every worker it can use.
            var withWaiters = wanted + (long) _limiter.DependencyWaits;

            // Hundreds of tests of other lanes can be waiting for a shared fixture, and those of
            // this lane wait for one inside its [ParallelLimiter]. A worker for each of them would
            // take a slot, find the limiter full and give the slot back. Only a test that waits
            // before it enters the limiter leaves a place there for another worker.
            var allowed = ownCap is { } cap
                ? Math.Min(withWaiters, cap + (long) Volatile.Read(ref _waitsBeforeLimiter.Value))
                : withWaiters;

            return (int) Math.Max(1, Math.Min(int.MaxValue, allowed));
        }
    }

    private Task Start()
    {
        // A raise is followed on the thread that changed the limit: adaptive parallelism's
        // own, or the shared budget's. A worker started there would run its tests under that
        // thread's context, without the AsyncLocals and the current Activity the scheduler
        // had when it started this batch, and which tests got them would depend on timing.
        _executionContext = ExecutionContext.Capture();

        // What tells adaptive parallelism that tests are waiting for a limit. Counted for
        // the lane's limiter when it has one, and for the session-wide budget otherwise.
        // Which of the two holds a limiter's queued tests back is decided when it is asked:
        // the limiter while it is full, the session-wide budget while the limiter has
        // places free (AdaptiveLimiterTrials.HasQueuedTestsWithFreePlaces).
        // Before the lane can be told of a limit change: a worker started by one takes a
        // test off the count, which must not go below zero and hide another lane's queue.
        AddBacklog(_tests.Length);
        if (_limiterLock is not null && _limiter.Report is { } report)
        {
            _observedLane = report.ObserveLane(_limiterLock, _tests, () => Volatile.Read(ref _next) + 1);
        }

        // Subscribed before the first workers start, so no raise is missed in between.
        _limiter.LimitChanged += _onLimitChanged;
        _limiter.DependencyWaitStarted += _onLimitChanged;

        if (_limiterLock is not null)
        {
            _limiterLock.LimitChanged += _onLimitChanged;
        }

        AddWorkers();
        return _completion.Task;
    }

    private void AddBacklog(int tests)
    {
        if (_limiterLock is not null)
        {
            _limiterLock.AddBacklog(tests);
            _limiter.Report?.LimiterChanged(_limiterLock);
        }
        else
        {
            _limiter.AddBacklog(tests);
        }
    }

    /// <summary>
    /// Starts workers up to <see cref="WantedWorkers"/>, and no more than there are tests left
    /// to take. Called at the start and each time a limit changes.
    /// </summary>
    private void AddWorkers()
    {
        lock (_workersLock)
        {
            if (_completed || _failure is not null)
            {
                return;
            }

            var testsLeft = _tests.Length - 1 - Volatile.Read(ref _next);

            for (var toAdd = Math.Min(WantedWorkers - _workers, testsLeft); toAdd > 0; toAdd--)
            {
                _workers++;
                StartWorker();
            }
        }
    }

    // Under the context the lane was started in, whichever thread adds the worker.
    private void StartWorker()
    {
        if (_executionContext is { } context)
        {
            // A copy for each worker: on .NET Framework a captured context can be the
            // argument of Run only once, and the second worker would throw. On .NET the
            // copy is the context itself.
            ExecutionContext.Run(context.CreateCopy(), static lane => _ = Task.Run(((ElasticLane) lane!)._work, CancellationToken.None), this);
        }
        else
        {
            _ = Task.Run(_work, CancellationToken.None);
        }
    }

    private async Task WorkAsync()
    {
        var left = false;

        try
        {
            while (true)
            {
                // Read without the lock for every test, and checked again under it only when
                // the lane has more or fewer workers than it should.
                var workers = Volatile.Read(ref _workers);
                var wanted = WantedWorkers;

                if (workers > wanted && TryLeave())
                {
                    left = true;
                    return;
                }

                if (workers < wanted)
                {
                    // A raise is followed at once through LimitChanged. This covers a limit
                    // that went down and came back while the workers it retired were leaving.
                    AddWorkers();
                }

                var index = Interlocked.Increment(ref _next);

                if (index >= _tests.Length)
                {
                    return;
                }

                var test = _tests[index];

                // Before the wait for a slot, not after it: from here the test is a waiter
                // on the limiter, which counts those itself. When the wait is cancelled the
                // test never runs, and the run is over.
                AddBacklog(-1);

                // Counted as waiting for the session-wide limit while it queues, for its
                // turn or for a slot. Awaited here, where a state machine already exists.
                var wait = ParallelLimiterLanes.WaitForSlotAsync(_limiter, _turn, _cancellationToken, test);
                var counted = _limiter.BeginWait(wait);

                try
                {
                    await wait.ConfigureAwait(false);
                }
                finally
                {
                    _limiter.EndWait(counted);
                }

                test.HoldsParallelSlot = true;
                test.SlotTurn = _turn;
                test.LaneWaitsBeforeLimiter = _waitsBeforeLimiter;

                try
                {
                    await _executeTest(test, _cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ParallelLimiterLanes.ReleaseSlot(test, _limiter);
                }
            }
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
        finally
        {
            if (!left)
            {
                Leave();
            }
        }
    }

    /// <summary>
    /// Takes this worker out of the lane when a lowered limit leaves it with too many. At
    /// least one worker always stays, because the limit never goes below one.
    /// </summary>
    private bool TryLeave()
    {
        lock (_workersLock)
        {
            if (_workers <= WantedWorkers)
            {
                return false;
            }

            _workers--;
            return true;
        }
    }

    // TestRunner turns everything a test throws into its result, so only a cancelled wait for
    // a slot arrives here. The workers stop taking tests, and the ones that are running finish.
    private void Fail(Exception exception)
    {
        lock (_workersLock)
        {
            _failure ??= exception;

            // Every index up to the one read here was handed to a worker, and none after it
            // will be: later increments start from the end of the tests.
            var lastTaken = Interlocked.Exchange(ref _next, _tests.Length);
            _abandoned += Math.Max(0, _tests.Length - 1 - lastTaken);
        }
    }

    private void Leave()
    {
        Exception? failure;
        int abandoned;

        lock (_workersLock)
        {
            // The last worker leaves only once every test is taken, or after a failure: a
            // lowered limit never takes the lane below one worker.
            if (--_workers > 0 || _completed)
            {
                return;
            }

            _completed = true;
            failure = _failure;
            abandoned = _abandoned;
        }

        // Outside the lock, like everything that reaches into a limit: LimitChanged is
        // raised by whoever changed a limit and takes this lock, so nothing of a limit's is
        // called while holding it.
        _observedLane?.Dispose();
        AddBacklog(-abandoned);

        _limiter.LimitChanged -= _onLimitChanged;
        _limiter.DependencyWaitStarted -= _onLimitChanged;

        if (_limiterLock is not null)
        {
            _limiterLock.LimitChanged -= _onLimitChanged;
        }

        // As Parallel.ForEachAsync ends: cancelled when the run was, whatever else happened.
        if (_cancellationToken.IsCancellationRequested)
        {
            _completion.TrySetCanceled(_cancellationToken);
        }
        else if (failure is not null)
        {
            _completion.TrySetException(failure);
        }
        else
        {
            _completion.TrySetResult(true);
        }
    }
}
