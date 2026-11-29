using TUnit.Core;
using TUnit.Core.Interfaces;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Tests that are started by one set of workers. <see cref="Workers"/> is the most of them
/// that are started at once.
/// </summary>
internal readonly record struct ParallelLane(AbstractExecutableTest[] Tests, int Workers);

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
    public static List<ParallelLane>? Split(AbstractExecutableTest[] tests, int maxParallelism)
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
        var workersByType = new Dictionary<Type, int>();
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
                workers = GetWorkers(parallelLimiter, maxParallelism);
                workersByType.Add(type, workers);
            }

            if (workers == 0)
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
            lanes.Add(new ParallelLane(limited.Value.ToArray(), workersByType[limited.Key]));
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
    /// The number of workers for a limiter's lane, or 0 when its tests belong with the tests
    /// that have no limiter.
    /// </summary>
    // Read once per type, from the first test: the limiter's lock is created the same way, so
    // a limit that differs between instances of one type is not supported there either.
    private static int GetWorkers(IParallelLimit parallelLimiter, int maxParallelism)
    {
        int limit;
        var adaptive = false;

        try
        {
            limit = parallelLimiter.Limit;

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
            if (limit > 0 && parallelLimiter is IAdaptiveParallelLimit adaptiveLimit)
            {
                // Workers for the highest limit it can reach. Those beyond its current limit
                // wait for the limiter without holding a slot (#7890).
                var maximum = Math.Max(adaptiveLimit.MaximumLimit, limit);
                adaptive = maximum > Math.Max(1, Math.Min(adaptiveLimit.MinimumLimit, limit));
                limit = adaptive ? Math.Min(maximum, maxParallelism) : limit;
            }
#pragma warning restore TUNITEXP001
        }
        catch
        {
            // User code. TestRunner reads the limit again for each test and reports the failure there.
            return 0;
        }

        // A limit that is not positive fails each test in TestRunner. A fixed limit the budget
        // never reaches holds no test back, so its tests need no lane of their own. An
        // adaptive one can come down below the budget later, so its tests always get a lane.
        return limit <= 0 || (!adaptive && limit >= maxParallelism) ? 0 : limit;
    }

    /// <summary>
    /// Runs every test through <paramref name="executeTest"/>, each inside a slot of
    /// <paramref name="limiter"/>.
    /// </summary>
    public static Task RunAsync(
        AbstractExecutableTest[] tests,
        MaxParallelismLimiter limiter,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken)
    {
        // With a budget that is resized this is the highest limit, and the workers beyond
        // the current limit wait for a slot.
        var maxParallelism = limiter.MaxParallelism;

        if (Split(tests, maxParallelism) is not { } lanes)
        {
            // A budget that is resized has more workers than slots, so they wait in turn. With
            // a fixed budget the workers number the slots, and none of them queues for long.
            var turn = limiter.Limits.IsResizable ? new SemaphoreSlim(1, 1) : null;
            return RunLaneAsync(new ParallelLane(tests, maxParallelism), limiter, turn, executeTest, cancellationToken);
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
    internal static Task WaitForSlotAsync(MaxParallelismLimiter limiter, SemaphoreSlim? turn, CancellationToken cancellationToken)
    {
        return turn is null
            ? limiter.WaitAsync(cancellationToken)
            : WaitInTurnAsync(limiter, turn, cancellationToken);
    }

    // Completes synchronously, without allocating, when the turn and a slot are both free.
    private static async Task WaitInTurnAsync(MaxParallelismLimiter limiter, SemaphoreSlim turn, CancellationToken cancellationToken)
    {
        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await limiter.WaitAsync(cancellationToken).ConfigureAwait(false);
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

#if NET
    private static Task RunLaneAsync(
        ParallelLane lane,
        MaxParallelismLimiter limiter,
        SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken)
    {
        // MaxDegreeOfParallelism bounds this lane's workers; the shared limiter bounds the
        // session, because the other lanes, the keyed phase and dynamic batches run
        // concurrently with this one.
        // An uncontended wait for a slot completes synchronously without allocating.
        return Parallel.ForEachAsync(
            lane.Tests,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = lane.Workers,
                CancellationToken = cancellationToken
            },
            async (test, ct) =>
            {
                await WaitForSlotAsync(limiter, turn, ct).ConfigureAwait(false);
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
#else
    // Fallback for netstandard2.0: manual bounded concurrency using the shared limiter.
    private static Task RunLaneAsync(
        ParallelLane lane,
        MaxParallelismLimiter limiter,
        SemaphoreSlim? turn,
        Func<AbstractExecutableTest, CancellationToken, ValueTask> executeTest,
        CancellationToken cancellationToken)
    {
        var tests = lane.Tests;
        var next = -1;
        var workers = new Task[Math.Min(lane.Workers, tests.Length)];

        for (var i = 0; i < workers.Length; i++)
        {
            workers[i] = Task.Run(async () =>
            {
                while (Interlocked.Increment(ref next) is var index && index < tests.Length)
                {
                    var test = tests[index];
                    await WaitForSlotAsync(limiter, turn, cancellationToken).ConfigureAwait(false);
                    test.HoldsParallelSlot = true;
                    try
                    {
                        await executeTest(test, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ReleaseSlot(test, limiter);
                    }
                }
            }, CancellationToken.None);
        }

        return Task.WhenAll(workers);
    }
#endif
}
