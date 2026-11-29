using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class ParallelLimiterLanesTests
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    [Test]
    public async Task Split_WithoutLimiters_ReturnsNoLanes()
    {
        AbstractExecutableTest[] tests = [CreateTest("a"), CreateTest("b")];

        await Assert.That(ParallelLimiterLanes.Split(tests, maxParallelism: 8)).IsNull();
    }

    [Test]
    [Arguments(32, 12)]
    // The limit can reach the budget, and can come down below it later, so it still gets a lane.
    [Arguments(8, 8)]
    public async Task Split_GivesAnAdaptiveLimiterWorkersForItsHighestLimit(int maxParallelism, int expectedWorkers)
    {
        var unlimited = CreateTest("unlimited");
        var adaptive1 = CreateTest("adaptive-1", new TwoToTwelve());
        var adaptive2 = CreateTest("adaptive-2", new TwoToTwelve());

        var lanes = ParallelLimiterLanes.Split([unlimited, adaptive1, adaptive2], maxParallelism);

        await Assert.That(lanes).IsNotNull();
        await Assert.That(lanes!.Count).IsEqualTo(2);
        await Assert.That(lanes[1].Workers).IsEqualTo(expectedWorkers);
        await Assert.That(lanes[1].Tests.Length).IsEqualTo(2);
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

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value
               && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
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
