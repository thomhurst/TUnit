namespace TUnit.Engine.Scheduling;

/// <summary>
/// One observation of the tests behind an adaptive [ParallelLimiter] since the previous one.
/// </summary>
/// <param name="Elapsed">Time since the previous sample.</param>
/// <param name="FinishedTests">Tests that left the limiter since the previous sample.</param>
/// <param name="FailedTests">How many of those failed.</param>
/// <param name="LimitReached">Whether as many tests were inside the limiter as it admits.</param>
internal readonly record struct AdaptiveLimiterSample(TimeSpan Elapsed, long FinishedTests, long FailedTests, bool LimitReached);

internal enum AdaptiveLimiterChange
{
    None,

    /// <summary>Raised to find out whether more concurrent tests complete more tests per second.</summary>
    Raise,

    /// <summary>Lowered to find out whether fewer concurrent tests complete as many tests per second.</summary>
    Lower,

    /// <summary>The last raise did not bring enough throughput, so it was undone.</summary>
    RaiseReverted,

    /// <summary>Tests started failing after the last raise, so it was undone, and the limit stays at or below this.</summary>
    RaiseRevertedForFailures,

    /// <summary>The last lowering cost throughput, so it was undone.</summary>
    LowerReverted,

    /// <summary>The number of tests the session runs at once changed while a trial was being measured, so the trial was dropped.</summary>
    TrialAbandoned,
}

internal readonly record struct AdaptiveLimiterDecision(int Limit, AdaptiveLimiterChange Change);

/// <summary>
/// Decides the limit of one adaptive [ParallelLimiter] from a stream of
/// <see cref="AdaptiveLimiterSample"/>s. It holds no clock and does no I/O, so the same samples
/// always produce the same decisions.
/// </summary>
/// <remarks>
/// <para>
/// What the limiter protects (a database's connections, for example) cannot be observed, so
/// the only evidence is the tests themselves. Every change is a trial, judged the way
/// <see cref="AdaptiveParallelismPolicy"/> judges the session-wide limit: the policy measures
/// completed tests per second, changes the limit, measures again, and keeps a raise only when
/// throughput rose by a fair share of it, and a lowering only when throughput fell by less
/// than a fair share of it.
/// </para>
/// <para>
/// A raise is tried first. When it is rejected, the tests are held back by something other
/// than the limit, and a lowering is tried from the same limit: fewer tests that complete as
/// many per second each spend less time waiting inside their bodies.
/// </para>
/// <para>
/// A raise that overloads the protected resource shows up as failing tests, not as lower
/// throughput. When tests fail during a raise on trial, and none failed in the measurements
/// before it, the raise is undone and the limit is never raised past that point again.
/// </para>
/// </remarks>
internal sealed class AdaptiveLimiterPolicy
{
    // The same step sizes and verdicts as AdaptiveParallelismPolicy, so both limits behave alike.
    internal const double IncreaseFactor = AdaptiveParallelismPolicy.IncreaseFactor;
    internal const double DecreaseFactor = AdaptiveParallelismPolicy.CpuDecreaseFactor;
    internal const double MinimumGainShare = AdaptiveParallelismPolicy.MinimumGainShare;
    internal const double SteadyThroughputTolerance = AdaptiveParallelismPolicy.SteadyThroughputTolerance;
    internal const int MinimumWindowCompletions = AdaptiveParallelismPolicy.MinimumWindowCompletions;

    internal static readonly TimeSpan MinimumWindow = AdaptiveParallelismPolicy.MinimumWindow;
    internal static readonly TimeSpan MaximumWindow = AdaptiveParallelismPolicy.MaximumWindow;
    internal static readonly TimeSpan MaximumSettle = AdaptiveParallelismPolicy.MaximumSettle;

    // After a rejected trial, how long before the next one in the same direction. Doubles each time.
    internal static readonly TimeSpan InitialHold = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan MaximumHold = AdaptiveParallelismPolicy.MaximumHold;

    private readonly int _minimum;

    // Comes down for good when a raise is followed by failing tests.
    private int _maximum;

    private int _limit;
    private TimeSpan _clock;

    private bool _settling;
    private TimeSpan _settleRemaining;

    private AdaptiveLimiterChange _trial;
    private int _limitBeforeTrial;
    private double _throughputBeforeTrial;
    private bool _failuresBeforeTrial;
    private long _failuresDuringTrial;

    // Throughput of the latest window and the limit it was measured at (0 when it could not
    // be compared with another), and whether a test failed in it.
    private double _lastThroughput;
    private int _lastLimit;
    private bool _lastWindowHadFailures;

    // The mean of the latest two windows when they agree, the limit both were measured at
    // (0 when they do not), and whether a test failed in either.
    private double _steadyThroughput;
    private int _steadyLimit;
    private bool _steadyHadFailures;

    // The limit at which the last raise was rejected: the one a lowering may be tried from.
    private int _raiseRejectedAt;

