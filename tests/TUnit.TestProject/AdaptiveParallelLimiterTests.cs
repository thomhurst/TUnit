#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
using System.Threading;
using System.Threading.Tasks;
using TUnit.Core.Interfaces;

namespace TUnit.TestProject;

/// <summary>
/// Tests that wait, behind a [ParallelLimiter] whose limit TUnit adjusts. More of them at once
/// finish more per second, so the run ends with a limit above the one it started at. The log
/// line that ends the run says where the limit went.
/// </summary>
[ParallelLimiter<StartsAtTwo>]
public class AdaptiveParallelLimiterTests
{
    private static int _running;
    private static int _mostRunning;

    [Test]
    [Repeat(199)]
    public async Task Waits_Behind_An_Adaptive_Limiter()
    {
        var running = Interlocked.Increment(ref _running);

        try
        {
            int most;
            while (running > (most = Volatile.Read(ref _mostRunning)))
            {
                Interlocked.CompareExchange(ref _mostRunning, running, most);
            }

            await Task.Delay(100);

            // The limiter never admits more than its highest limit, whatever it has been raised to.
            await Assert.That(running).IsLessThanOrEqualTo(new StartsAtTwo().MaximumLimit);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    [After(Class)]
    public static void Report() => Console.WriteLine($"Most tests inside the adaptive limiter at once: {Volatile.Read(ref _mostRunning)}");

    public sealed class StartsAtTwo : IAdaptiveParallelLimit
    {
        public int Limit => 2;

        public int MinimumLimit => 1;

        public int MaximumLimit => 12;
    }
}
