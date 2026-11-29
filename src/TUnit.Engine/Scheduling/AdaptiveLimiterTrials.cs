using TUnit.Core;
using TUnit.Core.Logging;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Runs an <see cref="AdaptiveLimiterPolicy"/> for each adaptive [ParallelLimiter] and applies
/// what it decides. Only one limit is on trial at a time, and none while the session-wide
/// limit is: two trials at once would each change the throughput the other is measured by.
/// </summary>
internal sealed class AdaptiveLimiterTrials
{
    private readonly ParallelLimitLockProvider _lockProvider;
    private readonly ILogger _logger;

    // Guards everything below, so no limit changes after Stop has reported the summaries.
    private readonly Lock _lock = new();
    private readonly List<Limiter> _limiters = [];
    private bool _stopped;

    // The limiter that gets the first chance to start a trial, so they take turns.
    private int _nextToTry;

    public AdaptiveLimiterTrials(ParallelLimitLockProvider lockProvider, ILogger logger)
    {
        _lockProvider = lockProvider;
        _logger = logger;
    }

    /// <summary>
    /// Whether a limiter's change is being measured, so the session-wide limit should not change.
    /// </summary>
    public bool IsBusy
    {
        get
        {
            lock (_lock)
            {
                return IsAnyBusy();
            }
        }
    }

    /// <summary>
    /// The number of limiters whose change is being measured. Never more than one.
    /// </summary>
    internal int BusyLimiters
    {
        get
        {
            lock (_lock)
            {
                var busy = 0;

                foreach (var limiter in _limiters)
                {
                    busy += limiter.Policy.IsBusy ? 1 : 0;
                }

                return busy;
            }
        }
    }

    /// <param name="elapsed">Time since the previous call.</param>
    /// <param name="sessionLimitBusy">Whether a change of the session-wide limit is being measured.</param>
    /// <param name="sessionLimitChanged">
    /// Whether the number of tests the session runs at once has just changed, for any reason:
    /// adaptive parallelism, or another process joining or leaving a shared budget.
    /// </param>
    public void Update(TimeSpan elapsed, bool sessionLimitBusy, bool sessionLimitChanged)
    {
        lock (_lock)
        {
            if (_stopped)
            {
                return;
            }

            AddNewLimiters();

            if (_limiters.Count == 0)
            {
                return;
            }

            if (sessionLimitChanged)
            {
                // Throughput before and after is measured under two different session
                // limits, so no limiter's measurements survive it. A test that failed during
                // a raise still counts against the raise.
                foreach (var limiter in _limiters)
                {
                    var (abandonedFinished, abandonedFailed) = limiter.Lock.ReadCounts();
                    Apply(limiter, limiter.Policy.Abandon(abandonedFailed - limiter.PreviousFailed));
                    limiter.PreviousFinished = abandonedFinished;
                    limiter.PreviousFailed = abandonedFailed;
                }

                return;
            }

            var anyBusy = IsAnyBusy();
            var first = _nextToTry % _limiters.Count;

            for (var i = 0; i < _limiters.Count; i++)
            {
                var index = (first + i) % _limiters.Count;
                var limiter = _limiters[index];
                var wasBusy = limiter.Policy.IsBusy;

                var (finished, failed) = limiter.Lock.ReadCounts();

                var decision = limiter.Policy.OnSample(
                    new AdaptiveLimiterSample(elapsed, finished - limiter.PreviousFinished, failed - limiter.PreviousFailed, limiter.Lock.IsFull),
                    mayStartTrial: !sessionLimitBusy && !anyBusy);

                limiter.PreviousFinished = finished;
                limiter.PreviousFailed = failed;

                Apply(limiter, decision);

                if (!wasBusy && limiter.Policy.IsBusy)
                {
                    anyBusy = true;
                    _nextToTry = index + 1;
                }
            }
        }
    }