    // Throughput before the first of a run of lowerings, and the limit it was measured at.
    // Every lowering is judged against it for as long as the limit stays below that one, so
    // several steps down cannot each give a little throughput away. It lapses once the limit
    // is back where the run began.
    private double _throughputBeforeLowering;
    private int _limitBeforeLowering;

    private TimeSpan _raiseHold = InitialHold;
    private TimeSpan _raiseHoldUntil;
    private TimeSpan _lowerHold = InitialHold;
    private TimeSpan _lowerHoldUntil;

    // The limit divided by throughput: the average time a test spends inside the limiter.
    private TimeSpan _averageTimeInside = MinimumWindow;

    private TimeSpan _windowElapsed;
    private long _windowFinished;
    private long _windowFailed;
    private int _windowSamples;
    private int _windowLimitReachedSamples;

    public AdaptiveLimiterPolicy(int initial, int minimum, int maximum)
    {
        _limit = initial;
        _minimum = minimum;
        _maximum = maximum;
    }

    public int Limit => _limit;

    /// <summary>
    /// Whether a change is being measured, so no other limit should change meanwhile.
    /// </summary>
    public bool IsBusy => _trial != AdaptiveLimiterChange.None || _settling;

    /// <param name="sample">What happened since the previous sample.</param>
    /// <param name="mayStartTrial">
    /// Whether a trial may start now. False while another limit is being tried: two trials at
    /// once would each change the throughput the other is measured by.
    /// </param>
    public AdaptiveLimiterDecision OnSample(AdaptiveLimiterSample sample, bool mayStartTrial)
    {
        _clock += sample.Elapsed;

        if (_trial == AdaptiveLimiterChange.Raise)
        {
            _failuresDuringTrial += sample.FailedTests;

            // Not held until the verdict: every test that fails meanwhile is a test the raise broke.
            if (_failuresDuringTrial > 0 && !_failuresBeforeTrial)
            {
                _trial = AdaptiveLimiterChange.None;
                _maximum = _limitBeforeTrial;
                return ChangeLimit(_limitBeforeTrial, AdaptiveLimiterChange.RaiseRevertedForFailures);
            }
        }

        if (_settling)
        {
            _settleRemaining -= sample.Elapsed;
            if (_settleRemaining <= TimeSpan.Zero)
            {
                _settling = false;
                ResetWindow();
            }

            return NoChange();
        }

        _windowElapsed += sample.Elapsed;
        _windowFinished += sample.FinishedTests;
        _windowFailed += sample.FailedTests;
        _windowSamples++;

        if (sample.LimitReached)
        {
            _windowLimitReachedSamples++;
        }

        // Long enough to average over at least two tests per place in the limiter. Tests too
        // long for that close the window at the maximum instead.
        var windowComplete = _windowElapsed >= MaximumWindow
            || (_windowElapsed >= MinimumWindow && _windowFinished >= Math.Max(MinimumWindowCompletions, _limit * 2L));

        if (!windowComplete)
        {
            return NoChange();
        }

        var throughput = _windowFinished / _windowElapsed.TotalSeconds;
        var hadFailures = _windowFailed > 0;

        // Throughput is comparable between windows only when the limit, not a shortage of
        // tests ready to run, decided how many ran.
        var measurable = _windowFinished >= MinimumWindowCompletions
            && _windowLimitReachedSamples * 2 >= _windowSamples;

        ResetWindow();

        if (measurable)
        {
            _averageTimeInside = TimeSpan.FromSeconds(_limit / throughput);
        }

        if (_trial != AdaptiveLimiterChange.None)
        {
            var raised = _trial == AdaptiveLimiterChange.Raise;
            _trial = AdaptiveLimiterChange.None;

            // A raise must bring a fair share of itself. One or more steps down may cost a
            // fair share of one step in total, measured from before the first of them.
            var requiredThroughput = raised
                ? _throughputBeforeTrial * (1 + ((double) _limit / _limitBeforeTrial - 1) * MinimumGainShare)
                : _throughputBeforeLowering * (1 - (1 - DecreaseFactor) * MinimumGainShare);

            if (!measurable || throughput < requiredThroughput)
            {
                if (raised)
                {
                    _raiseRejectedAt = _limitBeforeTrial;
                    _raiseHoldUntil = _clock + _raiseHold;
                    _raiseHold = Double(_raiseHold);
                    return ChangeLimit(_limitBeforeTrial, AdaptiveLimiterChange.RaiseReverted);
                }

                _lowerHoldUntil = _clock + _lowerHold;
                _lowerHold = Double(_lowerHold);
                EndLoweringRunAt(_limitBeforeTrial);
                return ChangeLimit(_limitBeforeTrial, AdaptiveLimiterChange.LowerReverted);
            }

            if (raised)
            {
                _raiseHold = InitialHold;
                _raiseRejectedAt = 0;
                EndLoweringRunAt(_limit);
            }
            else
            {
                // Fewer tests did as well, so trying more again straight away would only undo
                // it, and a further step down may do as well again.
                _lowerHold = InitialHold;
                _raiseRejectedAt = _limit;
                _raiseHoldUntil = _clock + _raiseHold;
            }
        }

        var steady = measurable
            && _lastLimit == _limit
            && Math.Abs(throughput - _lastThroughput) <= Math.Max(throughput, _lastThroughput) * SteadyThroughputTolerance;

        _steadyThroughput = steady ? (throughput + _lastThroughput) / 2 : 0;
        _steadyLimit = steady ? _limit : 0;
        _steadyHadFailures = hadFailures || _lastWindowHadFailures;
        _lastThroughput = throughput;
        _lastLimit = measurable ? _limit : 0;
        _lastWindowHadFailures = hadFailures;

        if (!mayStartTrial || _steadyLimit != _limit)
        {
            return NoChange();
        }

        if (_limit < _maximum && _clock >= _raiseHoldUntil)
        {
            var higher = Math.Min(_maximum, Math.Max(_limit + 1, (int) Math.Ceiling(_limit * IncreaseFactor)));
            return StartTrial(higher, AdaptiveLimiterChange.Raise);
        }

        // At the highest limit nothing says that the limit is not what holds the tests back,
        // so a lowering is tried only from a limit that a raise was rejected at.
        if (_limit > _minimum && _raiseRejectedAt == _limit && _clock >= _lowerHoldUntil)
        {
            var lower = Math.Max(_minimum, Math.Min(_limit - 1, (int) (_limit * DecreaseFactor)));
            return StartTrial(lower, AdaptiveLimiterChange.Lower);
        }

        return NoChange();
    }

