using System.Collections.Concurrent;

namespace TUnit.TestProject.Bugs.SchedulerRedesign.MultiKeyOrder;

/// <summary>
/// A test with two [NotInParallel] keys and the lowest Order must not be overtaken again and
/// again by later single-key tests while it waits for one of its keys (#7088 family).
/// </summary>
/// <remarks>
/// <see cref="Holder"/> takes key B first, so <see cref="Tests.BothKeys"/> has to wait. The
/// checker reports how many tests with a later Order started before it.
/// </remarks>
internal static class StartOrder
{
    public static readonly ConcurrentQueue<string> Started = new();
}

public class Holder
{
    [Test, NotInParallel("SchedulerRedesign-S6-B", Order = 0)]
    public async Task HoldsB()
    {
        StartOrder.Started.Enqueue(nameof(HoldsB));
        await Task.Delay(300);
    }
}

public class Tests
{
    [Test, NotInParallel(["SchedulerRedesign-S6-A", "SchedulerRedesign-S6-B"], Order = 1)]
    public Task BothKeys() => RunAsync(nameof(BothKeys));

    [Test, NotInParallel("SchedulerRedesign-S6-A", Order = 2)]
    public Task A2() => RunAsync(nameof(A2));

    [Test, NotInParallel("SchedulerRedesign-S6-B", Order = 3)]
    public Task B3() => RunAsync(nameof(B3));

    [Test, NotInParallel("SchedulerRedesign-S6-A", Order = 4)]
    public Task A4() => RunAsync(nameof(A4));

    [Test, NotInParallel("SchedulerRedesign-S6-B", Order = 5)]
    public Task B5() => RunAsync(nameof(B5));

    [Test, NotInParallel("SchedulerRedesign-S6-A", Order = 6)]
    public Task A6() => RunAsync(nameof(A6));

    [Test, NotInParallel("SchedulerRedesign-S6-B", Order = 7)]
    public Task B7() => RunAsync(nameof(B7));

    private static async Task RunAsync(string name)
    {
        StartOrder.Started.Enqueue(name);
        await Task.Delay(100);
    }
}

public class Checker
{
    [Test]
    [DependsOn(typeof(Tests), nameof(Tests.B7))]
    [DependsOn(typeof(Tests), nameof(Tests.BothKeys))]
    [DependsOn(typeof(Tests), nameof(Tests.A6))]
    public async Task BothKeys_IsOvertakenByAtMostOneTest()
    {
        var order = StartOrder.Started.ToArray();
        var overtakenBy = Array.IndexOf(order, nameof(Tests.BothKeys)) - Array.IndexOf(order, nameof(Holder.HoldsB)) - 1;
        Console.WriteLine($"Start order: {string.Join(", ", order)}; BothKeys overtaken by {overtakenBy}");

        // A2 may start while BothKeys waits for B: it does not hold B back.
        await Assert.That(overtakenBy).IsLessThanOrEqualTo(1);
    }
}
