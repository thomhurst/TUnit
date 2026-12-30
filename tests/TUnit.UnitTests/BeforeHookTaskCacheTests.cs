#if NET

using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class BeforeHookTaskCacheTests
{
    // Only bounds a hang: a healthy run finishes in milliseconds.
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The test that is told it started the hooks keeps its parallel slot for them, so it must be the one
    /// that runs them. Callers race to start the hooks, which this repeats because a race cannot be forced:
    /// a pass does not prove that there is none.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OnlyTheCallerThatRunsTheHooks_IsToldThatItStartedThem(bool session)
    {
        const int callers = 4;
        const int rounds = 2_000;
        var caches = Enumerable.Range(0, rounds).Select(_ => new BeforeHookTaskCache()).ToArray();
        var ranOn = new int[rounds];
        var startedOn = new int[rounds];
        var starts = new int[rounds];
        using var barrier = new Barrier(callers);

        // Threads of their own, so that a thread identifies a caller.
        await Task.WhenAll(Enumerable.Range(0, callers).Select(_ => Task.Factory.StartNew(() =>
        {
            for (var i = 0; i < rounds; i++)
            {
                var round = i;
                barrier.SignalAndWait(HangTimeout);

                ValueTask Run()
                {
                    ranOn[round] = Environment.CurrentManagedThreadId;
                    return default;
                }

                bool startedHere;
                var hooks = session
                    ? caches[i].GetOrCreateBeforeTestSessionTask(_ => Run(), CancellationToken.None, out startedHere)
                    : caches[i].GetOrCreateBeforeAssemblyTask(typeof(object).Assembly, (_, _) => Run(), CancellationToken.None, out startedHere);

                hooks.GetAwaiter().GetResult();

                if (startedHere)
                {
                    startedOn[round] = Environment.CurrentManagedThreadId;
                    Interlocked.Increment(ref starts[round]);
                }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))).WaitAsync(HangTimeout);

        await Assert.That(starts.All(x => x == 1)).IsTrue();
        await Assert.That(startedOn.SequenceEqual(ranOn)).IsTrue();
    }

    [Test]
    public async Task HooksThatBlock_DoNotHoldUpThoseOfAnotherScope()
    {
        var cache = new BeforeHookTaskCache();
        using var release = new ManualResetEventSlim();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Factory.StartNew(() => cache.GetOrCreateBeforeAssemblyTask(typeof(object).Assembly, (_, _) =>
        {
            blocked.SetResult();
            release.Wait(HangTimeout);
            return default;
        }, CancellationToken.None, out _), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            await blocked.Task.WaitAsync(HangTimeout);
            await Task.Run(() => cache.GetOrCreateBeforeAssemblyTask(typeof(BeforeHookTaskCacheTests).Assembly, (_, _) => default, CancellationToken.None, out _).AsTask())
                .WaitAsync(HangTimeout);
            await Assert.That(first.IsCompleted).IsFalse();
        }
        finally
        {
            release.Set();
        }

        await first.WaitAsync(HangTimeout);
    }
}

#endif