    /// <summary>
    /// Stops changing limits and reports, for each limiter, where its limit went.
    /// </summary>
    /// <param name="resetLimits">Whether to put every limit back where it started, after an error.</param>
    public void Stop(bool resetLimits = false)
    {
        lock (_lock)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;

            // A limiter whose first test arrived after the last update is reported too.
            AddNewLimiters();

            foreach (var limiter in _limiters)
            {
                if (resetLimits)
                {
                    limiter.Lock.SetLimit(limiter.Lock.Initial);
                }

                // Information, not Debug: a failure that depends on how many tests ran at
                // once can only be understood from a log that says how many did.
                _logger.LogInformation(FormatSummary(
                    limiter.Lock.LimitType.Name,
                    limiter.Lock.CurrentLimit,
                    limiter.Lowest,
                    limiter.Highest,
                    limiter.Changes,
                    limiter.ChangesPutBack));
            }
        }
    }

    internal static string FormatSummary(string limiterName, int currentLimit, int lowestLimit, int highestLimit, int changes, int changesPutBack)
    {
        if (changes == 0)
        {
            return $"Adaptive [ParallelLimiter] {limiterName}: the limit stayed at {currentLimit}";
        }

        var putBack = changesPutBack == 0
            ? ""
            : $" ({changesPutBack} put back because {(changesPutBack == 1 ? "it" : "they")} did not help)";

        return $"Adaptive [ParallelLimiter] {limiterName}: the limit ranged from {lowestLimit} to {highestLimit} over {changes} {(changes == 1 ? "change" : "changes")}{putBack} and ended at {currentLimit}";
    }

    // Limiters appear as their first test reaches them. Called with _lock held.
    private void AddNewLimiters()
    {
        var locks = _lockProvider.AdaptiveLocks;

        for (var i = _limiters.Count; i < locks.Length; i++)
        {
            _limiters.Add(new Limiter(locks[i]));
        }
    }

    // Called with _lock held.
    private bool IsAnyBusy()
    {
        foreach (var limiter in _limiters)
        {
            if (limiter.Policy.IsBusy)
            {
                return true;
            }
        }

        return false;
    }

    // Called with _lock held.
    private void Apply(Limiter limiter, AdaptiveLimiterDecision decision)
    {
        if (decision.Change == AdaptiveLimiterChange.None)
        {
            return;
        }

        var previous = limiter.Lock.CurrentLimit;
        var limit = limiter.Lock.SetLimit(decision.Limit);

        if (limit == previous)
        {
            return;
        }

        limiter.Lowest = Math.Min(limiter.Lowest, limit);
        limiter.Highest = Math.Max(limiter.Highest, limit);
        limiter.Changes++;

        if (decision.Change is AdaptiveLimiterChange.RaiseReverted
            or AdaptiveLimiterChange.RaiseRevertedForFailures
            or AdaptiveLimiterChange.LowerReverted)
        {
            limiter.ChangesPutBack++;
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug($"Adaptive [ParallelLimiter] {limiter.Lock.LimitType.Name}: limit {previous} -> {limit} ({Describe(decision.Change)})");
        }
    }

    private static string Describe(AdaptiveLimiterChange change) => change switch
    {
        AdaptiveLimiterChange.Raise => "trying more tests at once",
        AdaptiveLimiterChange.Lower => "checking that fewer tests at once cost no throughput",
        AdaptiveLimiterChange.RaiseReverted => "the last raise did not improve throughput",
        AdaptiveLimiterChange.RaiseRevertedForFailures => "tests failed after the last raise; the limit will not go higher again in this run",
        AdaptiveLimiterChange.LowerReverted => "the lower limit cost throughput",
        AdaptiveLimiterChange.TrialAbandoned => "the number of tests the session runs at once changed during the measurement",
        _ => change.ToString(),
    };

    private sealed class Limiter(ParallelLimitLock parallelLimitLock)
    {
        public ParallelLimitLock Lock { get; } = parallelLimitLock;
        public AdaptiveLimiterPolicy Policy { get; } = new(parallelLimitLock.Initial, parallelLimitLock.Minimum, parallelLimitLock.Maximum);
        public long PreviousFinished { get; set; }
        public long PreviousFailed { get; set; }
        public int Lowest { get; set; } = parallelLimitLock.Initial;
        public int Highest { get; set; } = parallelLimitLock.Initial;
        public int Changes { get; set; }
        public int ChangesPutBack { get; set; }
    }
}
