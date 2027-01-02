using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using static TUnit.UnitTests.SchedulingTestSupport;

namespace TUnit.UnitTests;

/// <summary>
/// The scheduler's rules, one scenario per rule: which tests may run together, in what order
/// they start, and that a test never holds a resource while it waits.
/// </summary>
/// <remarks>
/// Tests that must be running at the same time wait for each other's start signal; tests that
/// must not overlap are checked after the run from the recorded start and end order. Nothing
/// here depends on timing.
/// </remarks>
public class TestDispatcherTests
{
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    private static NotInParallelConstraint Keyed(params string[] keys) => new(keys);

    private static NotInParallelConstraint KeyedInOrder(int order, params string[] keys) => new(keys) { Order = order };

    private static ParallelGroupConstraint Group(string name, int order = 0) => new(name, order);

    // ---------------------------------------------------------------- dependencies

    [Test]
    [Arguments(false, false, TestState.Passed)]
    [Arguments(true, false, TestState.Skipped)]
    [Arguments(true, true, TestState.Passed)]
    public async Task Dependent_StartsAfterItsDependency_AndIsSkippedOnlyWhenItFailedWithoutProceedOnFailure(
        bool dependencyFails, bool proceedOnFailure, TestState expected)
    {
        var harness = new DispatcherHarness();
        var dependency = CreateTest("dependency");
        var dependent = CreateTest("dependent");
        dependent.Dependencies = [CreateResolvedDependency(dependency, proceedOnFailure)];
        if (dependencyFails)
        {
            harness.Coordinator.Fail(dependency);
        }

        // Listed first, so only the dependency edge can hold it back.
        await harness.RunAsync([dependent, dependency]);

        await Assert.That(dependent.State).IsEqualTo(expected);
        await Assert.That(harness.Coordinator.StartOrder).IsEquivalentTo(["dependency", "dependent"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(harness.Coordinator.Overlapped(dependency, dependent)).IsFalse();
        if (expected == TestState.Skipped)
        {
            await Assert.That(dependent.Context.SkipReason).IsEqualTo("Skipped due to failed dependencies");
        }
    }

    [Test]
    public async Task FailedDependency_SkipsItsDependentsTransitively()
    {
        var harness = new DispatcherHarness();
        var first = CreateTest("first");
        var second = CreateTest("second", [first]);
        var third = CreateTest("third", [second]);
        harness.Coordinator.Fail(first);

        await harness.RunAsync([third, second, first]);

        await Assert.That(first.State).IsEqualTo(TestState.Failed);
        await Assert.That(second.State).IsEqualTo(TestState.Skipped);
        await Assert.That(third.State).IsEqualTo(TestState.Skipped);
    }

    // A test skipped because its dependency failed can be the last of its class: reporting the
    // skip then runs After(Class) hooks and disposes fixtures (#3044, #7338). It takes its key
    // and mode for that, so it does not overlap what they keep apart, but it takes no slot.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SkippedDependent_KeepsItsConstraintsButTakesNoSlot(bool grouped)
    {
        var harness = new DispatcherHarness(maxParallelTests: 1);
        var teardown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IParallelConstraint Constraint(int order) => grouped
            ? new ParallelGroupConstraint("A", order)
            : KeyedInOrder(order, "K");
        var dependency = CreateTest("dependency", constraints: Constraint(1));
        var dependent = CreateTest("dependent", [dependency], constraints: Constraint(2));
        var other = CreateTest("other", constraints: grouped ? new ParallelGroupConstraint("B", 0) : KeyedInOrder(3, "K"));
        // Ready together with the dependent; it only ends once the dependent has started. In the
        // grouped case it is in the dependent's group, as a test outside it could not run beside.
        var unrelated = grouped ? CreateTest("unrelated", constraints: new ParallelGroupConstraint("A", 3)) : CreateTest("unrelated");
        unrelated.Dependencies = [CreateResolvedDependency(dependency, proceedOnFailure: true)];
        harness.Coordinator.Fail(dependency);
        harness.Coordinator.SetExecutionTask(dependent, teardown.Task);
        harness.Coordinator.SetExecutionTask(unrelated, harness.Coordinator.Started(dependent));

        var run = harness.RunAsync([dependency, dependent, other, unrelated]);
        await Task.WhenAll(harness.Coordinator.Started(dependent), harness.Coordinator.Started(unrelated)).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(other)).IsEqualTo(0);

        teardown.SetResult();
        await run;
        await Assert.That(dependent.State).IsEqualTo(TestState.Skipped);
        await Assert.That(harness.Coordinator.Overlapped(dependent, other)).IsFalse();
    }

    // The old scheduler ran a dependency inline on its dependent's slot and gave the slot back
    // while waiting. Now a dependent is not ready until its dependency has finished, so with one
    // slot an unrelated test runs while the dependency runs, and the dependent only after.
    [Test]
    public async Task WaitingDependent_HoldsNoSlot()
    {
        var harness = new DispatcherHarness(maxParallelTests: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dependency = CreateTest("dependency");
        var dependent = CreateTest("dependent", [dependency]);
        var unrelated = CreateTest("unrelated");
        harness.Coordinator.SetExecutionTask(dependency, release.Task);
        harness.Coordinator.SetExecutionTask(unrelated, release.Task);

        var run = harness.RunAsync([dependent, dependency, unrelated]);
        await Task.WhenAll(harness.Coordinator.Started(dependency), harness.Coordinator.Started(unrelated)).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(dependent)).IsEqualTo(0);

        release.SetResult();
        await run;
        await Assert.That(harness.Coordinator.MaxRunning).IsEqualTo(2);
        await Assert.That(dependent.State).IsEqualTo(TestState.Passed);
    }

    [Test]
    public async Task DependencyOutsideTheRun_IsScheduledToo()
    {
        var harness = new DispatcherHarness();
        var dependency = CreateTest("not-selected");
        var dependent = CreateTest("selected", [dependency]);

        await harness.RunAsync([dependent]);

        await Assert.That(harness.Coordinator.StartOrder).IsEquivalentTo(["not-selected", "selected"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task DependencyThatCanNeverComplete_IsReportedInsteadOfHanging()
    {
        var harness = new DispatcherHarness();
        var first = CreateTest("first");
        var second = CreateTest("second", [first]);
        first.Dependencies = [CreateResolvedDependency(second)];
        var free = CreateTest("free");

        await harness.RunAsync([first, second, free]);

        await Assert.That(harness.Coordinator.StartOrder).IsEquivalentTo(["free"]);
        await Assert.That(harness.Unschedulable).IsEquivalentTo([first, second], TUnit.Assertions.Enums.CollectionOrdering.Any);
    }

    [Test]
    public async Task DependencyWithoutCases_LetsItsDependentsRun()
    {
        var harness = new DispatcherHarness();
        var template = CreateTest("placeholder");
        var placeholder = new TUnit.Engine.DeferredEnumerationExecutableTest
        {
            TestId = template.TestId,
            Metadata = template.Metadata,
            Arguments = [],
            Context = template.Context,
        };
        placeholder.CompleteExpansionWithoutChildren();
        var dependent = CreateTest("dependent", [placeholder]);

        // In a later phase: the placeholder, readied first, readies it before the dispatcher's
        // own pass over the new tests reaches it, which must not ready it again.
        var laterDependent = CreateTest("later-dependent", [placeholder], constraints: Group("G"));

        await harness.RunAsync([placeholder, dependent, laterDependent]);

        await Assert.That(harness.Coordinator.GetCallCount(placeholder)).IsEqualTo(0);
        await Assert.That(harness.Coordinator.GetCallCount(dependent)).IsEqualTo(1);
        await Assert.That(harness.Coordinator.GetCallCount(laterDependent)).IsEqualTo(1);
    }

    // ---------------------------------------------------------------- [NotInParallel] keys

    [Test]
    [Arguments("A", "A", false)]
    [Arguments("A", "B", true)]
    [Arguments("A,B", "B", false)]
    [Arguments("A,B", "C", true)]
    public async Task KeyedTests_OverlapOnlyWithoutACommonKey(string firstKeys, string secondKeys, bool overlap)
    {
        var harness = new DispatcherHarness();
        var first = CreateTest("first", constraints: Keyed(firstKeys.Split(',')));
        var second = CreateTest("second", constraints: Keyed(secondKeys.Split(',')));

        if (overlap)
        {
            // Each stays until the other has started, which only happens if they can overlap.
            harness.Coordinator.SetExecutionTask(first, harness.Coordinator.Started(second));
            harness.Coordinator.SetExecutionTask(second, harness.Coordinator.Started(first));
        }

        await harness.RunAsync([first, second]);

        await Assert.That(harness.Coordinator.Overlapped(first, second)).IsEqualTo(overlap);
    }

    // A test can carry two [NotInParallel] constraints (DiscoveredTestContext.AddParallelConstraint
    // is public): it must be held back by a test holding either key.
    [Test]
    public async Task TestWithTwoKeyedConstraints_IsHeldBackByATestHoldingItsSecondKey()
    {
        var harness = new DispatcherHarness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdsB = CreateTest("holds-b", constraints: Keyed("B"));
        var both = CreateTest("holds-a-and-b", constraints: [Keyed("A"), Keyed("B")]);
        harness.Coordinator.SetExecutionTask(holdsB, release.Task);

        var run = harness.RunAsync([holdsB, both]);
        await harness.Coordinator.Started(holdsB).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(both)).IsEqualTo(0);

        release.SetResult();
        await run;
        await Assert.That(harness.Coordinator.Overlapped(holdsB, both)).IsFalse();
    }

    // A test with two keys waiting for one of them must not be overtaken on its other key by
    // tests with a later Order, again and again (#7088 family).
    [Test]
    public async Task TestWaitingForOneOfItsKeys_IsNotOvertakenOnItsOtherKey()
    {
        var harness = new DispatcherHarness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdsB = CreateTest("holds-b", constraints: KeyedInOrder(0, "B"));
        var both = CreateTest("both", constraints: KeyedInOrder(1, "A", "B"));
        var a2 = CreateTest("a-2", constraints: KeyedInOrder(2, "A"));
        var b3 = CreateTest("b-3", constraints: KeyedInOrder(3, "B"));
        var a4 = CreateTest("a-4", constraints: KeyedInOrder(4, "A"));
        harness.Coordinator.SetExecutionTask(holdsB, release.Task);

        var run = harness.RunAsync([a4, b3, a2, both, holdsB]);
        await harness.Coordinator.Started(holdsB).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(a2)).IsEqualTo(0);

        release.SetResult();
        await run;
        await Assert.That(harness.Coordinator.StartOrder.Take(2)).IsEquivalentTo(["holds-b", "both"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(harness.Coordinator.Overlapped(both, a2)).IsFalse();
        await Assert.That(harness.Coordinator.Overlapped(both, b3)).IsFalse();
    }

    // A test waiting for key A claims its other key B. The test holding A adds a test that needs
    // B and waits for it: the claim must not hold that test back, or the three wait for each
    // other for good. Also when the claimant is in a ParallelGroup, whose phase cannot run yet.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ClaimOnAKey_DoesNotHoldBackATestThatTheKeyHolderAwaits(bool grouped)
    {
        var harness = new DispatcherHarness();
        var holdsA = CreateTest("holds-a", constraints: KeyedInOrder(1, "A"));
        var needsBoth = grouped
            ? CreateTest("needs-a-and-b", constraints: [Group("G"), KeyedInOrder(2, "A", "B")])
            : CreateTest("needs-a-and-b", constraints: KeyedInOrder(2, "A", "B"));
        AbstractExecutableTest? added = null;
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, holdsA))
            {
                added = grouped
                    ? CreateTest("added-needs-b", addedBy: holdsA, constraints: [Group("H"), Keyed("B")])
                    : CreateTest("added-needs-b", addedBy: holdsA, constraints: Keyed("B"));
                harness.Queue.Enqueue(added);
                harness.Coordinator.SetExecutionTask(holdsA, harness.Coordinator.Started(added));
            }
        };

        await harness.RunAsync([needsBoth, holdsA]);

        await Assert.That(added!.State).IsEqualTo(TestState.Passed);
        await Assert.That(needsBoth.State).IsEqualTo(TestState.Passed);
        await Assert.That(harness.Coordinator.Overlapped(holdsA, needsBoth)).IsFalse();
        await Assert.That(harness.Coordinator.Overlapped(added, needsBoth)).IsFalse();
    }

    // Tests waiting for a key are woken one at a time, best ranked first: only one can take it.
    // When that one waits for something else instead, the next must take the key meanwhile.
    [Test]
    public async Task KeyGivenBack_GoesToTheNextWaiter_WhenTheFirstWaitsForSomethingElse()
    {
        var harness = new DispatcherHarness();
        var releaseKey = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdsKey = CreateTest("holds-key", constraints: KeyedInOrder(1, "K"));
        var firstWaiter = CreateTest("first-waiter", constraints: KeyedInOrder(2, "K"));
        firstWaiter.Context.ParallelLimiter = new LimitOfOne();
        var secondWaiter = CreateTest("second-waiter", constraints: KeyedInOrder(3, "K"));
        var holdsPlace = CreateTest("holds-place");
        holdsPlace.Context.ParallelLimiter = new LimitOfOne();
        harness.Coordinator.SetExecutionTask(holdsKey, releaseKey.Task);

        // Holds the limiter's only place until the second waiter has started.
        harness.Coordinator.SetExecutionTask(holdsPlace, harness.Coordinator.Started(secondWaiter));

        var run = harness.RunAsync([holdsKey, firstWaiter, secondWaiter, holdsPlace]);
        await Task.WhenAll(harness.Coordinator.Started(holdsKey), harness.Coordinator.Started(holdsPlace)).WaitAsync(HangTimeout);
        releaseKey.SetResult();
        await run.WaitAsync(HangTimeout);

        await Assert.That(harness.Coordinator.Overlapped(secondWaiter, holdsPlace)).IsTrue();
        await Assert.That(harness.Coordinator.Overlapped(firstWaiter, secondWaiter)).IsFalse();
        await Assert.That(firstWaiter.State).IsEqualTo(TestState.Passed);
    }

    // A test waiting for key A claims its other key B, so a later test waits for B. When A is
    // given back the claim ends; if the claimant then waits for a full [ParallelLimiter], B is
    // free and no test will give it back: its waiter must start now. Here the test holding the
    // limiter's place waits for it, so the run would hang otherwise.
    [Test]
    public async Task ClaimDroppedWhenTheClaimantWaitsForSomethingElse_LetsTheKeysWaitersIn()
    {
        var harness = new DispatcherHarness();
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdsA = CreateTest("holds-a", constraints: KeyedInOrder(1, "A"));
        var needsBoth = CreateTest("needs-a-and-b", constraints: KeyedInOrder(2, "A", "B"));
        needsBoth.Context.ParallelLimiter = new LimitOfOne();
        var waitsForB = CreateTest("waits-for-b", constraints: KeyedInOrder(3, "B"));
        var holdsPlace = CreateTest("holds-place");
        holdsPlace.Context.ParallelLimiter = new LimitOfOne();
        harness.Coordinator.SetExecutionTask(holdsA, releaseA.Task);
        harness.Coordinator.SetExecutionTask(holdsPlace, harness.Coordinator.Started(waitsForB));

        var run = harness.RunAsync([holdsA, needsBoth, waitsForB, holdsPlace]);
        await Task.WhenAll(harness.Coordinator.Started(holdsA), harness.Coordinator.Started(holdsPlace)).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(waitsForB)).IsEqualTo(0);

        releaseA.SetResult();
        await run.WaitAsync(HangTimeout);

        await Assert.That(needsBoth.State).IsEqualTo(TestState.Passed);
        await Assert.That(waitsForB.State).IsEqualTo(TestState.Passed);
        await Assert.That(harness.Coordinator.Overlapped(needsBoth, waitsForB)).IsFalse();
    }

