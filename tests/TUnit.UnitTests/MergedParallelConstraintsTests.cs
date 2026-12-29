using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Engine.Models;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using TUnit.Engine.Utilities;

namespace TUnit.UnitTests;

/// <summary>
/// A test can carry more than one <see cref="NotInParallelConstraint"/>:
/// <c>DiscoveredTestContext.AddParallelConstraint</c> is public API, so an attribute of a
/// user's own can add one beside the <c>[NotInParallel]</c> attribute's. Grouping used to take
/// the first and discard the rest, which let two tests that share a discarded key overlap.
/// </summary>
public class MergedParallelConstraintsTests
{
    // The whole point of the merge: a test asking for A and B must be blocked by a test that
    // holds B. Asserting on the grouped key list alone would pass without the gate agreeing,
    // so the grouped keys are handed to the real gate here.
    [Test]
    public async Task TestWithTwoKeyedConstraints_IsBlockedByATestHoldingItsSecondKey()
    {
        var both = CreateTest("holds-a-and-b", NotInParallel("A"), NotInParallel("B"));
        var onlyB = CreateTest("holds-b", NotInParallel("B"));

        var grouped = await Group(both, onlyB);

        var gate = CreateGate();
        await Assert.That(TryTake(gate, grouped, onlyB)).IsTrue();
        await Assert.That(TryTake(gate, grouped, both)).IsFalse();

        // And once B is given back, the waiter is started with both of its keys held.
        var started = gate.Release(KeysOf(grouped, onlyB));
        await Assert.That(started).IsNotNull();
        await Assert.That(started!.Count).IsEqualTo(1);
        await Assert.That(started[0].TestId).IsEqualTo("holds-a-and-b");
    }

    [Test]
    public async Task TwoKeyedConstraints_AreMergedIntoOneKeyedEntry()
    {
        var test = CreateTest("merged", NotInParallel("A"), NotInParallel("B"));

        var grouped = await Group(test);

        await Assert.That(grouped.KeyedNotInParallel.Length).IsEqualTo(1);
        await Assert.That(grouped.KeyedNotInParallel[0].ConstraintKeys).IsEquivalentTo(["A", "B"]);
        await Assert.That(grouped.NotInParallel).IsEmpty();
        await Assert.That(grouped.Parallel).IsEmpty();
    }

    [Test]
    public async Task DuplicateKeysAcrossConstraints_AreNotRepeated()
    {
        var test = CreateTest("duplicate", NotInParallel("A", "B"), NotInParallel("B", "C"));

        var grouped = await Group(test);

        await Assert.That(grouped.KeyedNotInParallel[0].ConstraintKeys).IsEquivalentTo(["A", "B", "C"]);
    }

    // A keyless [NotInParallel] means "not in parallel with anything", which is not a key at
    // all. It must win whichever side of a keyed constraint it was added on: the test runs
    // alone under the global exclusion lock, which also keeps out holders of its keys.
    [Test]
    public async Task KeylessConstraint_AfterAKeyedOne_StillRunsTheTestAlone()
    {
        var test = CreateTest("keyed-then-keyless", NotInParallel("A"), NotInParallel());

        var grouped = await Group(test);

        await Assert.That(grouped.NotInParallel).IsEquivalentTo([test]);
        await Assert.That(grouped.KeyedNotInParallel).IsEmpty();
    }

    [Test]
    public async Task KeylessConstraint_BeforeAKeyedOne_StillRunsTheTestAlone()
    {
        var test = CreateTest("keyless-then-keyed", NotInParallel(), NotInParallel("A"));

        var grouped = await Group(test);

        await Assert.That(grouped.NotInParallel).IsEquivalentTo([test]);
        await Assert.That(grouped.KeyedNotInParallel).IsEmpty();
    }

    [Test]
    public async Task MergedConstraints_TakeTheEarliestOrder()
    {
        var late = CreateTest("late", NotInParallel("K", order: 20));
        var early = CreateTest("early", NotInParallel("K", order: 20), NotInParallel("K", order: 1));

        var grouped = await Group(late, early);

        // A lower Order runs first, so the merged test gets the lower scheduler rank.
        var ranks = grouped.KeyedNotInParallel.ToDictionary(t => t.Test.TestId, t => t.Priority);
        await Assert.That(ranks["early"]).IsLessThan(ranks["late"]);
    }

