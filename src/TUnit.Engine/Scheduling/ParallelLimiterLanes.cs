using TUnit.Core;
using TUnit.Core.Interfaces;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Tests that are started by one set of workers.
/// </summary>
/// <param name="Tests">The tests, in the order they should start.</param>
/// <param name="Workers">
/// The most of them that are started at once. For a lane whose limit can change this is the
/// number it starts with, and <see cref="ElasticLane"/> follows the limit from there.
/// </param>
/// <param name="Limiter">The lock of the lane's [ParallelLimiter], when it has one that is known.</param>
internal readonly record struct ParallelLane(AbstractExecutableTest[] Tests, int Workers, ParallelLimitLock? Limiter = null);

/// <summary>
/// Runs a batch of tests under the session-wide parallel budget, with a separate set of
/// workers for each [ParallelLimiter].
/// </summary>
/// <remarks>
/// A test takes a slot of the budget before <see cref="TestRunner"/> waits for its
/// [ParallelLimiter]. With one set of workers for every test, the workers pick up more limited
/// tests than their limiter admits, and the extra ones wait while holding a slot and a worker.
/// Tests with no limiter then cannot start until the limited ones are nearly done (#7887).
/// A lane has as many workers as its limiter admits tests, so a worker that takes a slot
/// finds the limiter free, and the remaining slots go to the other lanes.
/// <para>
/// The same holds while limits change: a lane under a limit that can move runs on an
/// <see cref="ElasticLane"/>, which adds and retires workers as the limit does.
/// </para>
/// </remarks>
internal static class ParallelLimiterLanes
{
    /// <summary>
    /// Splits the tests into one lane per [ParallelLimiter] type and one for the rest, each in
    /// the order given. Returns <c>null</c> when one lane would hold every test, which is the
    /// case for a suite without limiters, so that case allocates nothing.
    /// </summary>
    /// <param name="tests">The tests to run, in the order they should start.</param>
    /// <param name="maxParallelism">The most tests the budget ever admits at once.</param>
    /// <param name="lockProvider">Where the lock of each [ParallelLimiter] is found, so a lane can follow a limit that changes.</param>
    public static List<ParallelLane>? Split(AbstractExecutableTest[] tests, int maxParallelism, ParallelLimitLockProvider? lockProvider = null)
    {
        var firstLimited = -1;

        for (var i = 0; i < tests.Length; i++)
        {
            if (tests[i].Context.ParallelLimiter is not null)
            {
                firstLimited = i;
                break;
            }
        }

        if (firstLimited < 0)
        {
            return null;
        }

        // The limiter's lock is keyed by type (ParallelLimitLockProvider), so the lanes are too.
        var workersByType = new Dictionary<Type, (int Workers, ParallelLimitLock? Limiter)>();
        var limitedByType = new Dictionary<Type, List<AbstractExecutableTest>>();
        var unlimited = new List<AbstractExecutableTest>(tests.Length);

        for (var i = 0; i < firstLimited; i++)
        {
            unlimited.Add(tests[i]);
        }

        for (var i = firstLimited; i < tests.Length; i++)
        {
            var test = tests[i];

            if (test.Context.ParallelLimiter is not { } parallelLimiter)
            {
                unlimited.Add(test);
                continue;
            }

            var type = parallelLimiter.GetType();

            if (!workersByType.TryGetValue(type, out var workers))
            {
                workers = GetWorkers(parallelLimiter, maxParallelism, lockProvider);
                workersByType.Add(type, workers);
            }

            if (workers.Workers == 0)
            {
                unlimited.Add(test);
                continue;
            }

            if (!limitedByType.TryGetValue(type, out var lane))
            {
                limitedByType.Add(type, lane = []);
            }

            lane.Add(test);
        }

        if (limitedByType.Count == 0)
        {
            return null;
        }

        var lanes = new List<ParallelLane>(limitedByType.Count + 1);

        // Limiter lanes are in the order their first tests came in (a dictionary that has had
        // nothing removed enumerates in insertion order).
        foreach (var limited in limitedByType)
        {
            var (workers, limiterLock) = workersByType[limited.Key];
            lanes.Add(new ParallelLane(limited.Value.ToArray(), workers, limiterLock));
        }

        if (unlimited.Count > 0)
        {
            // The tests arrive with the highest [ExecutionPriority] first. The lane that holds
            // the first test starts first, so its workers are the first to ask for a slot.
            // After that the lanes take turns, so a test waits for at most one slot to come
            // free per lane ahead of it, whatever the priority of the tests in the other lanes.
            var unlimitedLane = new ParallelLane(unlimited.ToArray(), maxParallelism);

            if (ReferenceEquals(unlimited[0], tests[0]))
            {
                lanes.Insert(0, unlimitedLane);
            }
            else
            {
                lanes.Add(unlimitedLane);
            }
        }

        return lanes;
    }

