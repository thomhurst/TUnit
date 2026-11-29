using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class AdaptiveLimiterPolicyTests
{
    // 100 ms tests: each place in the limiter completes ten tests per second.
    private const double TestsPerSecondPerPlace = 10;

    [Test]
    public async Task Raises_To_The_Maximum_While_Throughput_Follows_The_Limit()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16);

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(16);
        await Assert.That(simulation.Changes.Select(x => x.Change)).IsEquivalentTo(
        [
            AdaptiveLimiterChange.Raise,
            AdaptiveLimiterChange.Raise,
            AdaptiveLimiterChange.Raise,
            AdaptiveLimiterChange.Raise,
        ]);
    }

    [Test]
    public async Task Reverts_A_Raise_That_Brings_No_Throughput_Then_Tries_Fewer()
    {
        // Something behind the limiter serves 3 tests at a time, whatever the limit.
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16)
        {
            Throughput = limit => Math.Min(limit, 3) * TestsPerSecondPerPlace,
        };

        simulation.RunUntilChanges(3);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveLimiterDecision(6, AdaptiveLimiterChange.Raise),
            new AdaptiveLimiterDecision(4, AdaptiveLimiterChange.RaiseReverted),
            new AdaptiveLimiterDecision(3, AdaptiveLimiterChange.Lower),
        ]);

        // Three at a time complete as many, so the lower limit is kept. Two at a time do not.
        simulation.RunUntilChanges(5);

        await Assert.That(simulation.Changes.Skip(3)).IsEquivalentTo(
        [
            new AdaptiveLimiterDecision(2, AdaptiveLimiterChange.Lower),
            new AdaptiveLimiterDecision(3, AdaptiveLimiterChange.LowerReverted),
        ]);
    }

    [Test]
    public async Task Steps_Down_Are_Judged_Against_Throughput_Before_The_First_Of_Them()
    {
        // Each step down costs a little: 100 tests per second at 12, 93 at 9, 87 at 6. The
        // second step loses under 7.5% of the first one's result, but 13% of where it began.
        var simulation = new Simulation(initial: 12, minimum: 2, maximum: 13)
        {
            Throughput = limit => limit >= 12 ? 100 : limit >= 9 ? 93 : 87,
        };

        simulation.RunUntilChanges(5);

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveLimiterDecision(13, AdaptiveLimiterChange.Raise),
            new AdaptiveLimiterDecision(12, AdaptiveLimiterChange.RaiseReverted),
            new AdaptiveLimiterDecision(9, AdaptiveLimiterChange.Lower),
            new AdaptiveLimiterDecision(6, AdaptiveLimiterChange.Lower),
            new AdaptiveLimiterDecision(9, AdaptiveLimiterChange.LowerReverted),
        ]);
    }

    [Test]
    public async Task Abandoning_A_Raise_That_Tests_Failed_During_Still_Caps_The_Limit()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16);

        simulation.RunUntilChanges(1);

        var decision = simulation.Policy.Abandon(failedTests: 1);

        await Assert.That(decision).IsEqualTo(new AdaptiveLimiterDecision(4, AdaptiveLimiterChange.RaiseRevertedForFailures));

        simulation.Run(TimeSpan.FromMinutes(10));

        await Assert.That(simulation.Policy.Limit).IsEqualTo(4);
    }

    [Test]
    public async Task Abandoning_Starts_The_Next_Lowering_From_A_Fresh_Measurement()
    {
        // 100 tests per second at 12 and 93 at 9: the first lowering is kept. The lowest
        // limit is 6, so nothing is tried below it.
        var simulation = new Simulation(initial: 12, minimum: 6, maximum: 13)
        {
            Throughput = limit => limit >= 12 ? 100 : limit >= 9 ? 93 : 87,
        };

        simulation.RunUntilChanges(3);
        await Assert.That(simulation.Policy.Limit).IsEqualTo(9);

        // Let the lowering be kept, then the session limit changes, and with it what the
        // tests can do: 93 at 9 is now the measurement to beat, and 87 at 6 is within 7.5% of it.
        for (var i = 0; i < 2400 && simulation.Policy.IsBusy; i++)
        {
            simulation.Step();
        }

        simulation.Policy.Abandon();
        simulation.RunUntilChanges(4);

        // Long enough for its verdict. Judged against the 100 from before the change, it
        // would be put back.
        simulation.Run(TimeSpan.FromSeconds(8));

        await Assert.That(simulation.Changes.Skip(3)).IsEquivalentTo([new AdaptiveLimiterDecision(6, AdaptiveLimiterChange.Lower)]);
    }

    [Test]
    public async Task Does_Not_Lower_Before_A_Raise_Was_Rejected()
    {
        var simulation = new Simulation(initial: 8, minimum: 2, maximum: 8);

        simulation.Run(TimeSpan.FromSeconds(60));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Undoes_A_Raise_At_Once_When_Tests_Start_Failing_And_Never_Raises_Past_It_Again()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16);

        // The resource behind the limiter rejects the work of more than 4 tests at once.
        simulation.FailuresPerSample = limit => limit > 4 ? 1 : 0;

        simulation.Run(TimeSpan.FromMinutes(10));

        await Assert.That(simulation.Changes).IsEquivalentTo(
        [
            new AdaptiveLimiterDecision(6, AdaptiveLimiterChange.Raise),
            new AdaptiveLimiterDecision(4, AdaptiveLimiterChange.RaiseRevertedForFailures),
        ]);
    }

    [Test]
    public async Task Failures_That_Were_There_Before_A_Raise_Do_Not_Undo_It()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 6)
        {
            // The suite has tests that fail at any limit.
            FailuresPerSample = _ => 1,
        };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEquivalentTo([new AdaptiveLimiterDecision(6, AdaptiveLimiterChange.Raise)]);
    }

    [Test]
    public async Task Does_Not_Start_A_Trial_While_Another_Limit_Is_On_Trial()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16) { MayStartTrial = false };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
        await Assert.That(simulation.Policy.IsBusy).IsFalse();
    }

    [Test]
    public async Task Does_Not_Raise_When_The_Limit_Is_Not_What_Holds_Tests_Back()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16) { LimitReached = false };

        simulation.Run(TimeSpan.FromSeconds(30));

        await Assert.That(simulation.Changes).IsEmpty();
    }

    [Test]
    public async Task Waits_Longer_Before_Each_Raise_After_A_Rejected_One()
    {
        // The lowest limit is the starting one, so only raises are tried.
        var simulation = new Simulation(initial: 4, minimum: 4, maximum: 16)
        {
            Throughput = _ => 4 * TestsPerSecondPerPlace,
        };

        simulation.Run(TimeSpan.FromSeconds(60));

        // Raises at about 2 s, 15 s (10 s hold) and 38 s (20 s hold).
        await Assert.That(simulation.Changes.Count(x => x.Change == AdaptiveLimiterChange.Raise)).IsEqualTo(3);
    }

    [Test]
    public async Task Abandoning_A_Trial_Puts_The_Limit_Back()
    {
        var simulation = new Simulation(initial: 4, minimum: 2, maximum: 16);

        simulation.RunUntilChanges(1);
        await Assert.That(simulation.Policy.Limit).IsEqualTo(6);

        var decision = simulation.Policy.Abandon();

        await Assert.That(decision).IsEqualTo(new AdaptiveLimiterDecision(4, AdaptiveLimiterChange.TrialAbandoned));
        await Assert.That(simulation.Policy.Abandon().Change).IsEqualTo(AdaptiveLimiterChange.None);
    }

    private sealed class Simulation(int initial, int minimum, int maximum)
    {
        private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);
        private double _partialTests;

        public AdaptiveLimiterPolicy Policy { get; } = new(initial, minimum, maximum);

        public List<AdaptiveLimiterDecision> Changes { get; } = [];

        public Func<int, double> Throughput { get; set; } = limit => limit * TestsPerSecondPerPlace;

        public Func<int, long> FailuresPerSample { get; set; } = _ => 0;

        public bool LimitReached { get; set; } = true;

        public bool MayStartTrial { get; set; } = true;

        public void Step()
        {
            _partialTests += Throughput(Policy.Limit) * SampleInterval.TotalSeconds;
            var finished = (long) _partialTests;
            _partialTests -= finished;

            var decision = Policy.OnSample(
                new AdaptiveLimiterSample(SampleInterval, finished, FailuresPerSample(Policy.Limit), LimitReached),
                MayStartTrial);

            if (decision.Change != AdaptiveLimiterChange.None)
            {
                Changes.Add(decision);
            }
        }

        public void Run(TimeSpan duration)
        {
            for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += SampleInterval)
            {
                Step();
            }
        }

        // Simulated time, so the bound is on steps: ten simulated minutes.
        public void RunUntilChanges(int count)
        {
            for (var i = 0; i < 2400 && Changes.Count < count; i++)
            {
                Step();
            }
        }
    }
}
