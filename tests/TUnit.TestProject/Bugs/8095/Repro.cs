using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8095;

/// <summary>
/// Regression test for https://github.com/thomhurst/TUnit/issues/8095.
///
/// Keyed <c>[NotInParallel("key")]</c> was enforced only by the keyed scheduler. An
/// unconstrained test with <c>[DependsOn]</c> on a keyed test ran it inline through
/// dependency recursion, which never took the key, so several key tests overlapped.
/// Each keyed test records the most key holders it saw; the check test asserts one.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
[NotInParallel(Key)]
public class Repro8095Keyed
{
    internal const string Key = "8095-key";

    // Only the first holder stays: until a second test holds the key, which only a broken key
    // allows, or until the hold ends. The hold only bounds how long an unfixed engine has to
    // show the bug, so a slow machine cannot make the fixed engine fail.
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(5);

    // Static fields are safe here: the engine test runs this class in its own process.
    private static int _holders;
    private static int _firstHolderClaimed;
    private static readonly TaskCompletionSource SecondHolder = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static int MaxHolders;

    private static async Task HoldKeyAsync()
    {
        var holders = Interlocked.Increment(ref _holders);
        int seen;
        while ((seen = Volatile.Read(ref MaxHolders)) < holders
               && Interlocked.CompareExchange(ref MaxHolders, holders, seen) != seen)
        {
        }

        try
        {
            if (holders > 1)
            {
                SecondHolder.TrySetResult();
            }
            else if (Interlocked.Exchange(ref _firstHolderClaimed, 1) == 0)
            {
                await Task.WhenAny(SecondHolder.Task, Task.Delay(Hold));
            }
        }
        finally
        {
            Interlocked.Decrement(ref _holders);
        }
    }

    [Test] public Task K1() => HoldKeyAsync();
    [Test] public Task K2() => HoldKeyAsync();
    [Test] public Task K3() => HoldKeyAsync();
    [Test] public Task K4() => HoldKeyAsync();
}

[EngineTest(ExpectedResult.Pass)]
public class Repro8095Dependents
{
    [Test, DependsOn(typeof(Repro8095Keyed), nameof(Repro8095Keyed.K1))] public Task P1() => Task.CompletedTask;
    [Test, DependsOn(typeof(Repro8095Keyed), nameof(Repro8095Keyed.K2))] public Task P2() => Task.CompletedTask;
    [Test, DependsOn(typeof(Repro8095Keyed), nameof(Repro8095Keyed.K3))] public Task P3() => Task.CompletedTask;

    [Test]
    [DependsOn(nameof(P1)), DependsOn(nameof(P2)), DependsOn(nameof(P3))]
    [DependsOn(typeof(Repro8095Keyed), nameof(Repro8095Keyed.K4))]
    public async Task KeyNeverHeldTwice()
    {
        await Assert.That(Repro8095Keyed.MaxHolders)
            .IsEqualTo(1)
            .Because("tests sharing a [NotInParallel] key must not overlap, even when a dependent runs them");
    }
}