    /// <summary>
    /// The number of workers a limiter's lane starts with and the limiter's lock, or 0 workers
    /// when its tests belong with the tests that have no limiter.
    /// </summary>
    // Read once per type, from the first test: the limiter's lock is created the same way, so
    // a limit that differs between instances of one type is not supported there either.
    private static (int Workers, ParallelLimitLock? Limiter) GetWorkers(IParallelLimit parallelLimiter, int maxParallelism, ParallelLimitLockProvider? lockProvider)
    {
        int limit;
        ParallelLimitLock? limiterLock;

        try
        {
            limit = parallelLimiter.Limit;

            // A limit that is not positive fails each test in TestRunner, which reads it again.
            if (limit <= 0)
            {
                return default;
            }

            limiterLock = lockProvider?.GetLock(parallelLimiter);
        }
        catch
        {
            // User code. TestRunner reads the limit again for each test and reports the failure there.
            return default;
        }

        if (limiterLock is { IsAdaptive: true })
        {
            // The lane starts with workers for the limit as it is now and follows it from
            // there. A limit above the budget still gets a lane: it can come down below it later.
            return (Math.Min(limiterLock.CurrentLimit, maxParallelism), limiterLock);
        }

        // A fixed limit the budget never reaches holds no test back, so its tests need no
        // lane of their own.
        return limit >= maxParallelism ? default : (limit, limiterLock);
    }

    /// <summary>
    /// Runs every test through <paramref name="executeTest"/>, each inside a slot of
    /// <paramref name="limiter"/>.
    /// </summary>
    public static Task RunAsync(
        AbstractExecutableTest[] tests,
        MaxParallelismLimiter limiter,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken,
        ParallelLimitLockProvider? lockProvider = null)
    {
        if (SplitByAdder(tests) is not { } sets)
        {
            return RunSetAsync(tests, limiter, executeTest, cancellationToken, lockProvider);
        }

        var setTasks = new Task[sets.Count];

        for (var i = 0; i < setTasks.Length; i++)
        {
            setTasks[i] = RunSetAsync(sets[i], limiter, executeTest, cancellationToken, lockProvider);
        }

        return Task.WhenAll(setTasks);
    }

    /// <summary>
    /// Splits a dynamic batch by the running test that added each test, in the order given.
    /// Returns <c>null</c> when they all have the same one, as tests found by discovery do.
    /// </summary>
    /// <remarks>
    /// While a global [NotInParallel] test is queued, <see cref="NotInParallelLock"/> admits
    /// only tests whose adder still runs. The others wait there and keep their workers, so with
    /// shared workers they could keep a test that its adder waits for from starting (#8223).
    /// </remarks>
    private static List<AbstractExecutableTest[]>? SplitByAdder(AbstractExecutableTest[] tests)
    {
        var first = 1;
        while (first < tests.Length && ReferenceEquals(tests[first].AddedBy, tests[0].AddedBy))
        {
            first++;
        }

        if (first >= tests.Length)
        {
            return null;
        }

        // GroupBy keeps the order of the first test of each group, and accepts a null key.
        return tests.GroupBy(static test => test.AddedBy).Select(static set => set.ToArray()).ToList();
    }

    private static Task RunSetAsync(
        AbstractExecutableTest[] tests,
        MaxParallelismLimiter limiter,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken,
        ParallelLimitLockProvider? lockProvider)
    {
        // The highest limit a budget that is resized can reach. A lane under such a budget
        // has workers for the limit as it is now, never for this one.
        var maxParallelism = limiter.MaxParallelism;

        if (Split(tests, maxParallelism, lockProvider) is not { } lanes)
        {
            // The workers number the slots, whether or not the budget is resized, so none of
            // them queues for long and they need not wait in turn.
            return RunLaneAsync(new ParallelLane(tests, maxParallelism), limiter, turn: null, executeTest, cancellationToken);
        }

        var laneTasks = new Task[lanes.Count];

        for (var i = 0; i < laneTasks.Length; i++)
        {
            laneTasks[i] = RunLaneAsync(lanes[i], limiter, new SemaphoreSlim(1, 1), executeTest, cancellationToken);
        }

        return Task.WhenAll(laneTasks);
    }

