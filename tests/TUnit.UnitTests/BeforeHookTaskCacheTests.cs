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

        await Assert.That(cache.Opening(SomeAssembly)).IsNull();
        var ended = cache.WhenOpeningEnds(SomeAssembly);

        var run = cache.GetOrCreateBeforeAssemblyTask(SomeAssembly, (_, _) => new ValueTask(hooks.Task), CancellationToken.None);

        await Assert.That(cache.Opening(SomeAssembly)).IsNotNull();
        await Assert.That(ended.IsCompleted).IsFalse();

        hooks.SetResult();
        await run;
        await ended.WaitAsync(TimeSpan.FromSeconds(30));
        await Assert.That(cache.Opening(SomeAssembly)!.IsCompleted).IsTrue();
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