    // #7088: tests sharing a key start by [ExecutionPriority], then ascending Order.
    [Test]
    public async Task KeyedTests_StartByPriorityThenOrder()
    {
        var harness = new DispatcherHarness();
        var third = CreateTest("order-3", constraints: KeyedInOrder(3, "K"));
        var first = CreateTest("order-1", constraints: KeyedInOrder(1, "K"));
        var high = CreateTest("high-order-9", constraints: KeyedInOrder(9, "K"));
        ((ITestParallelization) high.Context).ExecutionPriority = TUnit.Core.Enums.Priority.High;
        var second = CreateTest("order-2", constraints: KeyedInOrder(2, "K"));

        await harness.RunAsync([third, first, high, second]);

        await Assert.That(harness.Coordinator.StartOrder)
            .IsEquivalentTo(["high-order-9", "order-1", "order-2", "order-3"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // #8095: a keyed test reached through DependsOn still holds its key.
    [Test]
    public async Task KeyedDependency_StillHoldsItsKey()
    {
        var harness = new DispatcherHarness();
        var keyedDependency = CreateTest("keyed-dependency", constraints: Keyed("K"));
        var dependent = CreateTest("dependent", [keyedDependency]);
        var sameKey = CreateTest("same-key", constraints: Keyed("K"));

        await harness.RunAsync([dependent, sameKey, keyedDependency]);

        await Assert.That(harness.Coordinator.Overlapped(keyedDependency, sameKey)).IsFalse();
        await Assert.That(harness.Coordinator.Overlapped(keyedDependency, dependent)).IsFalse();
    }

    // ---------------------------------------------------------------- global [NotInParallel]

    // #5800: a global [NotInParallel] test runs alone, also when a parallel test depends on it,
    // and the other tests still run (no deadlock across phases).
    [Test]
    public async Task GlobalNotInParallel_RunsAlone_EvenWhenADependentSurfacesItEarly()
    {
        var harness = new DispatcherHarness();
        var alone = CreateTest("alone", constraints: new NotInParallelConstraint([]));
        var dependent = CreateTest("dependent", [alone]);
        var others = Enumerable.Range(0, 6).Select(i => CreateTest($"other-{i}")).ToArray();

        await harness.RunAsync([dependent, .. others, alone]);

        foreach (var test in others.Append(dependent))
        {
            await Assert.That(harness.Coordinator.Overlapped(alone, test)).IsFalse();
            await Assert.That(test.State).IsEqualTo(TestState.Passed);
        }
    }

    [Test]
    public async Task GlobalNotInParallel_RunsAfterTheOtherTests_InDeclaredOrder()
    {
        var harness = new DispatcherHarness();
        var second = CreateTest("global-2", constraints: new NotInParallelConstraint([]) { Order = 2 });
        var first = CreateTest("global-1", constraints: new NotInParallelConstraint([]) { Order = 1 });
        var plain = CreateTest("plain");

        await harness.RunAsync([second, first, plain]);

        await Assert.That(harness.Coordinator.StartOrder)
            .IsEquivalentTo(["plain", "global-1", "global-2"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // ---------------------------------------------------------------- [ParallelGroup]

    [Test]
    public async Task ParallelGroups_RunInsideTogether_AndApartFromEverythingElse()
    {
        var harness = new DispatcherHarness();
        var a1 = CreateTest("a1", constraints: Group("A"));
        var a2 = CreateTest("a2", constraints: Group("A"));
        var b1 = CreateTest("b1", constraints: Group("B"));
        var plain = CreateTest("plain");
        harness.Coordinator.SetExecutionTask(a1, harness.Coordinator.Started(a2));
        harness.Coordinator.SetExecutionTask(a2, harness.Coordinator.Started(a1));

        await harness.RunAsync([b1, a1, plain, a2]);

        await Assert.That(harness.Coordinator.Overlapped(a1, a2)).IsTrue();
        foreach (var (x, y) in new[] { (a1, b1), (a2, b1), (a1, plain), (b1, plain) })
        {
            await Assert.That(harness.Coordinator.Overlapped(x, y)).IsFalse();
        }
    }

    // The [NotInParallel] tests of a group run after the group's other tests, never beside them
    // (they were a phase of their own); among themselves only their keys keep them apart.
    [Test]
    public async Task NotInParallelTestsOfAGroup_RunAfterItsOtherTests_NotBesideThem()
    {
        var harness = new DispatcherHarness();
        var a1 = CreateTest("a1", constraints: Group("A"));
        var a2 = CreateTest("a2", constraints: Group("A"));
        var sequential = CreateTest("sequential", constraints: [Group("A"), new NotInParallelConstraint([])]);
        var keyed = CreateTest("keyed", constraints: [Group("A"), Keyed("K")]);
        harness.Coordinator.SetExecutionTask(a1, harness.Coordinator.Started(a2));
        harness.Coordinator.SetExecutionTask(a2, harness.Coordinator.Started(a1));
        harness.Coordinator.SetExecutionTask(sequential, harness.Coordinator.Started(keyed));
        harness.Coordinator.SetExecutionTask(keyed, harness.Coordinator.Started(sequential));

        await harness.RunAsync([sequential, keyed, a1, a2]);

        await Assert.That(harness.Coordinator.StartOrder.Take(2)).IsEquivalentTo(["a1", "a2"]);
        await Assert.That(harness.Coordinator.Overlapped(sequential, keyed)).IsTrue();
        foreach (var ordinary in new[] { a1, a2 })
        {
            await Assert.That(harness.Coordinator.Overlapped(ordinary, sequential)).IsFalse();
            await Assert.That(harness.Coordinator.Overlapped(ordinary, keyed)).IsFalse();
        }
    }

    // ---------------------------------------------------------------- counted resources

    [Test]
    [Arguments(1)]
    [Arguments(3)]
    public async Task NeverRunsMoreThanTheSessionBudget_WhateverTheConstraints(int budget)
    {
        var harness = new DispatcherHarness(maxParallelTests: budget);
        var tests = new List<AbstractExecutableTest>();
        for (var i = 0; i < 8; i++)
        {
            tests.Add(CreateTest($"keyed-{i}", constraints: Keyed($"K{i}")));
            tests.Add(CreateTest($"plain-{i}"));
        }

        await harness.RunAsync(tests);

        await Assert.That(harness.Coordinator.MaxRunning).IsLessThanOrEqualTo(budget);
        await Assert.That(tests.All(static test => test.State == TestState.Passed)).IsTrue();
        await Assert.That(harness.Budget.AvailableSlots).IsEqualTo(budget);
    }

    // A test whose [ParallelLimiter] is full waits for the limiter, also when the session slots
    // are full too: adaptive parallelism reads that demand from the limiter, and would
    // otherwise raise the session limit, which starts no test.
    [Test]
    public async Task TestBlockedByItsLimiterAndTheSession_IsCountedAsWaitingForTheLimiter()
    {
        var harness = new DispatcherHarness(maxParallelTests: 1);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = CreateTest("holder");
        holder.Context.ParallelLimiter = new LimitOfOne();
        var waiter = CreateTest("waiter");
        waiter.Context.ParallelLimiter = new LimitOfOne();
        harness.Coordinator.SetExecutionTask(holder, release.Task);
        var limiter = harness.Locks.GetLock(new LimitOfOne());

        var run = harness.RunAsync([holder, waiter]);
        await harness.Coordinator.Started(holder).WaitAsync(HangTimeout);
        var backlogWhileHeld = limiter.Backlog;

        release.SetResult();
        await run.WaitAsync(HangTimeout);

        await Assert.That(backlogWhileHeld).IsEqualTo(1);
        await Assert.That(waiter.State).IsEqualTo(TestState.Passed);
    }

    // #7890: tests waiting for a full [ParallelLimiter] hold no slot, so an unlimited test runs.
    [Test]
    public async Task ParallelLimiter_CapsItsTests_WithoutHoldingBackOthers()
    {
        var harness = new DispatcherHarness(maxParallelTests: 3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limited = Enumerable.Range(0, 5).Select(i =>
        {
            var test = CreateTest($"limited-{i}");
            test.Context.ParallelLimiter = new LimitOfOne();
            harness.Coordinator.SetExecutionTask(test, release.Task);
            return test;
        }).ToArray();
        var unlimited = CreateTest("unlimited");

        var run = harness.RunAsync([.. limited, unlimited]);
        await harness.Coordinator.Started(unlimited).WaitAsync(HangTimeout);
        release.SetResult();
        await run;

        for (var i = 0; i < limited.Length; i++)
        {
            for (var j = i + 1; j < limited.Length; j++)
            {
                await Assert.That(harness.Coordinator.Overlapped(limited[i], limited[j])).IsFalse();
            }
        }
    }

    // A place given back wakes one waiting test at a time; a raised limit frees several places
    // at once, and every waiting test that fits in them must start.
    [Test]
    public async Task ParallelLimiter_StartsOneWaiterPerPlaceGivenBack_AndEveryWaiterARaiseLetsIn()
    {
        var harness = new DispatcherHarness();
        var limiter = harness.Locks.GetLock(new TwoToFour());
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tests = Enumerable.Range(0, 6).Select(i =>
        {
            var test = CreateTest($"limited-{i}");
            test.Context.ParallelLimiter = new TwoToFour();
            harness.Coordinator.SetExecutionTask(test, i == 0 ? releaseFirst.Task : finish.Task);
            return test;
        }).ToArray();
        var started = () => tests.Count(test => harness.Coordinator.GetCallCount(test) > 0);

        var run = harness.RunAsync(tests);
        try
        {
            await WaitUntilAsync(() => started() == 2 && limiter.Backlog == 4);

            releaseFirst.SetResult();
            await WaitUntilAsync(() => started() == 3 && limiter.Backlog == 3);

            limiter.SetLimit(4);
            await WaitUntilAsync(() => started() == 5);
            await Assert.That(limiter.Backlog).IsEqualTo(1);
        }
        finally
        {
            releaseFirst.TrySetResult();
            finish.TrySetResult();
        }

        await run;
        await Assert.That(tests.All(static test => test.State == TestState.Passed)).IsTrue();
        await Assert.That(harness.Coordinator.MaxRunning).IsLessThanOrEqualTo(4);
        await Assert.That(limiter.Backlog).IsEqualTo(0);
    }

    // A [ParallelLimiter] whose limit is not positive, or throws, fails its own tests (the
    // coordinator reports the failure it finds); planning and the other tests go on.
    [Test]
    public async Task InvalidParallelLimiter_FailsOnlyItsOwnTests()
    {
        var harness = new DispatcherHarness();
        var notPositive = CreateTest("not-positive");
        notPositive.Context.ParallelLimiter = new LimitOfZero();
        var throwing = CreateTest("throwing");
        throwing.Context.ParallelLimiter = new ThrowingLimit();
        var other = CreateTest("other");

        await harness.RunAsync([notPositive, throwing, other]);

        await Assert.That(other.State).IsEqualTo(TestState.Passed);
        await Assert.That(notPositive.Context.Execution.Result!.State).IsEqualTo(TestState.Failed);
        await Assert.That(notPositive.Context.Execution.Result!.Exception!.Message).IsEqualTo("Parallel Limit must be positive");
        await Assert.That(throwing.Context.Execution.Result!.State).IsEqualTo(TestState.Failed);
        await Assert.That(throwing.Context.Execution.Result!.Exception).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task RaisingTheBudget_StartsWaitingTests()
    {
        var budget = new MaxParallelismLimiter(() => new ParallelismLimits(1, 1, 4));
        var dispatcherHarness = new DispatcherHarness(budget);
        var first = CreateTest("first");
        var second = CreateTest("second");
        dispatcherHarness.Coordinator.SetExecutionTask(first, dispatcherHarness.Coordinator.Started(second));

        var run = dispatcherHarness.RunAsync([first, second]);
        await dispatcherHarness.Coordinator.Started(first).WaitAsync(HangTimeout);
        await Assert.That(dispatcherHarness.Coordinator.GetCallCount(second)).IsEqualTo(0);

        budget.SetLimit(2);
        await run;
        await Assert.That(dispatcherHarness.Coordinator.Overlapped(first, second)).IsTrue();
    }

    // A cancelled fixture of another request can still occupy a limiter's places: a test that
    // waits for one leaves the session slot to unrelated work.
    [Test]
    public async Task WaitingForDetachedFixtureCapacity_LeavesTheSlotForUnrelatedWork()
    {
        var harness = new DispatcherHarness(maxParallelTests: 2);
        var cleanup = new DispatchedFixtureCleanup();
        var owner = CreateTest("detached");
        owner.Context.ParallelLimiter = new LimitOfTwo();
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var detachedRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, detachedRelease.Task);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = CreateTest("healthy");
        var waiting = CreateTest("waiting");
        var unrelated = CreateTest("unrelated");
        running.Context.ParallelLimiter = waiting.Context.ParallelLimiter = new LimitOfTwo();
        harness.Coordinator.SetExecutionTask(running, release.Task);

        var run = harness.RunAsync([running, waiting, unrelated]);
        try
        {
            await Task.WhenAll(harness.Coordinator.Started(running), harness.Coordinator.Started(unrelated)).WaitAsync(HangTimeout);
            await Assert.That(harness.Coordinator.GetCallCount(waiting)).IsEqualTo(0);
        }
        finally
        {
            release.TrySetResult();
            cleanup.End(owner);
            detachedRelease.TrySetResult();
        }

        await run;
        await Assert.That(harness.Coordinator.GetCallCount(waiting)).IsEqualTo(1);
        await Assert.That(harness.Budget.AvailableSlots).IsEqualTo(2);
    }

    // The cleanup of a cancelled fixture can end at any moment: a test waiting for the place it
    // occupied must hear of it, even while the limiter's other test keeps running.
    [Test]
    public async Task TestWaitingForACancelledFixturesPlace_StartsWhenTheCleanupEnds()
    {
        var harness = new DispatcherHarness(maxParallelTests: 4);
        var cleanup = new DispatchedFixtureCleanup();
        var owner = CreateTest("detached-for-wake-up");
        owner.Context.ParallelLimiter = new OtherLimitOfTwo();
        owner.Context.FixtureInitializationCancelled = new();
        owner.Context.FixtureInitializationCancelled.SetResult(true);
        var detachedRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cleanup.Retain(owner, detachedRelease.Task);

        var running = CreateTest("running");
        var waiting = CreateTest("waiting");
        running.Context.ParallelLimiter = waiting.Context.ParallelLimiter = new OtherLimitOfTwo();

        // The running test ends only once the waiting one has started beside it.
        harness.Coordinator.SetExecutionTask(running, harness.Coordinator.Started(waiting));
        var run = harness.RunAsync([running, waiting]);
        try
        {
            await harness.Coordinator.Started(running).WaitAsync(HangTimeout);
            await Assert.That(harness.Coordinator.GetCallCount(waiting)).IsEqualTo(0);
            cleanup.End(owner);
            await run;
        }
        finally
        {
            cleanup.End(owner);
            detachedRelease.TrySetResult();
        }

        await Assert.That(harness.Coordinator.Overlapped(running, waiting)).IsTrue();
    }

    // ---------------------------------------------------------------- dynamic tests

    // #8223 / #8095: a running test that waits for a dynamic test it added must not block it,
    // whatever constraints the dynamic test has; different groups still never overlap.
    [Test]
    [Arguments("plain")]
    [Arguments("group")]
    [Arguments("global")]
    public async Task DynamicTest_AwaitedByTheTestThatAddedIt_Runs(string kind)
    {
        var harness = new DispatcherHarness(maxParallelTests: 2);
        var adder = CreateTest("adder");
        var busy = CreateTest("busy", constraints: Group("other"));
        AbstractExecutableTest? added = null;
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                IParallelConstraint[] constraints = kind switch
                {
                    "group" => [Group("dynamic")],
                    "global" => [new NotInParallelConstraint([])],
                    _ => [],
                };
                added = CreateTest("added", addedBy: adder, constraints: constraints);
                harness.Queue.Enqueue(added);
                harness.Coordinator.SetExecutionTask(adder, harness.Coordinator.Started(added));
            }
        };

        await harness.RunAsync([adder, busy]);

        await Assert.That(added!.State).IsEqualTo(TestState.Passed);
        await Assert.That(adder.State).IsEqualTo(TestState.Passed);

        // An ungrouped test of a later batch may run beside a group (ungrouped and grouped
        // tests only exclude each other within one batch), so only the others are checked.
        if (kind != "plain")
        {
            await Assert.That(harness.Coordinator.Overlapped(added, busy)).IsFalse();
        }
    }

    // What a waiting adder lends, it lends down the chain: a global [NotInParallel] test awaits
    // a dynamic test, which awaits one it added in turn. The innermost must run beside both.
    [Test]
    public async Task DynamicTestOfADynamicTest_RunsBesideEveryAdderWaitingForIt()
    {
        var harness = new DispatcherHarness();
        var adder = CreateTest("adder", constraints: new NotInParallelConstraint([]));
        AbstractExecutableTest? child = null;
        AbstractExecutableTest? grandchild = null;
        var childRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                child = CreateTest("child", addedBy: adder, constraints: new NotInParallelConstraint([]));
                harness.Queue.Enqueue(child);
                harness.Coordinator.SetExecutionTask(adder, childRan.Task);
            }
            else if (ReferenceEquals(test, child))
            {
                grandchild = CreateTest("grandchild", addedBy: child, constraints: new NotInParallelConstraint([]));
                harness.Queue.Enqueue(grandchild);
                harness.Coordinator.SetExecutionTask(child, AwaitGrandchildAsync(grandchild));
            }
        };

        async Task AwaitGrandchildAsync(AbstractExecutableTest added)
        {
            await harness.Coordinator.Started(added);
            childRan.SetResult();
        }

        await harness.RunAsync([adder]);

        await Assert.That(grandchild!.State).IsEqualTo(TestState.Passed);
        await Assert.That(child!.State).IsEqualTo(TestState.Passed);
        await Assert.That(adder.State).IsEqualTo(TestState.Passed);
    }

    // Two running tests of one group each add a test of another group and wait for it. Groups
    // never overlap, but a group held only by tests waiting for tests they added must let those
    // run, or the adders wait for each other forever.
    [Test]
    public async Task TwoAddersOfOneGroup_AwaitingTestsOfAnotherGroup_BothRun()
    {
        var harness = new DispatcherHarness();
        var first = CreateTest("adder-1", constraints: Group("g1"));
        var second = CreateTest("adder-2", constraints: Group("g1"));
        var bystander = CreateTest("bystander", constraints: Group("g1"));
        var bystanderRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Coordinator.SetExecutionTask(bystander, bystanderRelease.Task);
        var added = new List<AbstractExecutableTest>();
        var bothAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothAdders = Task.WhenAll(harness.Coordinator.Started(first), harness.Coordinator.Started(second));
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, first) || ReferenceEquals(test, second))
            {
                harness.Coordinator.SetExecutionTask(test, AddAndAwaitAsync(test));
            }
        };

        var run = harness.RunAsync([first, second, bystander]);

        // While a g1 test that added nothing runs, the g2 tests must not overlap it. Checked
        // once both are queued (the run checks it in full below, once it has ended).
        await Task.WhenAll(bothAdded.Task, harness.Coordinator.Started(bystander)).WaitAsync(HangTimeout);
        AbstractExecutableTest[] queued;
        lock (added)
        {
            queued = added.ToArray();
        }

        await Assert.That(queued.Sum(harness.Coordinator.GetCallCount)).IsEqualTo(0);

        bystanderRelease.SetResult();
        await run;
        await Assert.That(first.State).IsEqualTo(TestState.Passed);
        await Assert.That(second.State).IsEqualTo(TestState.Passed);
        foreach (var dynamic in queued)
        {
            await Assert.That(harness.Coordinator.Overlapped(dynamic, bystander)).IsFalse();
        }

        async Task AddAndAwaitAsync(AbstractExecutableTest adder)
        {
            await bothAdders;
            var dynamic = CreateTest(adder.TestId + "-added", addedBy: adder, constraints: Group("g2"));
            harness.Queue.Enqueue(dynamic);
            lock (added)
            {
                added.Add(dynamic);
                if (added.Count == 2)
                {
                    bothAdded.SetResult();
                }
            }

            await harness.Coordinator.Started(dynamic);
        }
    }