    /// <summary>
    /// Waits for a slot. With a <paramref name="turn"/>, only one worker of its lane waits
    /// for a slot at a time, and the others wait behind it.
    /// </summary>
    /// <remarks>
    /// Slots go to waiters in the order they arrived. A lane whose workers all waited at once
    /// would fill that queue, and a test from a lane with one or two workers, or a keyed
    /// [NotInParallel] test, would start only after every worker ahead of it had started a
    /// test. With one waiter per lane the slots alternate between the lanes.
    /// </remarks>
    internal static Task WaitForSlotAsync(MaxParallelismLimiter limiter, SemaphoreSlim? turn, CancellationToken cancellationToken, AbstractExecutableTest? test = null)
    {
        return turn is null
            ? limiter.WaitAsync(cancellationToken, test)
            : WaitInTurnAsync(limiter, turn, cancellationToken, test);
    }

    // Completes synchronously, without allocating, when the turn and a slot are both free.
    private static async Task WaitInTurnAsync(MaxParallelismLimiter limiter, SemaphoreSlim turn, CancellationToken cancellationToken, AbstractExecutableTest? test)
    {
        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await limiter.WaitAsync(cancellationToken, test).ConfigureAwait(false);
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>
    /// Returns the slot a worker took for a test, unless the test gave it back to wait and
    /// was cancelled before it could take one again.
    /// </summary>
    public static void ReleaseSlot(AbstractExecutableTest test, MaxParallelismLimiter limiter)
    {
        if (test.HoldsParallelSlot)
        {
            test.HoldsParallelSlot = false;
            limiter.Release();
        }
    }

    private static Task RunLaneAsync(
        ParallelLane lane,
        MaxParallelismLimiter limiter,
        SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken)
    {
#if NET
        if (!limiter.Limits.IsResizable && lane.Limiter is not { IsAdaptive: true })
        {
            if (limiter.Report is { } report && lane.Limiter is { } constraint)
            {
                return RunObservedFixedLaneAsync(lane, limiter, turn, executeTest, cancellationToken, report, constraint);
            }
            return RunFixedLaneAsync(lane, limiter, turn, executeTest, cancellationToken);
        }
#endif

        // A limit that can change. Also netstandard2.0, which has no Parallel.ForEachAsync.
        return ElasticLane.RunAsync(lane, limiter, turn, executeTest, cancellationToken);
    }

#if NET
    private static async Task RunObservedFixedLaneAsync(
        ParallelLane lane, MaxParallelismLimiter limiter, SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest, CancellationToken token,
        ConstraintReport report, ParallelLimitLock constraint)
    {
        var claimed = 0;
        using var observation = report.ObserveLane(constraint, lane.Tests, () => Volatile.Read(ref claimed));
        IEnumerable<AbstractExecutableTest> ObserveClaims()
        {
            foreach (var test in lane.Tests)
            {
                Interlocked.Increment(ref claimed);
                report.LimiterChanged(constraint);
                yield return test;
            }
        }
        await RunFixedLaneAsync(lane, limiter, turn, executeTest, token, ObserveClaims()).ConfigureAwait(false);
    }

    private static Task RunFixedLaneAsync(
        ParallelLane lane,
        MaxParallelismLimiter limiter,
        SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken,
        IEnumerable<AbstractExecutableTest>? observedTests = null)
    {
        // MaxDegreeOfParallelism bounds this lane's workers; the shared limiter bounds the
        // session, because the other lanes, the keyed phase and dynamic batches run
        // concurrently with this one.
        // An uncontended wait for a slot completes synchronously without allocating.
        return Parallel.ForEachAsync(
            observedTests ?? lane.Tests,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = lane.Workers,
                CancellationToken = cancellationToken
            },
            async (test, ct) =>
            {
                await WaitForSlotAsync(limiter, turn, ct, test).ConfigureAwait(false);
                test.HoldsParallelSlot = true;
                try
                {
                    await executeTest(test, ct).ConfigureAwait(false);
                }
                finally
                {
                    ReleaseSlot(test, limiter);
                }
            }
        );
    }
#endif
}
