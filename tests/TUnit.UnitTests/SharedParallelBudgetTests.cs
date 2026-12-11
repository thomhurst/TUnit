using TUnit.Core.Interfaces;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class SharedParallelBudgetTests
{
    [Test]
    // Alone, a process has the whole budget.
    [Arguments(8, 1, 0, 8)]
    // Three processes on a 4-processor runner: 3 + 3 + 2.
    [Arguments(8, 3, 0, 3)]
    [Arguments(8, 3, 1, 3)]
    [Arguments(8, 3, 2, 2)]
    [Arguments(36, 2, 0, 18)]
    [Arguments(36, 2, 1, 18)]
    // More processes than the budget has tests: nobody is starved.
    [Arguments(2, 5, 0, 1)]
    [Arguments(2, 5, 4, 1)]
    public async Task Part_Is_An_Equal_Share_And_Never_Less_Than_One(int budget, int members, int position, int expected)
    {
        await Assert.That(SharedParallelBudget.GetPart(budget, members, position)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(8, 1)]
    [Arguments(8, 3)]
    [Arguments(36, 5)]
    [Arguments(7, 7)]
    public async Task Parts_Add_Up_To_The_Budget(int budget, int members)
    {
        var total = Enumerable.Range(0, members).Sum(position => SharedParallelBudget.GetPart(budget, members, position));

        await Assert.That(total).IsEqualTo(budget);
    }

    [Test]
    public async Task Members_Count_Each_Other_And_Agree_On_Their_Order()
    {
        using var directory = new TemporaryDirectory();

        // A clock past the grace period, so every file is opened to see whether it is held.
        using var first = SharedParallelBudgetMembership.Join(directory.Path, Later);
        await Assert.That(first.CountMembers()).IsEqualTo((1, 0));

        using var second = SharedParallelBudgetMembership.Join(directory.Path, Later);
        using var third = SharedParallelBudgetMembership.Join(directory.Path, Later);

        var counts = new[] { first.CountMembers(), second.CountMembers(), third.CountMembers() };

        await Assert.That(counts.Select(x => x.Members)).IsEquivalentTo([3, 3, 3]);
        await Assert.That(counts.Select(x => x.Position).Order()).IsEquivalentTo([0, 1, 2]);
    }

    [Test]
    public async Task A_Member_That_Leaves_Is_No_Longer_Counted()
    {
        using var directory = new TemporaryDirectory();
        using var first = SharedParallelBudgetMembership.Join(directory.Path, Later);
        var second = SharedParallelBudgetMembership.Join(directory.Path, Later);

        await Assert.That(first.CountMembers().Members).IsEqualTo(2);

        second.Dispose();

        await Assert.That(first.CountMembers()).IsEqualTo((1, 0));
    }

    [Test]
    public async Task A_File_Left_By_A_Killed_Process_Is_Not_Counted_And_Is_Removed()
    {
        using var directory = new TemporaryDirectory();
        using var member = SharedParallelBudgetMembership.Join(directory.Path, Later);

        // What a process that was killed leaves behind: its file, held by nobody.
        var leftover = Path.Combine(directory.Path, "00000000000000000000000000000000.member");
        File.WriteAllBytes(leftover, []);

        await Assert.That(member.CountMembers()).IsEqualTo((1, 0));
        await Assert.That(File.Exists(leftover)).IsFalse();
    }

    [Test]
    public async Task A_New_File_Counts_As_A_Member_Without_Being_Opened()
    {
        using var directory = new TemporaryDirectory();

        // A clock that stands still at a time before the file is written, so the file is
        // inside the grace period however long this test takes.
        var now = DateTime.UtcNow;
        using var member = SharedParallelBudgetMembership.Join(directory.Path, () => now);

        // A process that has created its file and not locked it yet.
        var joining = Path.Combine(directory.Path, "00000000000000000000000000000000.member");
        File.WriteAllBytes(joining, []);

        await Assert.That(member.CountMembers()).IsEqualTo((2, 1));
        await Assert.That(File.Exists(joining)).IsTrue();
    }

    [Test]
    public async Task A_Member_Whose_File_Was_Deleted_Joins_Again()
    {
        using var directory = new TemporaryDirectory();
        using var first = SharedParallelBudgetMembership.Join(directory.Path, Later);
        using var second = SharedParallelBudgetMembership.Join(directory.Path, Later);

        if (OperatingSystem.IsWindows())
        {
            // Windows does not let a file that is held open be deleted, so this cannot happen there.
            return;
        }

        foreach (var file in Directory.GetFiles(directory.Path))
        {
            File.Delete(file);
        }

        await Assert.That(first.CountMembers().Members).IsEqualTo(1);
        await Assert.That(second.CountMembers().Members).IsEqualTo(2);
        await Assert.That(first.CountMembers().Members).IsEqualTo(2);
    }

    [Test]
    public async Task Directory_Name_Is_Safe_Whatever_The_Budget_Is_Called()
    {
        var directory = SharedParallelBudget.GetDirectory("ci/job:1234 *?");

        await Assert.That(Path.GetFileName(directory)).Matches("^[0-9A-F]{16}$");
        await Assert.That(SharedParallelBudget.GetDirectory("ci/job:1234 *?")).IsEqualTo(directory);
        await Assert.That(SharedParallelBudget.GetDirectory("another")).IsNotEqualTo(directory);
    }

    [Test]
    public async Task Summary_Says_How_Many_Processes_Shared_The_Budget()
    {
        await Assert.That(SharedParallelBudget.FormatSummary("ci", budget: 8, lowestPart: 2, highestPart: 8, mostMembers: 3))
            .IsEqualTo("Shared parallel budget 'ci': up to 3 test processes shared a budget of 8, and this one ran at most 2 to 8 tests in parallel");

        await Assert.That(SharedParallelBudget.FormatSummary("ci", budget: 8, lowestPart: 8, highestPart: 8, mostMembers: 1, processName: "Suite.Tests, net10.0"))
            .IsEqualTo("Shared parallel budget 'ci' (Suite.Tests, net10.0): no other test process shared the budget of 8, so this one ran at most 8 tests in parallel");

        await Assert.That(SharedParallelBudget.FormatSummary("ci", budget: 8, lowestPart: 8, highestPart: 8, mostMembers: 1))
            .IsEqualTo("Shared parallel budget 'ci': no other test process shared the budget of 8, so this one ran at most 8 tests in parallel");
    }

    [Test]
    public async Task Ceiling_Holds_A_Fixed_Budget_Below_Its_Limit_And_Gives_It_Back()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(8, 8, 8, SharedBudget: 8));

        await Assert.That(limiter.SetCeiling(3)).IsEqualTo(3);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(3);

        await Assert.That(limiter.SetCeiling(0)).IsEqualTo(1);

        await Assert.That(limiter.SetCeiling(8)).IsEqualTo(8);
        await Assert.That(limiter.AvailableSlots).IsEqualTo(8);
    }

    [Test]
    public async Task Ceiling_And_Adaptive_Limit_Combine_To_The_Lower_Of_The_Two()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));

        limiter.SetCeiling(4);
        await Assert.That(limiter.SetLimit(12)).IsEqualTo(4);

        await Assert.That(limiter.SetLimit(2)).IsEqualTo(2);

        // The limit adaptive parallelism asked for is kept for when the ceiling goes.
        limiter.SetLimit(12);
        await Assert.That(limiter.SetCeiling(8)).IsEqualTo(8);
        await Assert.That(limiter.SetCeiling(int.MaxValue)).IsEqualTo(12);
    }

    [Test]
    public async Task Slot_Changes_Are_Counted_Even_When_The_Number_Comes_Back()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));
        var start = limiter.SlotChanges;

        // Another process joins and leaves between two samples: 8 slots before and after.
        limiter.SetCeiling(4);
        limiter.SetCeiling(8);

        await Assert.That(limiter.CurrentLimit).IsEqualTo(8);
        await Assert.That(limiter.SlotChanges).IsEqualTo(start + 2);

        // A ceiling above the limit in force changes nothing, and neither does asking for
        // the same limit again.
        limiter.SetCeiling(20);
        limiter.SetLimit(8);
        await Assert.That(limiter.SlotChanges).IsEqualTo(start + 2);

        limiter.SetLimit(6);
        await Assert.That(limiter.SlotChanges).IsEqualTo(start + 3);
    }

    [Test]
    public async Task A_Lowered_Ceiling_Takes_Slots_Back_As_Tests_Finish()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(4, 4, 4, SharedBudget: 4));

        for (var i = 0; i < 4; i++)
        {
            await limiter.WaitAsync(CancellationToken.None);
        }

        limiter.SetCeiling(2);

        // Two of the four running tests finish: their slots leave the budget.
        limiter.Release();
        limiter.Release();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(0);

        limiter.Release();
        limiter.Release();
        await Assert.That(limiter.AvailableSlots).IsEqualTo(2);
    }

    [Test]
    public async Task A_Fixed_Limit_Is_Held_To_Its_Share()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(8, 8, 8, SharedBudget: 8));

        await Assert.That(limiter.SetShare(4)).IsEqualTo(4);
        await Assert.That(limiter.SetLimit(8)).IsEqualTo(4);
        await Assert.That(limiter.SetShare(8)).IsEqualTo(8);
    }

    [Test]
    public async Task An_Adaptive_Limit_Comes_Down_To_A_Share_That_Shrinks_And_Is_Free_To_Move_From_There()
    {
        // The report in #7915 on the shared budget: an equal part that adaptive parallelism
        // could never exceed made a suite that waits on I/O slower, on a machine at half load.
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));

        // Another process joins: room is made for it at once.
        await Assert.That(limiter.SetShare(4)).IsEqualTo(4);

        // The machine has headroom, so adaptive parallelism takes the limit back up, past the share.
        await Assert.That(limiter.SetLimit(8)).IsEqualTo(8);
        await Assert.That(limiter.SetLimit(12)).IsEqualTo(12);

        // The same share again changes nothing, and neither does a larger one: the policy
        // decides how far the limit returns.
        await Assert.That(limiter.SetShare(4)).IsEqualTo(12);
        await Assert.That(limiter.SetShare(8)).IsEqualTo(12);

        // A third process joins.
        await Assert.That(limiter.SetShare(3)).IsEqualTo(3);
    }

    [Test]
    public async Task A_Share_Never_Takes_An_Adaptive_Limit_Below_Its_Lowest()
    {
        var limiter = new MaxParallelismLimiter(() => new ParallelismLimits(Initial: 8, Minimum: 2, Maximum: 32, SharedBudget: 8));

        await Assert.That(limiter.SetShare(1)).IsEqualTo(2);
    }

    [Test]
    public async Task Summary_With_Adaptive_Parallelism_Says_The_Part_Is_Where_The_Limit_Started()
    {
        // The adaptive summary in #7915 said the limit "stayed at 8" while this line said
        // the process ran at most 4.
        await Assert.That(SharedParallelBudget.FormatSummary("ci", budget: 8, lowestPart: 2, highestPart: 4, mostMembers: 3, adaptive: true))
            .IsEqualTo("Shared parallel budget 'ci': up to 3 test processes shared a budget of 8, and this one had a part of 2 to 4 tests in parallel (the part grows as other processes finish), which is where its adaptive limit starts");
    }

    [Test]
    public async Task A_Member_That_Has_Left_Does_Not_Join_Again()
    {
        using var directory = new TemporaryDirectory();
        var member = SharedParallelBudgetMembership.Join(directory.Path, Later);

        member.Dispose();

        // A count that was already under way when the process left the budget.
        await Assert.That(member.CountMembers()).IsEqualTo((1, 0));
        await Assert.That(Directory.GetFiles(directory.Path)).IsEmpty();
    }

    // Far enough ahead of the files' timestamps that none of them counts as just created.
    private static DateTime Later() => DateTime.UtcNow + TimeSpan.FromHours(1);

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tunit-tests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: the operating system clears the temporary directory.
            }
        }
    }
}
