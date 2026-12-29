using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

/// <summary>
/// Queue order for <c>[NotInParallel("key")]</c>. These drive <see cref="ConstraintKeyGate"/>
/// directly through its synchronous entry points, so no assertion depends on timing.
/// </summary>
public class ConstraintKeyGateTests
{
    private static ConstraintKeyGate CreateGate(bool observed)
    {
        var limiter = new MaxParallelismLimiter(() => 16);
        limiter.Activity.IsObserved = observed;

        return new ConstraintKeyGate(limiter);
    }

    private static WaitingTest Waiter(string testId, params string[] keys) => new()
    {
        TestId = testId,
        ConstraintKeys = keys,
        StartSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
        Priority = 0
    };

    private static string[] Started(List<WaitingTest>? started)
        => started?.Select(test => test.TestId).ToArray() ?? [];

    // A release considers every waiter on the released keys while the run is observed, and
    // only each key's earliest waiter otherwise. Both must admit the same tests.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Release_StartsTheWaitersForOneKeyInQueueOrder(bool observed)
    {
        var gate = CreateGate(observed);
        await Assert.That(gate.TryTakeOrQueue(Waiter("holder", "k"))).IsTrue();

        var first = Waiter("first", "k");
        var second = Waiter("second", "k");
        var third = Waiter("third", "k");

        await Assert.That(gate.TryTakeOrQueue(first)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(second)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(third)).IsFalse();

        // Each release hands the key to exactly one waiter, and never out of order.
        await Assert.That(Started(gate.Release(["k"]))).IsEquivalentTo(new[] { "first" });
        await Assert.That(Started(gate.Release(["k"]))).IsEquivalentTo(new[] { "second" });
        await Assert.That(Started(gate.Release(["k"]))).IsEquivalentTo(new[] { "third" });
        await Assert.That(gate.Waiting.Count).IsEqualTo(0);
    }

    // A release considers every waiter on the released keys while the run is observed, and
    // only each key's earliest waiter otherwise. Both must admit the same tests.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Release_DoesNotLetALaterWaiterOvertakeAnEarlierOneSharingAKey(bool observed)
    {
        var gate = CreateGate(observed);
        await Assert.That(gate.TryTakeOrQueue(Waiter("holder", "first-key", "second-key"))).IsTrue();

        var both = Waiter("both", "first-key", "second-key");
        var one = Waiter("one", "first-key");

        await Assert.That(gate.TryTakeOrQueue(both)).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(one)).IsFalse();

        // "both" queued first and still wants second-key, so neither may start yet: starting
        // "one" would hand it first-key ahead of the test that asked for it earlier.
        await Assert.That(Started(gate.Release(["first-key"]))).IsEmpty();
        await Assert.That(Started(gate.Release(["second-key"]))).IsEquivalentTo(new[] { "both" });
        await Assert.That(gate.Waiting.Count).IsEqualTo(1);
    }

    // A release considers every waiter on the released keys while the run is observed, and
    // only each key's earliest waiter otherwise. Both must admit the same tests.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Release_StartsEveryWaiterWhoseKeysAreAllFree(bool observed)
    {
        var gate = CreateGate(observed);
        await Assert.That(gate.TryTakeOrQueue(Waiter("holder", "first-key", "second-key"))).IsTrue();

        await Assert.That(gate.TryTakeOrQueue(Waiter("one", "first-key"))).IsFalse();
        await Assert.That(gate.TryTakeOrQueue(Waiter("two", "second-key"))).IsFalse();

        await Assert.That(Started(gate.Release(["first-key", "second-key"])))
            .IsEquivalentTo(new[] { "one", "two" });
    }

    // A release considers every waiter on the released keys while the run is observed, and
    // only each key's earliest waiter otherwise. Both must admit the same tests.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Release_SkipsAWaiterThatStillHoldsALockedKeyAndLeavesItQueued(bool observed)
    {
        var gate = CreateGate(observed);
        await Assert.That(gate.TryTakeOrQueue(Waiter("holder", "first-key"))).IsTrue();
        await Assert.That(gate.TryTakeOrQueue(Waiter("other-holder", "second-key"))).IsTrue();

        await Assert.That(gate.TryTakeOrQueue(Waiter("both", "first-key", "second-key"))).IsFalse();

        await Assert.That(Started(gate.Release(["first-key"]))).IsEmpty();
        await Assert.That(gate.Waiting.Count).IsEqualTo(1);

        await Assert.That(Started(gate.Release(["second-key"]))).IsEquivalentTo(new[] { "both" });
    }

    // A release considers every waiter on the released keys while the run is observed, and
    // only each key's earliest waiter otherwise. Both must admit the same tests.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Release_StartsTheNextWaiterAfterTheEarliestOneIsCancelled(bool observed)
    {
        var gate = CreateGate(observed);
        await Assert.That(gate.TryTakeOrQueue(Waiter("holder", "k"))).IsTrue();

        using var cancellation = new CancellationTokenSource();

        // TakeAsync queues synchronously before its first await, so the queue order is fixed here.
        var cancelled = gate.TakeAsync("cancelled", ["k"], priority: 0, cancellation.Token);
        var next = Waiter("next", "k");
        await Assert.That(gate.TryTakeOrQueue(next)).IsFalse();
        await Assert.That(gate.Waiting.Count).IsEqualTo(2);

        await cancellation.CancelAsync();

        await Assert.That(async () => await cancelled).Throws<OperationCanceledException>();
        await Assert.That(gate.Waiting.Count).IsEqualTo(1);

        await Assert.That(Started(gate.Release(["k"]))).IsEquivalentTo(new[] { "next" });
    }

    // The engine assigns each waiter a unique Sequence under the gate's lock, so no path in
    // the engine produces two live waiters that share one. The index must not depend on that:
    // its per-key sets match by comparer, and a comparer that called two waiters equal would
    // silently drop one from its key's queue and later delete the survivor. The IndexOrder
    // tiebreak makes the order total, and this is the direct test of it - a shared Sequence
    // can only be set up against WaitingTestIndex itself.
    [Test]
    public async Task TwoWaitersSharingASequence_AreBothIndexed_AndRemovingOneKeepsTheOther()
    {
        var index = new WaitingTestIndex();
        var first = Waiter("first", "k");
        var second = Waiter("second", "k");
        first.Sequence = 7;
        second.Sequence = 7;

        index.Add(first);
        index.Add(second);

        await Assert.That(index.Count).IsEqualTo(2);
        await Assert.That(index.HasWaiterFor("k")).IsTrue();
        await Assert.That(index.EarliestWaiterFor("k")).IsSameReferenceAs(first);

        index.Remove(first);

        await Assert.That(index.Count).IsEqualTo(1);
        await Assert.That(index.HasWaiterFor("k")).IsTrue();
        await Assert.That(index.EarliestWaiterFor("k")).IsSameReferenceAs(second);

        index.Remove(second);

        await Assert.That(index.Count).IsEqualTo(0);
        await Assert.That(index.HasWaiterFor("k")).IsFalse();
    }
}
