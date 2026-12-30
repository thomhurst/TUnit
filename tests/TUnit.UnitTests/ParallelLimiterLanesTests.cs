using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class ParallelLimiterLanesTests
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Reports_Tests_Queued_Behind_A_Full_Limiter(bool adaptive)
    {
        var cap = new LimitOfOne();
        var provider = new ParallelLimitLockProvider();
        var gate = provider.GetLock(cap);
        long tick = 0;
        using var report = new ConstraintReport(new TUnit.Core.Logging.NullLogger(), () => tick * System.Diagnostics.Stopwatch.Frequency);
        var session = new MaxParallelismLimiter(() => adaptive ? new ParallelismLimits(4, 1, 8) : ParallelismLimits.Fixed(4))
        {
            Report = report
        };
        var tests = Enumerable.Range(0, 5).Select(i => CreateTest($"test-{i}", cap)).ToArray();
        await ParallelLimiterLanes.RunAsync(tests, session, async (_, token) =>
        {
            await gate.EnterAsync(token);
            report.LimiterChanged(gate);
            tick++;
            report.Sample(TimeSpan.FromSeconds(1), 0.25, hasFreeSlots: true);
            gate.Exit(testFailed: false);
            report.LimiterChanged(gate);
        }, CancellationToken.None, provider).WaitAsync(HangTimeout);

        var line = report.Lines().Single();
        await Assert.That(line).Contains("4 tests observed, elapsed 4s, sampled with free slots 4s, CPU 25%");
    }

    [Test]
    public async Task Split_WithoutLimiters_ReturnsNoLanes()
    {
        AbstractExecutableTest[] tests = [CreateTest("a"), CreateTest("b")];

        await Assert.That(ParallelLimiterLanes.Split(tests, maxParallelism: 8)).IsNull();
    }

    [Test]
    [Arguments(32)]
    // The limit can reach the budget, and can come down below it later, so it still gets a lane.
    [Arguments(2)]
    public async Task Split_GivesAnAdaptiveLimiterWorkersForItsCurrentLimit(int maxParallelism)
    {
        // Workers for the highest limit would queue for the places the limiter has now, and
        // every test start would pass through that queue (#7915).
        var lockProvider = new ParallelLimitLockProvider();
        var unlimited = CreateTest("unlimited");
        var adaptive1 = CreateTest("adaptive-1", new TwoToTwelve());
        var adaptive2 = CreateTest("adaptive-2", new TwoToTwelve());

        var lanes = ParallelLimiterLanes.Split([unlimited, adaptive1, adaptive2], maxParallelism, lockProvider);

        await Assert.That(lanes).IsNotNull();
        await Assert.That(lanes!.Count).IsEqualTo(2);
        await Assert.That(lanes[1].Workers).IsEqualTo(2);
        await Assert.That(lanes[1].Tests.Length).IsEqualTo(2);
        await Assert.That(lanes[1].Limiter).IsSameReferenceAs(lockProvider.GetLock(new TwoToTwelve()));
    }

    [Test]
    public async Task RunAsync_UnderAResizableBudget_AddsWorkersWhenTheLimitIsRaised()
    {
        // The budget starts with two slots. Every test stays in its body until four run at
        // once, which only happens once the raise has added workers: it would hang otherwise.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8));
        var twoRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fourRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, mostRunning = 0, executed = 0;

        var tests = Enumerable.Range(0, 12).Select(i => CreateTest($"test-{i}")).ToArray();

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, _) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref mostRunning, now);

            if (now >= 2)
            {
                twoRunning.TrySetResult();
            }

            if (now >= 4)
            {
                fourRunning.TrySetResult();
            }

            await fourRunning.Task;
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref executed);
        }, CancellationToken.None);

        try
        {
            await twoRunning.Task.WaitAsync(HangTimeout);
            await Assert.That(Volatile.Read(ref mostRunning)).IsEqualTo(2);

            limiter.SetLimit(4);

            await run.WaitAsync(HangTimeout);
        }
        finally
        {
            // Lets the tests go when something above failed, so none is left waiting.
            fourRunning.TrySetResult();
        }

        await Assert.That(executed).IsEqualTo(12);
        await Assert.That(mostRunning).IsEqualTo(4);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(4);
    }

    [Test]
    public async Task RunAsync_TestsQueuedBehindAWiderLimiter_CountAsWaitingForTheSessionLimit()
    {
        // A session-wide limit of 2 and a limiter that admits 8: the lane has two workers,
        // and the tests behind them wait for the session-wide limit. The limiter has places
        // free, so on its own count nothing would ever ask for a raise.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8));
        var lockProvider = new ParallelLimitLockProvider();
        var limiterLock = lockProvider.GetLock(new EightToTwelve());
        var trials = new AdaptiveLimiterTrials(lockProvider, new TUnit.Core.Logging.NullLogger());
        var twoRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;

        var tests = Enumerable.Range(0, 10).Select(i => CreateTest($"limited-{i}", new EightToTwelve())).ToArray();

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, cancellationToken) =>
        {
            await limiterLock.EnterAsync(cancellationToken);

            try
            {
                if (Interlocked.Increment(ref running) == 2)
                {
                    twoRunning.TrySetResult();
                }

                await release.Task;
            }
            finally
            {
                limiterLock.Exit(testFailed: false);
            }
        }, CancellationToken.None, lockProvider);

        try
        {
            await twoRunning.Task.WaitAsync(HangTimeout);

            await Assert.That(limiterLock.Backlog).IsEqualTo(8);
            await Assert.That(limiterLock.HasUnmetDemand).IsFalse();
            await Assert.That(trials.HasQueuedTestsWithFreePlaces()).IsTrue();
            await Assert.That(limiter.HasUnmetDemand(trials.HasQueuedTestsWithFreePlaces())).IsTrue();

            // With the limiter as full as the session-wide limit, the queued tests wait for
            // the limiter: a raise of the session-wide limit would start none of them, and
            // putting it back would use up the allowance the limiter's own raise needs.
            limiterLock.SetLimit(2);

            await Assert.That(limiterLock.HasUnmetDemand).IsTrue();
            await Assert.That(trials.HasQueuedTestsWithFreePlaces()).IsFalse();
            await Assert.That(limiter.HasUnmetDemand(trials.HasQueuedTestsWithFreePlaces())).IsFalse();
        }
        finally
        {
            release.TrySetResult();
        }

        await run.WaitAsync(HangTimeout);

        await Assert.That(limiter.Backlog).IsEqualTo(0);
        await Assert.That(limiterLock.Backlog).IsEqualTo(0);
    }

    [Test]
    public async Task RunAsync_UnderAResizableBudget_WorkersAddedByARaiseRunUnderTheContextTheLaneStartedIn()
    {
        // The raise comes from another thread, as adaptive parallelism's does. The tests its
        // workers start must see what the scheduler had set when it started the batch.
        var ambient = new AsyncLocal<string?>();
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8));
        var twoRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fourRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new System.Collections.Concurrent.ConcurrentBag<string?>();
        var running = 0;

        var tests = Enumerable.Range(0, 12).Select(i => CreateTest($"test-{i}")).ToArray();

        ambient.Value = "scheduler";

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, _) =>
        {
            seen.Add(ambient.Value);

            var now = Interlocked.Increment(ref running);

            if (now >= 2)
            {
                twoRunning.TrySetResult();
            }

            if (now >= 4)
            {
                fourRunning.TrySetResult();
            }

            await fourRunning.Task;
        }, CancellationToken.None);

        ambient.Value = "test";

        try
        {
            await twoRunning.Task.WaitAsync(HangTimeout);

            // A thread of its own, with a context that has nothing of the scheduler's.
            var raise = new Thread(() =>
            {
                ambient.Value = "controller";
                limiter.SetLimit(4);
            });

            using (ExecutionContext.SuppressFlow())
            {
                raise.Start();
            }

            raise.Join();

            await run.WaitAsync(HangTimeout);
        }
        finally
        {
            fourRunning.TrySetResult();
        }

        await Assert.That(seen.Count).IsEqualTo(12);
        await Assert.That(seen.All(value => value == "scheduler")).IsTrue();
    }

    [Test]
    public async Task RunAsync_UnderAResizableBudget_UsesASlotThatATestGaveBackToWaitForAnotherTest()
    {
        // Two slots, and the first two tests each wait for a test that runs elsewhere, as
        // one with [DependsOn] does: they give their slots back. With two workers for two
        // slots, both workers are waiting, and the lane's other tests could not start
        // although both slots are free.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8));
        var othersStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0, others = 0, executed = 0;

        var tests = Enumerable.Range(0, 8).Select(i => CreateTest($"test-{i}")).ToArray();

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (test, cancellationToken) =>
        {
            if (Interlocked.Increment(ref started) <= 2)
            {
                // What TestRunner does around a wait for a running dependency.
                test.HoldsParallelSlot = false;
                limiter.ReleaseWhileWaiting();
                limiter.BeginDependencyWait();

                try
                {
                    // The dependency finishes only once two other tests of the lane have
                    // started, which needs workers beyond the two that are waiting here.
                    await othersStarted.Task;
                }
                finally
                {
                    limiter.EndDependencyWait();
                    await limiter.WaitAsync(cancellationToken);
                    test.HoldsParallelSlot = true;
                }
            }
            else if (Interlocked.Increment(ref others) >= 2)
            {
                othersStarted.TrySetResult();
            }

            Interlocked.Increment(ref executed);
        }, CancellationToken.None);

        try
        {
            await run.WaitAsync(HangTimeout);
        }
        finally
        {
            othersStarted.TrySetResult();
        }

        await Assert.That(executed).IsEqualTo(8);
        await Assert.That(limiter.DependencyWaits).IsEqualTo(0);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
        await Assert.That(limiter.Backlog).IsEqualTo(0);
    }

    [Test]
    public async Task RunAsync_UnderAResizableBudget_RunsNoMoreTestsThanALoweredLimit()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 4, Minimum: 1, Maximum: 8));
        var fourRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lowered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var twoRunningAfterLowering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAfterLowering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, runningAfterLowering = 0, mostRunningAfterLowering = 0, executed = 0;

        var tests = Enumerable.Range(0, 40).Select(i => CreateTest($"test-{i}")).ToArray();

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, _) =>
        {
            if (!lowered.Task.IsCompleted)
            {
                // The first four fill the budget and stay until it has been lowered.
                if (Interlocked.Increment(ref running) == 4)
                {
                    fourRunning.TrySetResult();
                }

                await lowered.Task;
                Interlocked.Increment(ref executed);
                return;
            }

            var now = Interlocked.Increment(ref runningAfterLowering);
            InterlockedMax(ref mostRunningAfterLowering, now);

            if (now >= 2)
            {
                twoRunningAfterLowering.TrySetResult();
            }

            // Held in the body, so a third test that was admitted would run beside these.
            await releaseAfterLowering.Task;
            Interlocked.Decrement(ref runningAfterLowering);
            Interlocked.Increment(ref executed);
        }, CancellationToken.None);

        try
        {
            await fourRunning.Task.WaitAsync(HangTimeout);
            limiter.SetLimit(2);
            lowered.SetResult();

            // Two tests are held in their bodies, and the budget has nothing left to hand
            // out: no third can be admitted beside them, however long they stay.
            await twoRunningAfterLowering.Task.WaitAsync(HangTimeout);
            await Assert.That(limiter.HeldSlots).IsEqualTo(2);
            await Assert.That(limiter.AvailableSlots).IsEqualTo(0);
        }
        finally
        {
            lowered.TrySetResult();
            releaseAfterLowering.TrySetResult();
        }

        await run.WaitAsync(HangTimeout);

        await Assert.That(executed).IsEqualTo(40);
        await Assert.That(mostRunningAfterLowering).IsEqualTo(2);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
    }

    [Test]
    public async Task RunAsync_LaneOfAnAdaptiveLimiter_FollowsTheLimitersLimit()
    {
        var limiter = new MaxParallelismLimiter(() => 8);
        var lockProvider = new ParallelLimitLockProvider();
        var limiterLock = lockProvider.GetLock(new TwoToTwelve());
        var twoRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fiveRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, mostRunning = 0, executed = 0;

        var tests = Enumerable.Range(0, 15).Select(i => CreateTest($"adaptive-{i}", new TwoToTwelve())).ToArray();

        // What TestRunner does for each test: the limiter's place is taken inside the slot.
        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, cancellationToken) =>
        {
            await limiterLock.EnterAsync(cancellationToken);

            try
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref mostRunning, now);

                if (now >= 2)
                {
                    twoRunning.TrySetResult();
                }

                if (now >= 5)
                {
                    fiveRunning.TrySetResult();
                }

                await fiveRunning.Task;
                Interlocked.Decrement(ref running);
                Interlocked.Increment(ref executed);
            }
            finally
            {
                limiterLock.Exit(testFailed: false);
            }
        }, CancellationToken.None, lockProvider);

        try
        {
            await twoRunning.Task.WaitAsync(HangTimeout);
            await Assert.That(Volatile.Read(ref mostRunning)).IsEqualTo(2);

            // Five at once needs five workers: with the two it started with it would hang here.
            limiterLock.SetLimit(5);

            await run.WaitAsync(HangTimeout);
        }
        finally
        {
            // Lets the tests go when something above failed, so none is left waiting.
            fiveRunning.TrySetResult();
        }

        await Assert.That(executed).IsEqualTo(15);
        await Assert.That(mostRunning).IsEqualTo(5);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(8);
    }

    [Test]
    public async Task RunAsync_UnderAResizableBudget_RunsAsManyTestsAsBeforeAfterALimitThatWentDownAndCameBack()
    {
        // A lowering and the raise that undoes it, while every worker is inside a test: the
        // lane must end up with a worker for each slot again.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 4, Minimum: 1, Maximum: 8));
        var fourRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fourRunningAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, runningAfter = 0, executed = 0;

        var tests = Enumerable.Range(0, 20).Select(i => CreateTest($"test-{i}")).ToArray();

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, _) =>
        {
            if (!restored.Task.IsCompleted)
            {
                if (Interlocked.Increment(ref running) == 4)
                {
                    fourRunning.TrySetResult();
                }

                await restored.Task;
                Interlocked.Increment(ref executed);
                return;
            }

            if (Interlocked.Increment(ref runningAfter) >= 4)
            {
                fourRunningAgain.TrySetResult();
            }

            // Four at once needs four workers: with fewer it would hang here.
            await fourRunningAgain.Task;
            Interlocked.Increment(ref executed);
        }, CancellationToken.None);

        try
        {
            await fourRunning.Task.WaitAsync(HangTimeout);

            limiter.SetLimit(2);
            limiter.SetLimit(4);
            restored.SetResult();

            await run.WaitAsync(HangTimeout);
        }
        finally
        {
            restored.TrySetResult();
            fourRunningAgain.TrySetResult();
        }

        await Assert.That(executed).IsEqualTo(20);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(4);
    }

    [Test]
    public async Task RunAsync_UnderAResizableBudget_EndsCancelledAndReturnsEverySlot()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8));
        using var cancellation = new CancellationTokenSource();
        var twoRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, executed = 0;

        var tests = Enumerable.Range(0, 10).Select(i => CreateTest($"test-{i}")).ToArray();

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (_, _) =>
        {
            if (Interlocked.Increment(ref running) == 2)
            {
                twoRunning.TrySetResult();
            }

            await release.Task;
            Interlocked.Increment(ref executed);
        }, cancellation.Token);

        try
        {
            await twoRunning.Task.WaitAsync(HangTimeout);
        }
        finally
        {
            // Also when the two never got to run: no test is left waiting, and the lane
            // ends. It is waited for here as well, so a failure above does not leave it
            // running behind the test. The delay only bounds a hang.
            cancellation.Cancel();
            release.TrySetResult();

            using var bound = new CancellationTokenSource();
            await Task.WhenAny(run, Task.Delay(HangTimeout, bound.Token));
            bound.Cancel();
        }

        await Assert.That(async () => await run.WaitAsync(HangTimeout)).Throws<OperationCanceledException>();

        // The two that were running finished, and no other test started.
        await Assert.That(executed).IsEqualTo(2);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);

        // The tests that never started no longer count as waiting for the limit.
        await Assert.That(limiter.Backlog).IsEqualTo(0);
    }

    [Test]
    public async Task Split_GivesEachLimiterTypeItsOwnLane_InTheOrderGiven()
    {
        var unlimited1 = CreateTest("unlimited-1");
        var one1 = CreateTest("one-1", new LimitOfOne());
        var two1 = CreateTest("two-1", new LimitOfTwo());
        var unlimited2 = CreateTest("unlimited-2");
        var one2 = CreateTest("one-2", new LimitOfOne());
        var two2 = CreateTest("two-2", new LimitOfTwo());

        var lanes = ParallelLimiterLanes.Split([unlimited1, one1, two1, unlimited2, one2, two2], maxParallelism: 8);

        await Assert.That(lanes).IsNotNull();
        await Assert.That(lanes!.Count).IsEqualTo(3);

        await Assert.That(lanes[0].Workers).IsEqualTo(8);
        await Assert.That(lanes[0].Tests).IsEquivalentTo([unlimited1, unlimited2]);
        await Assert.That(lanes[0].Tests[0]).IsSameReferenceAs(unlimited1);

        await Assert.That(lanes[1].Workers).IsEqualTo(1);
        await Assert.That(lanes[1].Tests.Length).IsEqualTo(2);
        await Assert.That(lanes[1].Tests[0]).IsSameReferenceAs(one1);
        await Assert.That(lanes[1].Tests[1]).IsSameReferenceAs(one2);

        await Assert.That(lanes[2].Workers).IsEqualTo(2);
        await Assert.That(lanes[2].Tests.Length).IsEqualTo(2);
        await Assert.That(lanes[2].Tests[0]).IsSameReferenceAs(two1);
        await Assert.That(lanes[2].Tests[1]).IsSameReferenceAs(two2);
    }

    [Test]
    public async Task Split_PutsTheLaneOfTheFirstTestFirst()
    {
        // The tests arrive with the highest priority first, and the first lane is the first
        // to ask for a slot.
        var limited = CreateTest("limited", new LimitOfOne());
        var unlimited = CreateTest("unlimited");

        var lanes = ParallelLimiterLanes.Split([limited, unlimited], maxParallelism: 8);

        await Assert.That(lanes).IsNotNull();
        await Assert.That(lanes!.Count).IsEqualTo(2);
        await Assert.That(lanes[0].Tests[0]).IsSameReferenceAs(limited);
        await Assert.That(lanes[1].Tests[0]).IsSameReferenceAs(unlimited);
    }

    [Test]
    public async Task Split_WhenEveryTestSharesOneLimiter_ReturnsOneLaneWithTheLimit()
    {
        AbstractExecutableTest[] tests = [CreateTest("a", new LimitOfTwo()), CreateTest("b", new LimitOfTwo())];

        var lanes = ParallelLimiterLanes.Split(tests, maxParallelism: 8);

        await Assert.That(lanes).IsNotNull();
        await Assert.That(lanes!.Count).IsEqualTo(1);
        await Assert.That(lanes[0].Workers).IsEqualTo(2);
        await Assert.That(lanes[0].Tests.Length).IsEqualTo(2);
    }

    [Test]
    public async Task Split_LimitTheBudgetNeverReaches_NeedsNoLane()
    {
        AbstractExecutableTest[] tests = [CreateTest("a", new LimitOfTwo()), CreateTest("b")];

        await Assert.That(ParallelLimiterLanes.Split(tests, maxParallelism: 2)).IsNull();
    }

    [Test]
    public async Task Split_LimitThatIsNotPositiveOrThrows_StaysWithTheUnlimitedTests()
    {
        // TestRunner reports these limits as a failure of each test, so they must still reach it.
        var zero = CreateTest("zero", new LimitOfZero());
        var throwing = CreateTest("throwing", new ThrowingLimit());
        var one = CreateTest("one", new LimitOfOne());

        var lanes = ParallelLimiterLanes.Split([zero, throwing, one], maxParallelism: 8);

        await Assert.That(lanes).IsNotNull();
        await Assert.That(lanes!.Count).IsEqualTo(2);
        await Assert.That(lanes[0].Workers).IsEqualTo(8);
        await Assert.That(lanes[0].Tests.Length).IsEqualTo(2);
        await Assert.That(lanes[1].Workers).IsEqualTo(1);
        await Assert.That(lanes[1].Tests[0]).IsSameReferenceAs(one);
    }

    [Test]
    public async Task RunAsync_StartsAnUnlimitedTestWhileLimitedTestsFillTheQueue()
    {
        // Regression test for #7887. Four limited tests come first and the budget has two
        // slots. With one set of workers both slots went to limited tests, and the unlimited
        // test could not start until they finished. Here they never finish before it starts,
        // so that would hang.
        var limiter = new MaxParallelismLimiter(() => 2);
        var unlimitedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limitedRunning = 0;
        var mostLimitedRunning = 0;
        var executed = 0;

        var unlimited = CreateTest("unlimited");
        AbstractExecutableTest[] tests =
        [
            CreateTest("limited-1", new LimitOfOne()),
            CreateTest("limited-2", new LimitOfOne()),
            CreateTest("limited-3", new LimitOfOne()),
            CreateTest("limited-4", new LimitOfOne()),
            unlimited,
        ];

        var run = ParallelLimiterLanes.RunAsync(tests, limiter, async (test, _) =>
        {
            Interlocked.Increment(ref executed);

            if (ReferenceEquals(test, unlimited))
            {
                unlimitedStarted.SetResult();
                return;
            }

            var running = Interlocked.Increment(ref limitedRunning);
            InterlockedMax(ref mostLimitedRunning, running);
            await unlimitedStarted.Task;
            Interlocked.Decrement(ref limitedRunning);
        }, CancellationToken.None);

        await run.WaitAsync(HangTimeout);

        await Assert.That(executed).IsEqualTo(5);
        await Assert.That(mostLimitedRunning).IsEqualTo(1);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
    }

    [Test]
    public async Task RunAsync_NeverRunsMoreTestsThanTheBudget()
    {
        var limiter = new MaxParallelismLimiter(() => 3);
        var running = 0;
        var mostRunning = 0;
        var executed = 0;

        var tests = new List<AbstractExecutableTest>();
        for (var i = 0; i < 20; i++)
        {
            tests.Add(CreateTest($"unlimited-{i}"));
            tests.Add(CreateTest($"limited-{i}", new LimitOfTwo()));
        }

        var run = ParallelLimiterLanes.RunAsync(tests.ToArray(), limiter, async (_, _) =>
        {
            InterlockedMax(ref mostRunning, Interlocked.Increment(ref running));
            await Task.Yield();
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref executed);
        }, CancellationToken.None);

        await run.WaitAsync(HangTimeout);

        await Assert.That(executed).IsEqualTo(40);
        await Assert.That(mostRunning).IsLessThanOrEqualTo(3);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(3);
    }

    [Test]
    public async Task RunAsync_EachLaneReachesItsLimitAndGoesNoHigher()
    {
        var limiter = new MaxParallelismLimiter(() => 8);
        var twoAtOnce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int oneRunning = 0, mostOneRunning = 0, twoRunning = 0, mostTwoRunning = 0, executed = 0;

        var tests = new List<AbstractExecutableTest>();
        for (var i = 0; i < 6; i++)
        {
            tests.Add(CreateTest($"one-{i}", new LimitOfOne()));
            tests.Add(CreateTest($"two-{i}", new LimitOfTwo()));
            tests.Add(CreateTest($"unlimited-{i}"));
        }

        var run = ParallelLimiterLanes.RunAsync(tests.ToArray(), limiter, async (test, _) =>
        {
            switch (test.Context.ParallelLimiter)
            {
                case LimitOfOne:
                    InterlockedMax(ref mostOneRunning, Interlocked.Increment(ref oneRunning));
                    await Task.Yield();
                    Interlocked.Decrement(ref oneRunning);
                    break;

                case LimitOfTwo:
                    var running = Interlocked.Increment(ref twoRunning);
                    InterlockedMax(ref mostTwoRunning, running);

                    if (running == 2)
                    {
                        twoAtOnce.TrySetResult();
                    }

                    // Stays in the body until a second test of the lane runs beside it.
                    await twoAtOnce.Task;
                    Interlocked.Decrement(ref twoRunning);
                    break;
            }

            Interlocked.Increment(ref executed);
        }, CancellationToken.None);

        await run.WaitAsync(HangTimeout);

        await Assert.That(executed).IsEqualTo(18);
        await Assert.That(mostOneRunning).IsEqualTo(1);
        await Assert.That(mostTwoRunning).IsEqualTo(2);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(8);
    }

    [Test]
    public async Task WaitForSlotAsync_OnlyOneWorkerOfALaneWaitsForASlotAtATime()
    {
        // Every slot is taken. Five workers of a wide lane ask for one, then the single
        // worker of a narrow lane does.
        var limiter = new MaxParallelismLimiter(() => 1);
        await limiter.WaitAsync(CancellationToken.None);

        using var wideTurn = new SemaphoreSlim(1, 1);
        using var narrowTurn = new SemaphoreSlim(1, 1);

        var wide = new Task[5];
        for (var i = 0; i < wide.Length; i++)
        {
            wide[i] = ParallelLimiterLanes.WaitForSlotAsync(limiter, wideTurn, CancellationToken.None);
        }

        var narrow = ParallelLimiterLanes.WaitForSlotAsync(limiter, narrowTurn, CancellationToken.None);

        // The first slot goes to the wide lane's first worker, and the second to the narrow
        // lane: it would hang here if all five wide workers were ahead of it.
        limiter.Release();
        await wide[0].WaitAsync(HangTimeout);
        limiter.Release();
        await narrow.WaitAsync(HangTimeout);

        // No slot is free, so the other four are still waiting.
        await Assert.That(wide.Count(x => x.IsCompleted)).IsEqualTo(1);

        // Each of them takes the next slot in turn.
        for (var i = 1; i < wide.Length; i++)
        {
            limiter.Release();
            await wide[i].WaitAsync(HangTimeout);
        }
    }

    // Tests that gave their slot back return together when the fixture they waited for is ready.
    [Test]
    public async Task TakeSlotAgainAsync_OnlyOneTestOfALaneWaitsForASlotAtATime()
    {
        var limiter = new MaxParallelismLimiter(() => 1);
        await limiter.WaitAsync(CancellationToken.None);
        using var turn = new SemaphoreSlim(1, 1);

        var returning = new Task[5];
        for (var i = 0; i < returning.Length; i++)
        {
            var test = CreateTest($"returning-{i}");
            test.SlotTurn = turn;
            returning[i] = limiter.TakeSlotAgainAsync(test, CancellationToken.None, observeSlotWait: null).AsTask();
        }

        var keyed = limiter.WaitAsync(CancellationToken.None);

        // The keyed test would hang here if all five returning tests were ahead of it.
        limiter.Release();
        await returning[0].WaitAsync(HangTimeout);
        limiter.Release();
        await keyed.WaitAsync(HangTimeout);
        await Assert.That(returning.Count(x => x.IsCompleted)).IsEqualTo(1);

        for (var i = 1; i < returning.Length; i++)
        {
            limiter.Release();
            await returning[i].WaitAsync(HangTimeout);
        }
    }

    // Without a turn, the test above says nothing about what a run does.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_GivesTheTestsOfALaneOneTurn(bool withLimitedLane)
    {
        var limiter = new MaxParallelismLimiter(() => 2);
        var unlimited = Enumerable.Range(0, 4).Select(i => CreateTest($"unlimited-{i}")).ToArray();
        var limited = withLimitedLane
            ? Enumerable.Range(0, 4).Select(i => CreateTest($"limited-{i}", new LimitOfOne())).ToArray()
            : [];

        await ParallelLimiterLanes.RunAsync([.. unlimited, .. limited], limiter, (_, _) => default, CancellationToken.None).WaitAsync(HangTimeout);

        await Assert.That(unlimited[0].SlotTurn).IsNotNull();
        await Assert.That(unlimited.Select(test => test.SlotTurn).Distinct().Count()).IsEqualTo(1);

        if (withLimitedLane)
        {
            await Assert.That(limited[0].SlotTurn).IsNotNull();
            await Assert.That(limited.Select(test => test.SlotTurn).Distinct().Count()).IsEqualTo(1);
            await Assert.That(limited[0].SlotTurn).IsNotSameReferenceAs(unlimited[0].SlotTurn);
        }
    }

    [Test]
    public async Task RunAsync_WaitsOfOtherTests_AddNoWorkersBeyondTheLanesOwnLimit()
    {
        var limiter = new MaxParallelismLimiter(() => 8);
        var running = 0;
        var mostRunning = 0;

        // Tests of another lane that wait for a shared fixture.
        for (var i = 0; i < 50; i++)
        {
            limiter.BeginDependencyWait();
        }

        // The callback does not enter the limiter, so the tests that run at once are the
        // workers of the lane that hold a slot.
        var tests = Enumerable.Range(0, 200).Select(i => CreateTest($"limited-{i}", new LimitOfOne())).ToArray();
        await ParallelLimiterLanes.RunAsync(tests, limiter, async (_, _) =>
        {
            InterlockedMax(ref mostRunning, Interlocked.Increment(ref running));
            await Task.Yield();
            Interlocked.Decrement(ref running);
        }, CancellationToken.None, new ParallelLimitLockProvider()).WaitAsync(HangTimeout);

        await Assert.That(mostRunning).IsEqualTo(1);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(8);
    }

    // The dependency runs in another flow and ends only once the independent test has run.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_TestThatWaitsForADependencyBeforeItsLimiter_LeavesItsPlaceToTheNext(bool resizable)
    {
        var limiter = new MaxParallelismLimiter(() => resizable ? new ParallelismLimits(4, 1, 8) : ParallelismLimits.Fixed(4));
        var lockProvider = new ParallelLimitLockProvider();
        var dependencyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var independentRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dependency = CreateTest("dependency");
        var dependent = TestRunnerTests.CreateTest("dependent", [dependency]);
        dependent.Context.ParallelLimiter = new LimitOfOne();
        var independent = CreateTest("independent", new LimitOfOne());
        TestScheduler.MarkDependencyRelatedTestsForExecutionDedup([dependency, dependent, independent]);

        var runner = CreateRunner(async test =>
        {
            if (ReferenceEquals(test, dependency))
            {
                dependencyStarted.TrySetResult();
                await independentRan.Task;
            }
            else if (ReferenceEquals(test, independent))
            {
                independentRan.TrySetResult();
            }

            test.SetResult(TestState.Passed);
        }, limiter, lockProvider);

        var running = runner.ExecuteTestAsync(dependency, CancellationToken.None).AsTask();
        await dependencyStarted.Task.WaitAsync(HangTimeout);
        var run = ParallelLimiterLanes.RunAsync([dependent, independent], limiter,
            (test, token) => runner.ExecuteTestAsync(test, slotOwner: test, token), CancellationToken.None, lockProvider);

        try
        {
            await independentRan.Task.WaitAsync(HangTimeout);
        }
        finally
        {
            independentRan.TrySetResult();
        }

        await Task.WhenAll(running, run).WaitAsync(HangTimeout);
        await Assert.That(dependent.State).IsEqualTo(TestState.Passed);
        await Assert.That(limiter.DependencyWaits).IsEqualTo(0);
        await Assert.That(dependent.LaneWaitsBeforeLimiter!.Value).IsEqualTo(0);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(4);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value
               && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    private static TestRunner CreateRunner(Func<AbstractExecutableTest, Task> body, MaxParallelismLimiter limiter, ParallelLimitLockProvider lockProvider)
        => new(new DelegateCoordinator(body), isFailFastEnabled: false, new CancellationTokenSource(),
            ConstraintKeySchedulerTests.CreateQuietLogger(), new ObjectTracker(new(), GlobalContext.Current.Disposer),
            lockProvider, new NotInParallelLock(), limiter);

    private sealed class DelegateCoordinator(Func<AbstractExecutableTest, Task> body) : ITestCoordinator
    {
        public ValueTask ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken) => new(body(test));
    }

    private static AbstractExecutableTest CreateTest(string testId, IParallelLimit? parallelLimiter = null)
    {
        var test = TestRunnerTests.CreateTest(testId);
        test.Context.ParallelLimiter = parallelLimiter;
        return test;
    }

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
    private sealed class TwoToTwelve : IAdaptiveParallelLimit
    {
        public int Limit => 2;
        public int MinimumLimit => 1;
        public int MaximumLimit => 12;
    }

    private sealed class EightToTwelve : IAdaptiveParallelLimit
    {
        public int Limit => 8;
        public int MinimumLimit => 1;
        public int MaximumLimit => 12;
    }
#pragma warning restore TUNITEXP001

    private sealed class LimitOfOne : IParallelLimit
    {
        public int Limit => 1;
    }

    private sealed class LimitOfTwo : IParallelLimit
    {
        public int Limit => 2;
    }

    private sealed class LimitOfZero : IParallelLimit
    {
        public int Limit => 0;
    }

    private sealed class ThrowingLimit : IParallelLimit
    {
        public int Limit => throw new InvalidOperationException("No limit available");
    }
}
