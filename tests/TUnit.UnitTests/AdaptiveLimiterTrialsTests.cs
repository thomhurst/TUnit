#pragma warning disable TUNITEXP001 // Adaptive parallel limits are experimental
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Logging;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveLimiterTrialsTests
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    [Test]
    public async Task A_Fixed_Limiter_Is_Not_Adaptive_And_Counts_Nothing()
    {
        var provider = new ParallelLimitLockProvider();
        var fixedLock = provider.GetLock(new FixedLimit());

        await fixedLock.EnterAsync(CancellationToken.None);
        fixedLock.Exit(testFailed: true);

        await Assert.That(fixedLock.IsAdaptive).IsFalse();
        await Assert.That(fixedLock.FinishedTests).IsEqualTo(0);
        await Assert.That(fixedLock.FailedTests).IsEqualTo(0);
        await Assert.That(provider.AdaptiveLocks).IsEmpty();
    }

    [Test]
    public async Task An_Adaptive_Limiter_Starts_At_Its_Limit_And_Is_Kept_Within_Its_Bounds()
    {
        var provider = new ParallelLimitLockProvider();
        var created = 0;
        provider.AdaptiveLockCreated = () => created++;

        var adaptiveLock = provider.GetLock(new FourToSixteen());

        await Assert.That(provider.GetLock(new FourToSixteen())).IsSameReferenceAs(adaptiveLock);
        await Assert.That(created).IsEqualTo(1);
        await Assert.That(provider.AdaptiveLocks).IsEquivalentTo([adaptiveLock]);
        await Assert.That(adaptiveLock.CurrentLimit).IsEqualTo(4);
        await Assert.That(adaptiveLock.SetLimit(100)).IsEqualTo(16);
        await Assert.That(adaptiveLock.SetLimit(0)).IsEqualTo(2);
    }

    [Test]
    public async Task Bounds_On_The_Wrong_Side_Of_The_Limit_Count_As_The_Limit()
    {
        var crossed = ParallelLimitLock.Create(new CrossedBounds());

        await Assert.That(crossed.Minimum).IsEqualTo(4);
        await Assert.That(crossed.Maximum).IsEqualTo(4);
        await Assert.That(crossed.IsAdaptive).IsFalse();
    }

    [Test]
    public async Task Raises_A_Limiter_Whose_Tests_Finish_Faster_With_A_Higher_Limit()
    {
        var provider = new ParallelLimitLockProvider();
        var logger = new RecordingLogger();
        var trials = new AdaptiveLimiterTrials(provider, logger);
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();
            trials.Update(SampleInterval, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(16);

        trials.Stop();

        await Assert.That(logger.Messages.Where(x => x.Level == LogLevel.Information).Select(x => x.Message))
            .IsEquivalentTo(["Adaptive [ParallelLimiter] FourToSixteen: the limit ranged from 4 to 16 over 4 changes and ended at 16"]);
    }

    [Test]
    public async Task Holds_Every_Limiter_While_The_Session_Limit_Is_On_Trial()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();
            trials.Update(SampleInterval, sessionLimitBusy: true, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);
        await Assert.That(trials.IsBusy).IsFalse();
    }

    [Test]
    public async Task Only_One_Limiter_Is_On_Trial_At_A_Time_And_They_Take_Turns()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var first = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));
        var second = new SimulatedLimiter(provider.GetLock(new AnotherFourToSixteen()));
        var bothAboveTheStart = false;
        var raisedTogether = false;
        var previous = (First: 4, Second: 4);

        for (var i = 0; i < 480; i++)
        {
            await first.StepAsync();
            await second.StepAsync();
            trials.Update(SampleInterval, sessionLimitBusy: false, sessionLimitChanged: false);

            var current = (First: first.Lock.CurrentLimit, Second: second.Lock.CurrentLimit);
            raisedTogether |= current.First != previous.First && current.Second != previous.Second;
            bothAboveTheStart |= current is { First: > 4, Second: > 4 };
            previous = current;
        }

        await Assert.That(raisedTogether).IsFalse();
        await Assert.That(bothAboveTheStart).IsTrue();
    }

    [Test]
    public async Task A_Change_Of_The_Session_Limit_Abandons_A_Trial()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(SampleInterval, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(6);

        trials.Update(SampleInterval, sessionLimitBusy: false, sessionLimitChanged: true);

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);
    }

    [Test]
    public async Task Stop_Can_Put_Every_Limit_Back_And_Later_Updates_Change_Nothing()
    {
        var provider = new ParallelLimitLockProvider();
        var trials = new AdaptiveLimiterTrials(provider, new RecordingLogger());
        var limiter = new SimulatedLimiter(provider.GetLock(new FourToSixteen()));

        for (var i = 0; i < 240 && limiter.Lock.CurrentLimit == 4; i++)
        {
            await limiter.StepAsync();
            trials.Update(SampleInterval, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        trials.Stop(resetLimits: true);
        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);

        for (var i = 0; i < 240; i++)
        {
            await limiter.StepAsync();
            trials.Update(SampleInterval, sessionLimitBusy: false, sessionLimitChanged: false);
        }

        await Assert.That(limiter.Lock.CurrentLimit).IsEqualTo(4);
    }

    [Test]
    public async Task Summary_Of_A_Limit_That_Never_Moved_And_Of_One_Put_Back()
    {
        await Assert.That(AdaptiveLimiterTrials.FormatSummary("Hosts", 4, 4, 4, changes: 0, changesPutBack: 0))
            .IsEqualTo("Adaptive [ParallelLimiter] Hosts: the limit stayed at 4");

        await Assert.That(AdaptiveLimiterTrials.FormatSummary("Hosts", 4, 3, 6, changes: 4, changesPutBack: 2))
            .IsEqualTo("Adaptive [ParallelLimiter] Hosts: the limit ranged from 3 to 6 over 4 changes (2 put back because they did not help) and ended at 4");
    }

    /// <summary>
    /// Tests behind a limiter that each take 100 ms: every sample, each place in the limiter
    /// completes two and a half of them, and the limiter stays full.
    /// </summary>
    private sealed class SimulatedLimiter(ParallelLimitLock parallelLimitLock)
    {
        private double _partialTests;
        private int _held;

        public ParallelLimitLock Lock { get; } = parallelLimitLock;

        public async Task StepAsync()
        {
            _partialTests += Lock.CurrentLimit * 10 * SampleInterval.TotalSeconds;

            for (; _partialTests >= 1; _partialTests--)
            {
                if (_held == 0)
                {
                    await EnterAsync();
                }

                _held--;
                Lock.Exit(testFailed: false);
            }

            // Fill it again, so the limit is what holds the next tests back.
            while (await EnterAsync())
            {
            }
        }

        private async Task<bool> EnterAsync()
        {
            if (!await Lock.TryEnterAsync(CancellationToken.None))
            {
                return false;
            }

            _held++;
            return true;
        }
    }

    private sealed class FixedLimit : IParallelLimit
    {
        public int Limit => 4;
    }

    private sealed class FourToSixteen : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 2;
        public int MaximumLimit => 16;
    }

    private sealed class AnotherFourToSixteen : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 2;
        public int MaximumLimit => 16;
    }

    private sealed class CrossedBounds : IAdaptiveParallelLimit
    {
        public int Limit => 4;
        public int MinimumLimit => 9;
        public int MaximumLimit => 1;
    }

    private sealed class RecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _messages = [];

        public (LogLevel Level, string Message)[] Messages
        {
            get
            {
                lock (_messages)
                {
                    return [.. _messages];
                }
            }
        }

        public ValueTask LogAsync<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Log(logLevel, state, exception, formatter);
            return default;
        }

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
            {
                _messages.Add((logLevel, formatter(state, exception)));
            }
        }

        public bool IsEnabled(LogLevel logLevel) => true;
    }
}
