using System.Collections.Concurrent;
using System.Diagnostics;

namespace TUnit.TestProject.Bugs.SchedulerRedesign.SkippedDependentTeardown;

/// <summary>
/// A test skipped because its dependency failed still ends its class: its After(Class) hook
/// runs in that test's teardown. The hook must respect the class's constraints, so it cannot
/// overlap a test they keep apart (#3044, #7338).
/// </summary>
/// <remarks>
/// Each variant has a class whose last test is skipped and whose After(Class) hook takes a
/// moment, and a class it must not overlap. The checker waits for both and compares the
/// recorded intervals. Run per variant; the failing test and the skip are expected.
/// </remarks>
internal static class Intervals
{
    private static readonly ConcurrentBag<(string Name, long Start, long End)> Recorded = [];

    public static async Task RecordAsync(string name, TimeSpan duration)
    {
        var start = Stopwatch.GetTimestamp();
        await Task.Delay(duration);
        Recorded.Add((name, start, Stopwatch.GetTimestamp()));
    }

    public static async Task AssertApartAsync(string first, string second)
    {
        var a = Recorded.Where(x => x.Name == first).ToList();
        var b = Recorded.Where(x => x.Name == second).ToList();
        await Assert.That(a).IsNotEmpty();
        await Assert.That(b).IsNotEmpty();
        var overlaps = a.SelectMany(x => b.Where(y => x.Start < y.End && y.Start < x.End)).Count();
        await Assert.That(overlaps).IsEqualTo(0).Because($"{first} must not overlap {second}");
    }
}

public abstract class EndsWithASkippedTest
{
    [Test]
    public void Fails() => throw new InvalidOperationException("Fails on purpose so that Dependent is skipped.");

    [Test, DependsOn(nameof(Fails))]
    public void Dependent()
    {
    }
}

[ParallelGroup("SchedulerRedesign-S1-A")]
[InheritsTests]
public class GroupA : EndsWithASkippedTest
{
    [After(Class)]
    public static Task AfterClass() => Intervals.RecordAsync("group-a-after-class", TimeSpan.FromMilliseconds(500));
}

[ParallelGroup("SchedulerRedesign-S1-B")]
public class GroupB
{
    [Test, Repeat(2)]
    public Task Runs() => Intervals.RecordAsync("group-b", TimeSpan.FromMilliseconds(300));
}

public class GroupChecker
{
    [Test]
    [DependsOn(typeof(GroupA), nameof(EndsWithASkippedTest.Dependent), ProceedOnFailure = true)]
    [DependsOn(typeof(GroupB), nameof(GroupB.Runs))]
    public Task GroupAAfterClass_DoesNotOverlapGroupB() => Intervals.AssertApartAsync("group-a-after-class", "group-b");
}

[NotInParallel("SchedulerRedesign-S1-key")]
[InheritsTests]
public class KeyA : EndsWithASkippedTest
{
    [After(Class)]
    public static Task AfterClass() => Intervals.RecordAsync("key-a-after-class", TimeSpan.FromMilliseconds(500));
}

[NotInParallel("SchedulerRedesign-S1-key")]
public class KeyB
{
    [Test, Repeat(2)]
    public Task Runs() => Intervals.RecordAsync("key-b", TimeSpan.FromMilliseconds(300));
}

public class KeyChecker
{
    [Test]
    [DependsOn(typeof(KeyA), nameof(EndsWithASkippedTest.Dependent), ProceedOnFailure = true)]
    [DependsOn(typeof(KeyB), nameof(KeyB.Runs))]
    public Task KeyAAfterClass_DoesNotOverlapKeyB() => Intervals.AssertApartAsync("key-a-after-class", "key-b");
}

[InheritsTests]
public class GlobalA : EndsWithASkippedTest
{
    [After(Class)]
    public static Task AfterClass() => Intervals.RecordAsync("global-a-after-class", TimeSpan.FromMilliseconds(500));
}

[NotInParallel]
public class GlobalB
{
    [Test, Repeat(2)]
    public Task Runs() => Intervals.RecordAsync("global-b", TimeSpan.FromMilliseconds(300));
}

public class GlobalChecker
{
    [Test]
    [DependsOn(typeof(GlobalA), nameof(EndsWithASkippedTest.Dependent), ProceedOnFailure = true)]
    [DependsOn(typeof(GlobalB), nameof(GlobalB.Runs))]
    public Task GlobalAAfterClass_DoesNotOverlapGlobalB() => Intervals.AssertApartAsync("global-a-after-class", "global-b");
}