    // Planning a batch of dynamic tests can fail (a logger, the message bus). Those tests fail
    // with that error; the run goes on, and never returns while tests still run, since the
    // session then runs its After hooks and disposes shared fixtures.
    [Test]
    public async Task DynamicBatchThatFailsToPlan_FailsItsTests_AndTheRunWaitsForRunningTests()
    {
        var harness = new DispatcherHarness();
        harness.DynamicPlanningFailure = new InvalidOperationException("planning failed");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adder = CreateTest("adder");
        var running = CreateTest("still-running");
        harness.Coordinator.SetExecutionTask(running, release.Task);
        var added = CreateTest("added", addedBy: adder);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                harness.Queue.Enqueue(added);
            }
        };

        var runningEndedFirst = false;
        var run = RunThenCheckAsync();
        await Task.WhenAll(harness.Coordinator.Started(running), harness.UnschedulableReported).WaitAsync(HangTimeout);

        release.SetResult();
        await run;
        await Assert.That(runningEndedFirst).IsTrue();
        await Assert.That(harness.Unschedulable).Contains(added);
        await Assert.That(running.State).IsEqualTo(TestState.Passed);

        async Task RunThenCheckAsync()
        {
            await harness.RunAsync([adder, running]);
            runningEndedFirst = running.State == TestState.Passed;
        }
    }

    // The dynamic tests are off the queue before they are planned: a trace log that fails
    // first must fail them as well, not leave them without a result.
    [Test]
    public async Task FailingTraceLog_FailsTheDynamicTestsItWasAbout()
    {
        var harness = new DispatcherHarness();
        harness.Logger = CreateRecordingLogger(message => message.Contains("dynamic test(s)", StringComparison.Ordinal)
            ? throw new InvalidOperationException("log failed")
            : Task.CompletedTask);
        var adder = CreateTest("adder");
        var added = CreateTest("added", addedBy: adder);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                harness.Queue.Enqueue(added);
            }
        };

        await harness.RunAsync([adder]);

        await Assert.That(harness.Unschedulable).Contains(added);
        await Assert.That(adder.State).IsEqualTo(TestState.Passed);
    }

    // Any other failure of the dispatcher itself ends the run with that error, but only once
    // the tests it started have completed.
    [Test]
    public async Task DispatcherFailure_IsRethrownOnlyAfterRunningTestsComplete()
    {
        var harness = new DispatcherHarness();
        harness.DynamicPlanningFailure = new InvalidOperationException("planning failed");
        harness.ReportFailure = new InvalidOperationException("reporting failed");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adder = CreateTest("adder");
        var running = CreateTest("still-running");
        harness.Coordinator.SetExecutionTask(running, release.Task);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                harness.Queue.Enqueue(CreateTest("added", addedBy: adder));
            }
        };

        var runningEndedFirst = false;
        var run = RunThenCheckAsync();
        await Task.WhenAll(harness.Coordinator.Started(running), harness.UnschedulableReported).WaitAsync(HangTimeout);

        release.SetResult();
        await Assert.That(async () => await run).Throws<InvalidOperationException>().WithMessage("reporting failed");
        await Assert.That(runningEndedFirst).IsTrue();
        await Assert.That(running.State).IsEqualTo(TestState.Passed);

        async Task RunThenCheckAsync()
        {
            try
            {
                await harness.RunAsync([adder, running]);
            }
            finally
            {
                runningEndedFirst = running.State == TestState.Passed;
            }
        }
    }

    // A test added once the run is over would never run: the queue refuses it, so the caller
    // learns of it (TestRegistry releases the test).
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DynamicQueue_RefusesTestsOnceTheRunIsOver(bool cancelled)
    {
        var harness = new DispatcherHarness();
        using var cancellation = new CancellationTokenSource();
        if (cancelled)
        {
            await cancellation.CancelAsync();
        }

        await harness.RunAsync([CreateTest("only")], cancellation.Token);

        await Assert.That(harness.Queue.IsCompleted).IsTrue();
        await Assert.That(() => harness.Queue.Enqueue(CreateTest("too-late"))).Throws<InvalidOperationException>();
    }

    // #8095: a group added in a later batch runs while an earlier dynamic test still waits
    // for the adder's key: phases only order the tests of one batch.
    [Test]
    public async Task LaterBatchGroup_DoesNotWaitForAnEarlierBatchBlockedByTheAdder()
    {
        var harness = new DispatcherHarness();
        var adder = CreateTest("adder", constraints: Keyed("K"));
        AbstractExecutableTest? sharesKey = null;
        AbstractExecutableTest? firstBatchRunning = null;
        AbstractExecutableTest? grouped = null;
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                sharesKey = CreateTest("shares-key", addedBy: adder, constraints: Keyed("K"));
                firstBatchRunning = CreateTest("first-batch-running", addedBy: adder);
                harness.Queue.Enqueue(sharesKey);
                harness.Queue.Enqueue(firstBatchRunning);
                harness.Coordinator.SetExecutionTask(adder, AddGroupLaterAsync());
            }
        };

        await harness.RunAsync([adder]);

        await Assert.That(grouped!.State).IsEqualTo(TestState.Passed);
        await Assert.That(harness.Coordinator.Overlapped(adder, sharesKey!)).IsFalse();

        async Task AddGroupLaterAsync()
        {
            // A test of the first batch runs, so that batch is planned before the second arrives.
            await harness.Coordinator.Started(firstBatchRunning!).WaitAsync(HangTimeout);

            grouped = CreateTest("grouped", addedBy: adder, constraints: Group("later"));
            harness.Queue.Enqueue(grouped);
            await harness.Coordinator.Started(grouped).WaitAsync(HangTimeout);
        }
    }

    // #8095: a dynamic group does not wait for the ungrouped tests of earlier batches (the old
    // scheduler ran dynamic batches beside them too); a second group still waits for it.
    [Test]
    public async Task DynamicGroup_RunsBesideUngroupedTestsOfEarlierBatches_ButNotBesideAnotherGroup()
    {
        var harness = new DispatcherHarness();
        var adder = CreateTest("adder");
        var busy = CreateTest("busy-ungrouped");
        var groupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AbstractExecutableTest? first = null;
        AbstractExecutableTest? second = null;

        // Stays until the group has started: only possible if they may overlap.
        harness.Coordinator.SetExecutionTask(busy, groupStarted.Task);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                first = CreateTest("group-a", addedBy: adder, constraints: Group("a"));
                // Keep the group running until busy has started: without this, on a
                // starved runner the whole group can start and finish before busy's
                // start task ever gets scheduled, and the overlap is never observed.
                harness.Coordinator.SetExecutionTask(first, harness.Coordinator.Started(busy));
                harness.Queue.Enqueue(first);
                harness.Coordinator.SetExecutionTask(adder, AddSecondGroupAsync());
            }
        };

        await harness.RunAsync([adder, busy]);

        await Assert.That(harness.Coordinator.Overlapped(busy, first!)).IsTrue();
        await Assert.That(harness.Coordinator.Overlapped(first!, second!)).IsFalse();

        async Task AddSecondGroupAsync()
        {
            await harness.Coordinator.Started(first!).WaitAsync(HangTimeout);
            await harness.Coordinator.Started(busy).WaitAsync(HangTimeout);
            groupStarted.SetResult();
            second = CreateTest("group-b", addedBy: adder, constraints: Group("b"));
            harness.Queue.Enqueue(second);
        }
    }

    // The adder only stops counting against its dynamic test once it is the last test of its
    // mode: the test must be tried again when the other one ends.
    [Test]
    public async Task DynamicGlobalNotInParallel_AwaitedByItsAdder_StartsOnceTheOtherTestsEnd()
    {
        var harness = new DispatcherHarness();
        var adder = CreateTest("adder");
        var other = CreateTest("other-ungrouped");
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AbstractExecutableTest? alone = null;
        var triedWhileOtherRan = false;
        harness.Coordinator.SetExecutionTask(other, OtherAsync());
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                alone = CreateTest("alone", addedBy: adder, constraints: new NotInParallelConstraint([]));
                harness.Queue.Enqueue(alone);
                queued.SetResult();
                harness.Coordinator.SetExecutionTask(adder, harness.Coordinator.Started(alone));
            }
        };

        await harness.RunAsync([adder, other]);

        await Assert.That(triedWhileOtherRan).IsTrue();
        await Assert.That(alone!.State).IsEqualTo(TestState.Passed);
        await Assert.That(harness.Coordinator.Overlapped(alone, other)).IsFalse();

        async Task OtherAsync()
        {
            await queued.Task.WaitAsync(HangTimeout);

            // Ends only once the dispatcher has tried the dynamic test while this one runs: it
            // starts the tests it can only after trying every ready test, and a test added later
            // only after the one added before. So once a later probe has started, the dynamic
            // test has been tried and parked, and it must be tried again when this one ends.
            var probe = CreateTest("probe");
            harness.Queue.Enqueue(probe);
            await harness.Coordinator.Started(probe).WaitAsync(HangTimeout);
            triedWhileOtherRan = harness.Coordinator.GetCallCount(alone!) == 0;
        }
    }

    // #8096: a dynamic global [NotInParallel] test waits for the tests already running.
    [Test]
    public async Task DynamicGlobalNotInParallel_WaitsForRunningTests()
    {
        var harness = new DispatcherHarness();
        var adder = CreateTest("adder");
        var sibling = CreateTest("sibling");
        AbstractExecutableTest? alone = null;
        harness.Coordinator.SetExecutionTask(sibling, harness.Coordinator.Started(adder));
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                alone = CreateTest("alone", addedBy: adder, constraints: new NotInParallelConstraint([]));
                harness.Queue.Enqueue(alone);
            }
        };

        await harness.RunAsync([sibling, adder]);

        await Assert.That(alone!.State).IsEqualTo(TestState.Passed);
        await Assert.That(harness.Coordinator.Overlapped(alone, sibling)).IsFalse();
    }

    // ---------------------------------------------------------------- shared fixtures

    // A test that shares a fixture another running test is initializing waits without a slot;
    // the slot goes to unrelated work. Keyed tests keep their place in their key's order and
    // wait while they run, as before.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TestSharingAFixtureBeingInitialized_WaitsWithoutASlot_UnlessKeyed(bool sharerIsKeyed)
    {
        var harness = new DispatcherHarness(maxParallelTests: 2);
        var fixture = new GatedFixture();
        // The opener ranks first either way: keyed tests start before plain ones.
        var opener = sharerIsKeyed ? CreateTest("opener", constraints: KeyedInOrder(1, "O")) : CreateTest("opener");
        var sharer = sharerIsKeyed ? CreateTest("sharer", constraints: KeyedInOrder(2, "K")) : CreateTest("sharer");
        var unrelated = CreateTest("unrelated");
        Uses(opener, fixture);
        Uses(sharer, fixture);
        harness.Coordinator.OnStart = test => harness.Coordinator.SetExecutionTask(test, InitializeFixturesAsync(test));

        var run = harness.RunAsync([opener, sharer, unrelated]);
        await fixture.Started.Task.WaitAsync(HangTimeout);
        if (sharerIsKeyed)
        {
            await harness.Coordinator.Started(sharer).WaitAsync(HangTimeout);
        }
        else
        {
            await harness.Coordinator.Started(unrelated).WaitAsync(HangTimeout);
            await Assert.That(harness.Coordinator.GetCallCount(sharer)).IsEqualTo(0);
        }

        fixture.Release.SetResult();
        await run;

        await Assert.That(sharer.State).IsEqualTo(TestState.Passed);
        await Assert.That(fixture.Initializations).IsEqualTo(1);
    }

    // The test that took a fixture on may end without initializing it (a skip, a failed hook):
    // the tests waiting for it then go on, and one of them initializes it.
    [Test]
    public async Task OpenerEndingWithoutInitializing_LetsTheWaitingTestsInitialize()
    {
        var harness = new DispatcherHarness(maxParallelTests: 2);
        var fixture = new GatedFixture();
        fixture.Release.SetResult();
        var opener = CreateTest("opener");
        var sharer = CreateTest("sharer");
        Uses(opener, fixture);
        Uses(sharer, fixture);
        var openerMayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Coordinator.SetExecutionTask(opener, openerMayEnd.Task);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, sharer))
            {
                harness.Coordinator.SetExecutionTask(test, InitializeFixturesAsync(test));
            }
        };

        var run = harness.RunAsync([opener, sharer]);
        await harness.Coordinator.Started(opener).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(sharer)).IsEqualTo(0);
        openerMayEnd.SetResult();
        await run;

        await Assert.That(harness.Coordinator.Overlapped(opener, sharer)).IsFalse();
        await Assert.That(fixture.Initializations).IsEqualTo(1);
    }

    // A filter can leave out the other users of a fixture: the selected test must not wait for
    // them, and initializes the fixture itself.
    [Test]
    public async Task FixtureWhoseOtherUsersAreNotInTheRun_IsInitializedByTheSelectedTest()
    {
        var harness = new DispatcherHarness();
        var fixture = new GatedFixture();
        fixture.Release.SetResult();
        var selected = CreateTest("selected");
        var filteredOut = CreateTest("filtered-out");
        Uses(selected, fixture);
        Uses(filteredOut, fixture);
        harness.Coordinator.OnStart = test => harness.Coordinator.SetExecutionTask(test, InitializeFixturesAsync(test));

        await harness.RunAsync([selected]);

        await Assert.That(selected.State).IsEqualTo(TestState.Passed);
        await Assert.That(harness.Coordinator.GetCallCount(filteredOut)).IsEqualTo(0);
        await Assert.That(fixture.Initializations).IsEqualTo(1);
    }

    // A test that took on a fixture but has not initialized it yet (it does so later, or only
    // a nested object lazily) adds a test that uses the fixture and waits for it: the added
    // test must not wait for the adder's claim.
    [Test]
    public async Task DynamicTest_DoesNotWaitForAFixtureItsAdderClaimed()
    {
        var harness = new DispatcherHarness();
        var fixture = new GatedFixture();
        fixture.Release.SetResult();
        var adder = CreateTest("adder");
        Uses(adder, fixture);
        AbstractExecutableTest? added = null;
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, adder))
            {
                added = CreateTest("added", addedBy: adder);
                Uses(added, fixture);
                harness.Queue.Enqueue(added);
                harness.Coordinator.SetExecutionTask(adder, harness.Coordinator.Started(added));
            }
        };

        await harness.RunAsync([adder]);

        await Assert.That(added!.State).IsEqualTo(TestState.Passed);
        await Assert.That(adder.State).IsEqualTo(TestState.Passed);
    }

    // Class and assembly Before hooks are scopes too: the dispatcher asks the hook task cache
    // (here a fake) whether they started and when they end, as it asks the fixtures.
    [Test]
    public async Task TestsOfAScopeWhoseOpeningRunsElsewhere_WaitForItWithoutASlot()
    {
        var harness = new DispatcherHarness(maxParallelTests: 2);
        var scope = new GatedFixture();
        var openings = new FakeOpenings(scope);
        harness.Scopes = openings;
        var opener = CreateTest("opener");
        var sharer = CreateTest("sharer");
        var unrelated = CreateTest("unrelated");
        Uses(opener, scope);
        Uses(sharer, scope);
        var openerMayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Coordinator.OnStart = test =>
        {
            if (ReferenceEquals(test, opener))
            {
                harness.Coordinator.SetExecutionTask(test, OpenThenRunAsync());
            }
        };

        var run = harness.RunAsync([opener, sharer, unrelated]);
        await Task.WhenAll(harness.Coordinator.Started(opener), harness.Coordinator.Started(unrelated)).WaitAsync(HangTimeout);
        await Assert.That(harness.Coordinator.GetCallCount(sharer)).IsEqualTo(0);

        // Once the opening ends the sharer starts, while the opener still runs.
        openings.Release.SetResult();
        await harness.Coordinator.Started(sharer).WaitAsync(HangTimeout);
        openerMayEnd.SetResult();
        await run;
        await Assert.That(sharer.State).IsEqualTo(TestState.Passed);

        async Task OpenThenRunAsync()
        {
            await openings.OpenAsync();
            await openerMayEnd.Task;
        }
    }

    // A test that waits for an opening asks to hear when it ends. If it never ends, that wish
    // must not outlive the run: it would keep the dispatcher, and all it refers to, alive.
    [Test]
    public async Task WaitForAnOpeningThatNeverEnds_IsDroppedWhenTheRunEnds()
    {
        var scope = new object();
        var openings = new FakeOpenings(scope);
        using var runEnded = new CancellationTokenSource();
        var heard = WatchOpening(scope, openings, runEnded.Token);

        runEnded.Cancel();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(heard.IsAlive).IsFalse();
        GC.KeepAlive(openings);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference WatchOpening(object scope, IScopeOpenings openings, CancellationToken runEnded)
    {
        var listener = new object();
        var resource = new ScopeResource(scope, openings, _ => GC.KeepAlive(listener), runEnded);
        resource.AddWaiter(new SchedulerNode(CreateTest("waiting")));
        return new WeakReference(listener);
    }

    private sealed class FakeOpenings(object scope) : IScopeOpenings
    {
        private Task? _opening;

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task OpenAsync() => _opening = Release.Task;

        public Task? Opening(object candidate) => ReferenceEquals(candidate, scope) ? _opening : null;

        public Task WhenOpeningEnds(object candidate) => Release.Task;
    }

    private static void Uses(AbstractExecutableTest test, object fixture)
    {
        var tracked = test.Context.TrackedObjects;
        if (!tracked.TryGetValue(0, out var level))
        {
            tracked.Add(0, level = new HashSet<object>(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance));
        }

        level.Add(fixture);
    }

    private static async Task InitializeFixturesAsync(AbstractExecutableTest test)
    {
        foreach (var level in test.Context.TrackedObjects.Values)
        {
            foreach (var fixture in level)
            {
                await ObjectInitializer.InitializeAsync(fixture);
            }
        }
    }

    private sealed class GatedFixture : IAsyncInitializer
    {
        private int _initializations;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Initializations => _initializations;

        public async Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializations);
            Started.TrySetResult();
            await Release.Task;
        }
    }

    // ---------------------------------------------------------------- what tests wait for

    // Adaptive parallelism and the constraint report charge a wait to what the test waits for:
    // a test that wakes from a key and then waits for a limiter no longer waits for the key.
    [Test]
    public async Task TestThatWakesFromAKeyAndWaitsForALimiter_NoLongerWaitsForTheKey()
    {
        var harness = new DispatcherHarness();
        harness.Budget.Activity.IsObserved = true;
        var limiter = harness.Locks.GetLock(new LimitOfOne());
        var releaseKey = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePlace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdsKey = CreateTest("holds-key", constraints: KeyedInOrder(1, "K"));
        var waiting = CreateTest("waiting", constraints: KeyedInOrder(2, "K"));
        waiting.Context.ParallelLimiter = new LimitOfOne();
        var holdsPlace = CreateTest("holds-place");
        holdsPlace.Context.ParallelLimiter = new LimitOfOne();
        harness.Coordinator.SetExecutionTask(holdsKey, releaseKey.Task);
        harness.Coordinator.SetExecutionTask(holdsPlace, releasePlace.Task);

        var run = harness.RunAsync([holdsKey, waiting, holdsPlace]);
        try
        {
            await Task.WhenAll(harness.Coordinator.Started(holdsKey), harness.Coordinator.Started(holdsPlace)).WaitAsync(HangTimeout);
            await Assert.That(harness.Budget.Activity.WaitingForKeys).IsEqualTo(1);

            releaseKey.SetResult();
            await WaitUntilAsync(() => limiter.Backlog == 1);
            await Assert.That(harness.Budget.Activity.WaitingForKeys).IsEqualTo(0);
        }
        finally
        {
            releaseKey.TrySetResult();
            releasePlace.TrySetResult();
        }

        await run;
        await Assert.That(waiting.State).IsEqualTo(TestState.Passed);
    }

    // Tests that a cancelled run leaves parked never start: their waits end with the run.
    [Test]
    public async Task CancelledRun_EndsTheWaitsOfTheTestsItLeftParked()
    {
        var harness = new DispatcherHarness();
        harness.Budget.Activity.IsObserved = true;
        var limiter = harness.Locks.GetLock(new LimitOfOne());
        using var cancellation = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdsKey = CreateTest("holds-key", constraints: KeyedInOrder(1, "K"));
        var waitsForKey = CreateTest("waits-for-key", constraints: KeyedInOrder(2, "K"));
        var limited = Enumerable.Range(0, 2).Select(i =>
        {
            var test = CreateTest($"limited-{i}");
            test.Context.ParallelLimiter = new LimitOfOne();
            harness.Coordinator.SetExecutionTask(test, release.Task);
            return test;
        }).ToArray();
        harness.Coordinator.SetExecutionTask(holdsKey, release.Task);

        var run = harness.RunAsync([holdsKey, waitsForKey, .. limited], cancellation.Token);
        try
        {
            await Task.WhenAll(
                harness.Coordinator.Started(holdsKey),
                Task.WhenAny(harness.Coordinator.Started(limited[0]), harness.Coordinator.Started(limited[1]))).WaitAsync(HangTimeout);
            await Assert.That(harness.Budget.Activity.WaitingForKeys).IsEqualTo(1);
            await Assert.That(limiter.Backlog).IsEqualTo(1);
            await cancellation.CancelAsync();
        }
        finally
        {
            release.TrySetResult();
        }

        await run;
        await Assert.That(harness.Coordinator.GetCallCount(waitsForKey)).IsEqualTo(0);
        await Assert.That(harness.Budget.Activity.WaitingForKeys).IsEqualTo(0);
        await Assert.That(limiter.Backlog).IsEqualTo(0);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var hang = new CancellationTokenSource(HangTimeout);
        while (!condition())
        {
            await Task.Delay(1, hang.Token);
        }
    }

    // ---------------------------------------------------------------- cancellation

    [Test]
    public async Task Cancellation_StopsStartingTests_AndLetsRunningOnesFinish()
    {
        var harness = new DispatcherHarness(maxParallelTests: 1);
        using var cancellation = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = CreateTest("running");
        var waiting = CreateTest("waiting");
        harness.Coordinator.SetExecutionTask(running, release.Task);

        var run = harness.RunAsync([running, waiting], cancellation.Token);
        await harness.Coordinator.Started(running).WaitAsync(HangTimeout);
        await cancellation.CancelAsync();
        release.SetResult();
        await run;

        await Assert.That(running.State).IsEqualTo(TestState.Passed);
        await Assert.That(waiting.State).IsEqualTo(TestState.NotStarted);
        await Assert.That(harness.Budget.AvailableSlots).IsEqualTo(1);
    }

    // The Cancel signal waits in the mailbox behind the first pass: the token itself must stop it.
    [Test]
    public async Task RunCancelledBeforeItStarts_StartsNothing()
    {
        var harness = new DispatcherHarness();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var first = CreateTest("first");
        var second = CreateTest("second");

        await harness.RunAsync([first, second], cancellation.Token);

        await Assert.That(harness.Coordinator.GetCallCount(first)).IsEqualTo(0);
        await Assert.That(harness.Coordinator.GetCallCount(second)).IsEqualTo(0);
        await Assert.That(first.State).IsEqualTo(TestState.NotStarted);
    }

    private sealed class LimitOfOne : IParallelLimit
    {
        public int Limit => 1;
    }

    private sealed class LimitOfTwo : IParallelLimit
    {
        public int Limit => 2;
    }

    private sealed class OtherLimitOfTwo : IParallelLimit
    {
        public int Limit => 2;
    }

#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
    private sealed class TwoToFour : IAdaptiveParallelLimit
    {
        public int Limit => 2;
        public int MinimumLimit => 1;
        public int MaximumLimit => 4;
    }
#pragma warning restore TUNITEXP001

    private sealed class LimitOfZero : IParallelLimit
    {
        public int Limit => 0;
    }

    private sealed class ThrowingLimit : IParallelLimit
    {
        public int Limit => throw new InvalidOperationException("no limit");
    }
}