    // Inside a [ParallelGroup] a keyless [NotInParallel] becomes a synthetic key of the group's
    // own. Keys the test asked for as well are kept beside it: the gate is session-wide, so a
    // dynamic batch's keyed test outside the group is still excluded.
    [Test]
    public async Task InAParallelGroup_KeylessAndKeyedConstraints_BothBecomeKeys()
    {
        var test = CreateTest("grouped", new ParallelGroupConstraint("G", 0), NotInParallel("A"), NotInParallel());

        var grouped = await Group(test);

        await Assert.That(grouped.ConstrainedParallelGroups.Count).IsEqualTo(1);
        var keys = grouped.ConstrainedParallelGroups["G"].KeyedTests[0].ConstraintKeys;
        await Assert.That(keys).Contains("A");
        await Assert.That(keys).Contains(ConstraintReport.ParallelGroupKey("G"));
    }

    [Test]
    public async Task InAParallelGroup_TwoKeyedConstraints_AreMerged()
    {
        var test = CreateTest("grouped-keyed", new ParallelGroupConstraint("G", 0), NotInParallel("A"), NotInParallel("B"));

        var grouped = await Group(test);

        var keys = grouped.ConstrainedParallelGroups["G"].KeyedTests[0].ConstraintKeys;
        await Assert.That(keys).IsEquivalentTo(["A", "B"]);
    }

    // The single-constraint path is the normal one and must be untouched.
    [Test]
    public async Task ASingleConstraint_IsUnchanged()
    {
        var keyed = CreateTest("keyed", NotInParallel("A"));
        var keyless = CreateTest("keyless", NotInParallel());
        var free = CreateTest("free");

        var grouped = await Group(keyed, keyless, free);

        await Assert.That(grouped.KeyedNotInParallel.Length).IsEqualTo(1);
        await Assert.That(grouped.KeyedNotInParallel[0].ConstraintKeys).IsEquivalentTo(["A"]);
        await Assert.That(grouped.NotInParallel).IsEquivalentTo([keyless]);
        await Assert.That(grouped.Parallel).IsEquivalentTo([free]);
    }

    // Merging constraints does not merge attribute scopes. A method-level [NotInParallel] still
    // replaces the class-level one before any constraint is built, so this change does not
    // quietly implement the opt-in key inheritance discussed in #5016.
    [Test]
    public async Task AMethodLevelAttribute_StillReplacesTheClassLevelOne()
    {
        // Method attributes come first, as ReflectionAttributeExtractor orders them.
        var filtered = ScopedAttributeFilter.FilterScopedAttributes<ITestDiscoveryEventReceiver>(
        [
            new NotInParallelAttribute("Method"),
            new NotInParallelAttribute("Class")
        ]);

        await Assert.That(filtered.Length).IsEqualTo(1);
        await Assert.That(((NotInParallelAttribute)filtered[0]).ConstraintKeys).IsEquivalentTo(["Method"]);
    }

    private static NotInParallelConstraint NotInParallel(params string[] keys)
        => new(keys);

    private static NotInParallelConstraint NotInParallel(string key, int order)
        => new([key]) { Order = order };

    private static AbstractExecutableTest CreateTest(string testId, params IParallelConstraint[] constraints)
    {
        var test = TestRunnerTests.CreateTest(testId);
        foreach (var constraint in constraints)
        {
            ((ITestParallelization)test.Context).AddConstraint(constraint);
        }

        return test;
    }

    private static async Task<GroupedTests> Group(params AbstractExecutableTest[] tests)
    {
        var service = new TestGroupingService(ConstraintKeySchedulerTests.CreateQuietLogger());
        return await service.GroupTestsByConstraintsAsync(tests);
    }

    private static ConstraintKeyGate CreateGate() => new(new MaxParallelismLimiter(() => 16));

    private static IReadOnlyList<string> KeysOf(GroupedTests grouped, AbstractExecutableTest test)
    {
        foreach (var entry in grouped.KeyedNotInParallel)
        {
            if (ReferenceEquals(entry.Test, test))
            {
                return entry.ConstraintKeys;
            }
        }

        throw new InvalidOperationException($"'{test.TestId}' was not grouped as a keyed NotInParallel test.");
    }

    private static bool TryTake(ConstraintKeyGate gate, GroupedTests grouped, AbstractExecutableTest test)
        => gate.TryTakeOrQueue(new WaitingTest
        {
            TestId = test.TestId,
            ConstraintKeys = KeysOf(grouped, test),
            StartSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
            Priority = 0
        });
}