    /// <summary>
    /// Drops the measurements in progress because something else has disturbed them (the
    /// number of tests the session runs at once changed, for example), and puts the limit of
    /// a trial back. Nothing was learned about throughput, so the next trial does not wait longer.
    /// </summary>
    /// <param name="failedTests">Tests that failed since the previous sample. A failure during a raise still counts against it.</param>
    public AdaptiveLimiterDecision Abandon(long failedTests = 0)
    {
        ResetWindow();
        _lastLimit = 0;
        _steadyLimit = 0;

        // Measured under the session limit that has just changed. The next lowering starts
        // from a fresh measurement.
        _throughputBeforeLowering = 0;

        if (_trial == AdaptiveLimiterChange.None)
        {
            return NoChange();
        }

        var failedAfterRaise = _trial == AdaptiveLimiterChange.Raise
            && _failuresDuringTrial + failedTests > 0
            && !_failuresBeforeTrial;

        _trial = AdaptiveLimiterChange.None;

        if (failedAfterRaise)
        {
            _maximum = _limitBeforeTrial;
            return ChangeLimit(_limitBeforeTrial, AdaptiveLimiterChange.RaiseRevertedForFailures);
        }

        return ChangeLimit(_limitBeforeTrial, AdaptiveLimiterChange.TrialAbandoned);
    }

    // The run of lowerings is over once the limit is back at, or above, where it began.
    private void EndLoweringRunAt(int limit)
    {
        if (limit >= _limitBeforeLowering)
        {
            _throughputBeforeLowering = 0;
        }
    }

    private AdaptiveLimiterDecision StartTrial(int limit, AdaptiveLimiterChange change)
    {
        if (change == AdaptiveLimiterChange.Lower && _throughputBeforeLowering <= 0)
        {
            _throughputBeforeLowering = _steadyThroughput;
            _limitBeforeLowering = _limit;
        }

        _trial = change;
        _limitBeforeTrial = _limit;
        _throughputBeforeTrial = _steadyThroughput;
        _failuresBeforeTrial = _steadyHadFailures;
        _failuresDuringTrial = 0;
        return ChangeLimit(limit, change);
    }

    private AdaptiveLimiterDecision ChangeLimit(int limit, AdaptiveLimiterChange change)
    {
        _limit = limit;
        _lastLimit = 0;
        _steadyLimit = 0;

        // Tests admitted under the old limit are still running. Throughput reflects the new
        // limit only once about one test duration has passed.
        _settling = true;
        _settleRemaining = TimeSpan.FromTicks(Math.Min(Math.Max(_averageTimeInside.Ticks, MinimumWindow.Ticks), MaximumSettle.Ticks));
        return new AdaptiveLimiterDecision(limit, change);
    }

    private AdaptiveLimiterDecision NoChange() => new(_limit, AdaptiveLimiterChange.None);

    private static TimeSpan Double(TimeSpan hold) => TimeSpan.FromTicks(Math.Min(hold.Ticks * 2, MaximumHold.Ticks));

    private void ResetWindow()
    {
        _windowElapsed = TimeSpan.Zero;
        _windowFinished = 0;
        _windowFailed = 0;
        _windowSamples = 0;
        _windowLimitReachedSamples = 0;
    }
}
