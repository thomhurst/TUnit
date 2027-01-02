using System.Reflection;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

/// <summary>
/// The dispatcher parks the other tests of a class or assembly while its first test runs the
/// Before hooks; it learns from the cache whether they started and when they end.
/// </summary>
public class BeforeHookTaskCacheTests
{
    private static readonly Assembly SomeAssembly = typeof(BeforeHookTaskCacheTests).Assembly;

    [Test]
    public async Task AssemblyHooks_AreAnOpeningOnlyOnceStarted_AndSignalTheirEnd_EvenWhenAskedBefore()
    {
        var cache = new BeforeHookTaskCache();
        var hooks = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Assert.That(cache.Opening(SomeAssembly) is null).IsTrue();
        var ended = cache.WhenOpeningEnds(SomeAssembly);

        var run = cache.GetOrCreateBeforeAssemblyTask(SomeAssembly, (_, _) => new ValueTask(hooks.Task), CancellationToken.None);

        await Assert.That(cache.Opening(SomeAssembly) is not null).IsTrue();
        await Assert.That(ended.IsCompleted).IsFalse();

        hooks.SetResult();
        await run;
        await ended.WaitAsync(TimeSpan.FromSeconds(30));
        await Assert.That(cache.Opening(SomeAssembly)!.IsCompleted).IsTrue();
    }

    // The dispatcher asks from its only thread: a hook still in its synchronous part (for
    // example StartContainer().Wait()) must read as "not started yet", never block the caller.
    [Test]
    public async Task Opening_DoesNotWaitForHooksStillRunningSynchronously()
    {
        var cache = new BeforeHookTaskCache();
        using var hookMayReturn = new ManualResetEventSlim();
        using var hookRunning = new ManualResetEventSlim();
        var creating = Task.Run(() => cache.GetOrCreateBeforeAssemblyTask(
            SomeAssembly,
            (_, _) =>
            {
                hookRunning.Set();
                hookMayReturn.Wait(TimeSpan.FromMinutes(1));
                return default;
            },
            CancellationToken.None).AsTask());

        try
        {
            await Assert.That(hookRunning.Wait(TimeSpan.FromMinutes(1))).IsTrue();

            // Asked on this thread: were it to wait for the hook, it would only answer once the
            // hook gave up waiting and returned, and the answer would then not be null.
            var opening = cache.Opening(SomeAssembly);
            await Assert.That(opening is null).IsTrue();
        }
        finally
        {
            hookMayReturn.Set();
            await creating;
        }

        await Assert.That(cache.Opening(SomeAssembly) is not null).IsTrue();
    }

    [Test]
    public async Task FailedAssemblyHooks_StillEndTheOpening()
    {
        var cache = new BeforeHookTaskCache();
        _ = cache.GetOrCreateBeforeAssemblyTask(
            SomeAssembly,
            (_, _) => new ValueTask(Task.FromException(new InvalidOperationException("hook failed"))),
            CancellationToken.None);

        await cache.WhenOpeningEnds(SomeAssembly).WaitAsync(TimeSpan.FromSeconds(30));
    }
}
