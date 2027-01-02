using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class MaxParallelismLimiterTests
{
    [Test]
    public async Task Keyed_Admission_Respects_Order_And_Alternates_With_Older_Waiters()
    {
        var slots = new TUnit.Core.ResizableSemaphore(1, 2, resizable: true);
        var queue = new KeyedSlotQueue(slots);
        var token = CancellationToken.None;
        await queue.WaitAsync(default, 0, token);
        var ordinary = queue.WaitAsync(default, 0, token);
        var shorterChain = queue.WaitAsync(default, 3, token);
        var longerChain = queue.WaitAsync(default, 9, token);
        var laterOrder = queue.WaitAsync(new TestPriority(default, 1), 20, token);
        using var cancel = new CancellationTokenSource();
        var cancelled = queue.WaitAsync(default, 30, cancel.Token);
        cancel.Cancel();

        slots.Release();
        await longerChain.WaitAsync(TimeSpan.FromMinutes(1));
        await Assert.That(ordinary.IsCompleted).IsFalse();
        slots.Release();
        await ordinary.WaitAsync(TimeSpan.FromMinutes(1));
        await Assert.That(laterOrder.IsCompleted).IsFalse();
        slots.SetLimit(2);
        await shorterChain.WaitAsync(TimeSpan.FromMinutes(1));
        slots.Release();
        await laterOrder.WaitAsync(TimeSpan.FromMinutes(1));
        await Assert.That(() => cancelled).ThrowsExactly<TaskCanceledException>();
        slots.Release();
        slots.Release();
        await Assert.That(slots.AvailableSlots).IsEqualTo(2);
    }

    [Test]
    public async Task TakeSlotAgain_KeepsTheRankOfALongKeyedChain()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(1, 1, 2) { PreferKeyedChains = true });
        limiter.EnableKeyedAdmission();
        await limiter.WaitAsync(CancellationToken.None);

        var older = limiter.WaitAsync(CancellationToken.None, TestRunnerTests.CreateTest("older"));
        var chained = TestRunnerTests.CreateTest("chained");
        chained.SlotBacklog = 9;
        var returning = limiter.TakeSlotAgainAsync(chained, CancellationToken.None, observeSlotWait: null).AsTask();

        limiter.Release();
        await returning.WaitAsync(TimeSpan.FromMinutes(1));
        await Assert.That(older.IsCompleted).IsFalse();

        limiter.Release();
        await older.WaitAsync(TimeSpan.FromMinutes(1));
    }

    private static MaxParallelismLimiter CreateAdaptive(int initial = 2, int minimum = 1, int maximum = 8)
        => new(() => new ParallelismLimits(initial, minimum, maximum));

    [Test]
    public async Task Fixed_Limiter_Admits_Up_To_Its_Maximum()
    {
        var limiter = new MaxParallelismLimiter(() => 2);

        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);
        var third = limiter.WaitAsync(CancellationToken.None);

        await Assert.That(limiter.Limits.IsAdaptive).IsFalse();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(0);
        await Assert.That(third.IsCompleted).IsFalse();

        limiter.Release();
        await third;

        // Only an adaptive budget counts releases: a fixed one does no more than before.
        await Assert.That(limiter.ReleasedSlots).IsEqualTo(0);
    }

    [Test]
    public async Task Adaptive_Limiter_Counts_Released_Slots()
    {
        var limiter = CreateAdaptive();
        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);

        limiter.Release();
        limiter.Release();

        await Assert.That(limiter.ReleasedSlots).IsEqualTo(2);
    }

    [Test]
    public async Task Set_Limit_Says_Whether_It_Changed_The_Slots_And_What_They_Were()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));

        await Assert.That(limiter.SetLimit(12, expectedSlotChanges: null, out var previous, out var changed)).IsEqualTo(12);
        await Assert.That(previous).IsEqualTo(8);
        await Assert.That(changed).IsTrue();

        // Another process joins the shared budget, and this one's part takes the limit to 4.
        limiter.SetShare(4);

        // The policy, which has not seen that yet, asks for the 4 the limit is already at.
        // The change was the budget's: counted as this call's, the controller would never
        // tell the policy that its limit was set from elsewhere.
        await Assert.That(limiter.SetLimit(4, expectedSlotChanges: null, out previous, out changed)).IsEqualTo(4);
        await Assert.That(previous).IsEqualTo(4);
        await Assert.That(changed).IsFalse();
    }

    [Test]
    public async Task A_Limit_Decided_Before_A_Share_Shrank_Does_Not_Undo_The_Share()
    {
        // Process A decides a raise from 40 to 60 in the sample in which process B joins the
        // budget and A's part drops to 20. Applied all the same, the raise would leave A at
        // 60 while B runs its part too.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 40, Minimum: 10, Maximum: 160, SharedBudget: 40));
        var (decidedUnder, _) = limiter.ReadSlots();

        limiter.SetShare(20);

        await Assert.That(limiter.SetLimit(60, decidedUnder, out var previous, out var changed)).IsEqualTo(20);
        await Assert.That(previous).IsEqualTo(20);
        await Assert.That(changed).IsFalse();
        await Assert.That(limiter.CurrentLimit).IsEqualTo(20);

        // Decided with the share known, the raise is applied.
        var (known, _) = limiter.ReadSlots();

        await Assert.That(limiter.SetLimit(30, known, out _, out changed)).IsEqualTo(30);
        await Assert.That(changed).IsTrue();
    }

    [Test]
    public async Task Leaving_A_Shared_Budget_Gives_An_Adaptive_Limit_Its_Starting_Limit_Back()
    {
        // The budget's thread failed after this process had come down to its part. Nothing
        // else raises the limit when adaptive parallelism is not running yet.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 16, Minimum: 4, Maximum: 64, SharedBudget: 16));

        await Assert.That(limiter.SetShare(4)).IsEqualTo(4);
        await Assert.That(limiter.ClearShare()).IsEqualTo(16);

        // A limit the policy had already taken above the start stays where it is.
        limiter.SetLimit(24);
        limiter.SetShare(32);
        await Assert.That(limiter.ClearShare()).IsEqualTo(24);

        // And a share that comes later is applied as before.
        await Assert.That(limiter.SetShare(8)).IsEqualTo(8);
    }

    [Test]
    public async Task An_Adaptive_Limit_That_Nothing_Has_Moved_Follows_Its_Share_Back_Up()
    {
        // Budget 8: a second process joins, then exits. Adaptive parallelism may not be
        // running, or may be held back by CPUs the other process kept busy, so the limit
        // does not wait for it to return.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));

        await Assert.That(limiter.SetShare(4)).IsEqualTo(4);
        await Assert.That(limiter.SetShare(8)).IsEqualTo(8);

        // No further than the limit the run starts at: beyond it is the policy's to decide.
        await Assert.That(limiter.SetShare(4)).IsEqualTo(4);
        await Assert.That(limiter.SetShare(100)).IsEqualTo(8);

        // A limit the policy has moved away from the share is left to the policy.
        limiter.SetShare(4);
        limiter.SetLimit(3);
        await Assert.That(limiter.SetShare(8)).IsEqualTo(3);
    }

    [Test]
    public async Task A_Share_That_Grows_Does_Not_Undo_A_Lowering_To_The_Same_Number()
    {
        // Part 6, and adaptive parallelism has the limit at 8. It lowers the limit to 6 for
        // saturated CPUs, which happens to be the part. Another process leaves and the part
        // becomes 8: the limit is adaptive parallelism's, and the CPUs are still saturated.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 16, Minimum: 2, Maximum: 64, SharedBudget: 16));

        limiter.SetShare(6);
        limiter.SetLimit(8);
        limiter.SetLimit(6);

        await Assert.That(limiter.SetShare(8)).IsEqualTo(6);
    }

    [Test]
    public async Task The_Fallback_After_An_Error_Stays_Within_This_Process_Share()
    {
        // Three processes share a budget of 8, and each has a part of 2. When adaptive
        // parallelism stops in one of them, it must not go back to 16 tests.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 16, Minimum: 1, Maximum: 64, SharedBudget: 8));

        await Assert.That(limiter.FallbackLimit).IsEqualTo(16);

        limiter.SetShare(2);
        await Assert.That(limiter.FallbackLimit).IsEqualTo(2);

        limiter.ClearShare();
        await Assert.That(limiter.FallbackLimit).IsEqualTo(16);
    }

    [Test]
    public async Task A_Limit_That_Fell_Back_After_An_Error_Follows_Its_Share_Up_Again()
    {
        // Starting limit 8, part 4. Adaptive parallelism stops after an error and sets the
        // fallback of 4. When the other process finishes, the part is 8 again, and nothing
        // else would give this process the slots back.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));

        limiter.SetShare(4);
        limiter.SetLimit(6);
        limiter.SetLimit(limiter.FallbackLimit);

        // Set by adaptive parallelism, so on its own it would stay.
        await Assert.That(limiter.CurrentLimit).IsEqualTo(4);

        limiter.FollowShare();

        await Assert.That(limiter.SetShare(8)).IsEqualTo(8);
    }

    [Test]
    public async Task Leaving_A_Shared_Budget_Takes_The_Ceiling_Off_A_Fixed_Limit()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(8, 8, 8, SharedBudget: 8));

        await Assert.That(limiter.SetShare(4)).IsEqualTo(4);
        await Assert.That(limiter.ClearShare()).IsEqualTo(8);
    }

    [Test]
    public async Task A_Full_Budget_That_No_Test_Waits_For_Has_No_Unmet_Demand()
    {
        // Every slot is held, by the last tests there are: a higher limit would start
        // nothing, so the budget is not what holds tests back and no reason is charged to it.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 2, Minimum: 1, Maximum: 8));

        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);

        await Assert.That(limiter.AvailableSlots).IsEqualTo(0);
        await Assert.That(limiter.HasUnmetDemand()).IsFalse();

        // A test queued behind the budget's workers is one it holds back.
        limiter.AddBacklog(1);
        await Assert.That(limiter.HasUnmetDemand()).IsTrue();
        limiter.AddBacklog(-1);

        // And so is one that waits for a slot.
        var waiting = limiter.WaitAsync(CancellationToken.None);
        var counted = limiter.BeginWait(waiting);

        await Assert.That(counted).IsTrue();
        await Assert.That(limiter.Waiting).IsEqualTo(1);
        await Assert.That(limiter.HasUnmetDemand()).IsTrue();

        limiter.Release();
        await waiting;
        limiter.EndWait(counted);

        await Assert.That(limiter.Waiting).IsEqualTo(0);
        await Assert.That(limiter.HasUnmetDemand()).IsFalse();

        // A wait that does not have to queue is not counted.
        limiter.Release();
        var immediate = limiter.WaitAsync(CancellationToken.None);

        await Assert.That(limiter.BeginWait(immediate)).IsFalse();
        await Assert.That(limiter.Waiting).IsEqualTo(0);
    }

    [Test]
    public async Task Slots_And_Their_Change_Count_Are_Read_Together()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32));

        await Assert.That(limiter.ReadSlots()).IsEqualTo((0L, 8));

        limiter.SetLimit(12);
        limiter.SetLimit(12);
        limiter.SetLimit(6);

        await Assert.That(limiter.ReadSlots()).IsEqualTo((2L, 6));
    }

    [Test]
    public async Task Fixed_Limiter_Cannot_Be_Resized()
    {
        var limiter = new MaxParallelismLimiter(() => 2);

        await Assert.That(limiter.SetLimit(10)).IsEqualTo(2);
        await Assert.That(limiter.SetLimit(1)).IsEqualTo(2);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
    }

    [Test]
    public async Task Adaptive_Limiter_Starts_At_Its_Initial_Limit()
    {
        var limiter = CreateAdaptive();

        await Assert.That(limiter.CurrentLimit).IsEqualTo(2);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
        await Assert.That(limiter.MaxParallelism).IsEqualTo(8);
    }

    [Test]
    public async Task Raising_The_Limit_Admits_Waiting_Tests()
    {
        var limiter = CreateAdaptive();
        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);
        var third = limiter.WaitAsync(CancellationToken.None);
        var fourth = limiter.WaitAsync(CancellationToken.None);

        await Assert.That(limiter.SetLimit(3)).IsEqualTo(3);

        await third;
        await Assert.That(fourth.IsCompleted).IsFalse();
    }

    [Test]
    public async Task Lowering_The_Limit_Takes_Free_Slots_At_Once()
    {
        var limiter = CreateAdaptive(initial: 4);

        limiter.SetLimit(1);

        await Assert.That(limiter.CurrentLimit).IsEqualTo(1);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(1);
    }

    [Test]
    public async Task Lowering_The_Limit_Takes_Held_Slots_As_Tests_Finish()
    {
        var limiter = CreateAdaptive(initial: 3);
        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);
        var waiting = limiter.WaitAsync(CancellationToken.None);

        limiter.SetLimit(1);

        // Two of the three running tests give their slots up; the third hands its slot on.
        limiter.Release();
        limiter.Release();
        await Assert.That(waiting.IsCompleted).IsFalse();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(0);

        limiter.Release();
        await waiting;
    }

    [Test]
    public async Task Raising_The_Limit_Again_Keeps_Slots_That_Were_About_To_Be_Taken()
    {
        var limiter = CreateAdaptive(initial: 3);
        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);
        await limiter.WaitAsync(CancellationToken.None);

        limiter.SetLimit(1);
        limiter.SetLimit(3);

        limiter.Release();
        limiter.Release();
        limiter.Release();

        await Assert.That(limiter.AvailableSlots).IsEqualTo(3);
    }

    [Test]
    public async Task Limit_Is_Clamped_To_Its_Bounds()
    {
        var limiter = CreateAdaptive(initial: 4, minimum: 2, maximum: 8);

        await Assert.That(limiter.SetLimit(100)).IsEqualTo(8);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(8);

        await Assert.That(limiter.SetLimit(0)).IsEqualTo(2);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
    }

    [Test]
    public async Task Concurrent_Resizes_Never_Admit_More_Tests_Than_The_Maximum()
    {
        const int maximum = 8;
        var limiter = CreateAdaptive(initial: 4, minimum: 1, maximum: maximum);
        var running = 0;
        var mostRunning = 0;
        using var stop = new CancellationTokenSource();

        // A lost slot would leave a worker waiting forever; fail the test instead.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));

        var resizer = Task.Run(() =>
        {
            var random = new Random(7871);
            while (!stop.IsCancellationRequested)
            {
                limiter.SetLimit(random.Next(1, maximum + 1));
            }
        });

        var tests = Enumerable.Range(0, 32).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 500; i++)
            {
                await limiter.WaitAsync(timeout.Token);
                try
                {
                    var now = Interlocked.Increment(ref running);
                    InterlockedMax(ref mostRunning, now);
                    await Task.Yield();
                }
                finally
                {
                    Interlocked.Decrement(ref running);
                    limiter.Release();
                }
            }
        })).ToArray();

        try
        {
            await Task.WhenAll(tests);
        }
        finally
        {
            stop.Cancel();
            await resizer;
        }

        await Assert.That(mostRunning).IsLessThanOrEqualTo(maximum);

        // With nothing running, every slot of the final limit is free again.
        var limit = limiter.SetLimit(maximum);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(limit);
    }

    private static void InterlockedMax(ref int location, int value)
    {
        int current;
        while ((current = Volatile.Read(ref location)) < value
               && Interlocked.CompareExchange(ref location, value, current) != current)
        {
        }
    }
}
