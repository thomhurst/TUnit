#if NET
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Runs an <see cref="AdaptiveParallelismPolicy"/> for each [ParallelLimiter] whose limit can
/// change and applies what it decides. Only one limit is on trial at a time, and none while
/// the session-wide limit is: two trials at once would each change the throughput the other
/// is measured by.
/// </summary>
/// <remarks>
/// <para>
/// A limiter is decided by the same policy as the session-wide limit, from the same reading
/// of the machine, with its own tests as the measure of throughput. So it is raised only for
/// a measured gain while the machine has headroom, and comes down only for saturated CPUs
/// that its own tests cause.
/// </para>
/// <para>
/// A limiter that is not an <see cref="TUnit.Core.Interfaces.IAdaptiveParallelLimit"/> takes
/// part with its declared limit as the highest it can go: the limit may be a hard cap on
/// something TUnit cannot see, so it is never exceeded.
/// </para>
/// </remarks>
internal sealed class AdaptiveLimiterTrials
{
    // Saturated CPUs are a limiter's to relieve when at least this share of the tests that
    // are running are inside it. Below that, most of the load comes in through the
    // session-wide limit, and that one is lowered instead.
    internal const double PressureOwnerShare = 0.6;

    // A limiter keeps the pressure for this many samples after it last qualified. A limiter
    // of short tests is not full at every sample, between one test ending and the next
    // starting, and each side counts saturated samples in a row: ownership that came and
    // went with every sample would leave neither with enough of them to act.
    internal const int PressureOwnerHoldSamples = 4;

    private readonly ParallelLimitLockProvider _lockProvider;
    private readonly ILogger _logger;
    private readonly int _processorCount;
    private readonly TestExecutionTelemetry? _telemetry;

    // Shared with the session-wide limit's policy when there is one, which then advances it.
    private readonly AdaptiveExplorationBudget _explorationBudget;
    private readonly bool _ownsExplorationBudget;

    // Guards everything below, so no limit changes after Stop has reported the summaries.
    private readonly Lock _lock = new();
    private readonly List<Limiter> _limiters = [];
    private bool _stopped;

    // The limiter that gets the first chance to start a trial, so they take turns.
    private int _nextToTry;

    // The limiter that last owned saturated CPUs, and for how many samples it has not qualified.
    private Limiter? _lastPressureOwner;
    private int _samplesSincePressureOwner;

    // How long limits have been followed. A limiter whose first test arrives after the
    // start of the run does not wait out the run's startup again.
    private TimeSpan _elapsed;

    /// <param name="lockProvider">Where the limiters' locks are found.</param>
    /// <param name="logger">Where changes and summaries are written.</param>
    /// <param name="processorCount">The number of processors this process may use. The machine's unless given.</param>
    /// <param name="explorationBudget">
    /// The allowance for trials that are put back, shared with the session-wide limit, whose
    /// owner advances it once per sample. Without one the limiters share their own.
    /// </param>
    public AdaptiveLimiterTrials(ParallelLimitLockProvider lockProvider, ILogger logger, int? processorCount = null, AdaptiveExplorationBudget? explorationBudget = null, TestExecutionTelemetry? telemetry = null)
    {
        _lockProvider = lockProvider;
        _logger = logger;
        _processorCount = processorCount ?? Environment.ProcessorCount;
        _explorationBudget = explorationBudget ?? new AdaptiveExplorationBudget();
        _ownsExplorationBudget = explorationBudget is null;
        _telemetry = telemetry;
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

    /// <summary>
    /// The limiter that most of the running tests are inside and whose limit can still come
    /// down, or <c>null</c> when there is none. Saturated CPUs are that limiter's to
    /// relieve: lowering the session-wide limit would change nothing while its tests are the
    /// ones that run.
    /// </summary>
    /// <remarks>
    /// A limiter whose policy would not lower it now is never the owner, however many tests
    /// are inside it: nothing would relieve the CPUs then, because the session-wide limit,
    /// which could, is told the pressure is another limit's. That covers a limit at its
    /// lowest, and one that is waiting after a lowering that was put back or has no
    /// measurement to judge a lowering against yet.
    /// A limiter that is lowering already stays the owner until its verdict. While another
    /// limiter is on trial, none is named, because only one limit changes at a time.
    /// The same goes for a limiter that is not full.
    /// With a limit of 16 it holds 8 tests only because the session-wide limit admits 8: a
    /// cut to 12 would stop none of them, and the session-wide limit is the one to lower.
    /// </remarks>
    /// <param name="runningTests">The number of tests that hold a slot of the session-wide limit.</param>
    /// <param name="sessionLimitBusy">
    /// Whether a change of the session-wide limit is being measured. No limiter starts a
    /// lowering meanwhile, so none is named: an owner that cannot act would only make the
    /// session-wide limit forget the saturation it has seen.
    /// </param>
    public ParallelLimitLock? FindPressureOwner(int runningTests, bool sessionLimitBusy = false)
    {
        lock (_lock)
        {
            AddNewLimiters();

            if (sessionLimitBusy)
            {
                _lastPressureOwner = null;
                return null;
            }

            // Only one limit is on trial at a time, so while one limiter is busy no other
            // can start a lowering. Naming another as the owner would leave the pressure
            // with a limit that cannot act, and take it from the session-wide limit, which can.
            Limiter? busy = null;

            foreach (var limiter in _limiters)
            {
                if (limiter.Policy.IsBusy)
                {
                    busy = limiter;
                    break;
                }
            }

            Limiter? owner = null;
            var most = 0;

            foreach (var limiter in _limiters)
            {
                var inside = limiter.Lock.HeldPlaces;

                // Full, or one short of it: a test has just left and the next has not entered.
                if (inside > most
                    && inside >= Math.Max(1, runningTests) * PressureOwnerShare
                    && inside >= Math.Max(1, limiter.Lock.CurrentLimit - 1)
                    && CouldLowerNow(limiter, busy))
                {
                    owner = limiter;
                    most = inside;
                }
            }

            if (owner is not null)
            {
                _lastPressureOwner = owner;
                _samplesSincePressureOwner = 0;
                return owner.Lock;
            }

            // The last owner keeps the pressure for a few samples in which it is not full
            // enough, as long as it could still act on it.
            if (_lastPressureOwner is { } last
                && ++_samplesSincePressureOwner <= PressureOwnerHoldSamples
                && CouldLowerNow(last, busy))
            {
                return last.Lock;
            }

            _lastPressureOwner = null;
            return null;
        }
    }

    // Whether the limiter's policy would start a lowering for saturated CPUs with its next
    // samples, or is measuring one. Called with _lock held.
    private static bool CouldLowerNow(Limiter limiter, Limiter? busy)
        => (busy is null || ReferenceEquals(busy, limiter))
            && (limiter.Policy.IsReadyToLowerForCpu || limiter.Policy.IsLoweringForCpu);

    /// <summary>
    /// Whether tests are queued behind a limiter that has places free. A lane behind a
    /// limiter of 16 under a session-wide limit of 8 has 8 workers: its queued tests wait
    /// for the session-wide limit, and without this nothing would ever ask for a raise.
    /// </summary>
    /// <remarks>
    /// A limiter that is full is left out. Its queued tests wait for the limiter, and a
    /// raise of the session-wide limit would start none of them: put back, it would only
    /// use up the allowance the limiter's own raise needs.
    /// </remarks>
    public bool HasQueuedTestsWithFreePlaces()
    {
        lock (_lock)
        {
            AddNewLimiters();

            foreach (var limiter in _limiters)
            {
                if (limiter.Lock.Backlog > 0 && !limiter.Lock.IsFull)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Whether tests are waiting for a limiter right now, and for which one: the one with
    /// the most tests held back, or <c>null</c> when none holds any back.
    /// </summary>
    public ParallelLimitLock? FindBindingLimiter()
    {
        lock (_lock)
        {
            AddNewLimiters();

            ParallelLimitLock? binding = null;
            var most = 0;

            foreach (var limiter in _limiters)
            {
                if (!limiter.Lock.HasUnmetDemand)
                {
                    continue;
                }

                var heldBack = limiter.Lock.Backlog + limiter.Lock.Waiting;

                if (heldBack > most)
                {
                    binding = limiter.Lock;
                    most = heldBack;
                }
            }

            return binding;
        }
    }

    /// <param name="machine">
    /// The latest reading of the machine. Its test counts and flags are replaced with each
    /// limiter's own.
    /// </param>
    /// <param name="sessionLimitBusy">Whether a change of the session-wide limit is being measured.</param>
    /// <param name="sessionLimitChanged">
    /// Whether the number of tests the session runs at once has just changed, for any reason:
    /// adaptive parallelism, or another process joining or leaving a shared budget.
    /// </param>
    /// <param name="pressureOwner">What <see cref="FindPressureOwner"/> returned for this sample.</param>
    public void Update(AdaptiveSample machine, bool sessionLimitBusy, bool sessionLimitChanged, ParallelLimitLock? pressureOwner = null)
    {
        lock (_lock)
        {
            if (_stopped)
            {
                return;
            }

            AddNewLimiters();

            _elapsed += machine.Elapsed;

            if (_ownsExplorationBudget)
            {
                _explorationBudget.Advance(machine.Elapsed);
            }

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
                    var (abandonedFinished, abandonedFailed, abandonedContention) = limiter.Lock.ReadCountsWithContention();
                    _telemetry?.DrainLimiterSample(limiter.Lock.LimitType);
                    var abandonedDecision = limiter.Policy.Abandon(machine.Elapsed, abandonedFailed - limiter.PreviousFailed);
                    if (limiter.Policy.IsProbing)
                    {
                        _telemetry?.SetLimiterLatencyBaselineFrozen(limiter.Lock.LimitType, true);
                    }
                    Apply(limiter, abandonedDecision);
                    if (!limiter.Policy.IsProbing)
                    {
                        _telemetry?.SetLimiterLatencyBaselineFrozen(limiter.Lock.LimitType, false);
                    }
                    limiter.PreviousFinished = abandonedFinished;
                    limiter.PreviousFailed = abandonedFailed;

                    // Only consume contention evidence if Abandon already acted on the failures
                    // by reverting a raise trial; otherwise preserve it for the next normal sample.
                    if (abandonedDecision.Change == AdaptiveLimitChange.ProbeRevertedForFailures)
                    {
                        limiter.PreviousContentionFailed = abandonedContention;
                    }

                    // The measurement is dropped, the wait is not: tests that waited for the
                    // limiter in this sample waited whatever the session-wide limit did.
                    limiter.Add(machine.Elapsed, limiter.Lock.HasUnmetDemand, machine.CpuUtilization);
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
                var hasUnmetDemand = limiter.Lock.HasUnmetDemand;

                var (finished, failed, contentionFailed) = limiter.Lock.ReadCountsWithContention();
                var limiterTelemetry = _telemetry?.DrainLimiterSample(limiter.Lock.LimitType);

                var decision = limiter.Policy.OnSample(machine with
                {
                    CompletedTests = finished - limiter.PreviousFinished,
                    CurrentEpochCompletions = limiterTelemetry?.CurrentEpochCompletions ?? -1L,
                    FailedTests = failed - limiter.PreviousFailed,
                    ContentionFailedTests = contentionFailed - limiter.PreviousContentionFailed,
                    LatencyRatio = limiterTelemetry?.LatencyRatio ?? machine.LatencyRatio,
                    LatencyRatioSamples = limiterTelemetry?.LatencyRatioSamples ?? machine.LatencyRatioSamples,
                    RejectOnlyLatencyRatio = limiterTelemetry?.RejectOnlyLatencyRatio ?? machine.RejectOnlyLatencyRatio,
                    RejectOnlyLatencyRatioSamples = limiterTelemetry?.RejectOnlyLatencyRatioSamples ?? machine.RejectOnlyLatencyRatioSamples,
                    HookWaitShare = limiterTelemetry?.HookWaitShare ?? machine.HookWaitShare,
                    SlotTicks = limiterTelemetry?.SlotTicks ?? machine.SlotTicks,
                    HookTicks = limiterTelemetry?.HookTicks ?? machine.HookTicks,
                    LimitReached = hasUnmetDemand,

                    // Its own trial in progress is not blocked: only another limit's is.
                    TrialsBlocked = sessionLimitBusy || (anyBusy && !wasBusy),
                    PressureElsewhere = !ReferenceEquals(pressureOwner, limiter.Lock),
                    OverLimit = limiter.Lock.HeldPlaces > limiter.Lock.CurrentLimit,
                    ActiveSlots = limiter.Lock.HeldPlaces,
                });

                limiter.PreviousFinished = finished;
                limiter.PreviousFailed = failed;
                limiter.PreviousContentionFailed = contentionFailed;
                limiter.Add(machine.Elapsed, hasUnmetDemand, machine.CpuUtilization);

                if (limiter.Policy.IsProbing)
                {
                    _telemetry?.SetLimiterLatencyBaselineFrozen(limiter.Lock.LimitType, true);
                }
                Apply(limiter, decision);
                if (!limiter.Policy.IsProbing)
                {
                    _telemetry?.SetLimiterLatencyBaselineFrozen(limiter.Lock.LimitType, false);
                }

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

            // What to do about a declared limit is said once, on the first line that needs
            // it: on every line it was half of each of them (#7915).
            var adviceGiven = false;

            foreach (var limiter in _limiters)
            {
                if (resetLimits)
                {
                    limiter.Lock.SetLimit(limiter.Lock.Initial);
                }

                var summary = limiter.ToSummary();

                // A limiter that never moved and that no test waited for has nothing to say.
                // Information for the others, not Debug: a failure that depends on how many
                // tests ran at once can only be understood from a log that says how many did.
                if (summary.IsWorthReporting(_elapsed))
                {
                    _logger.LogSessionMessage(FormatSummary(summary, TestProcessName.Current, includeAdvice: !adviceGiven));
                    adviceGiven |= summary.HasAdvice;
                }
                else if (summary.Waited > TimeSpan.Zero && _logger.IsEnabled(LogLevel.Debug))
                {
                    // A deliberate cap that tests waited for a little: there for whoever asks.
                    // It neither carries the advice nor counts as having given it: the
                    // advice belongs on a line every run shows, and those say it once.
                    _logger.LogDebug(FormatSummary(summary, TestProcessName.Current, includeAdvice: false));
                }
            }
        }
    }

    /// <param name="summary">Where the limiter's limit went.</param>
    /// <param name="processName">The test process the line is from.</param>
    /// <param name="includeAdvice">Whether to say what to do about a declared limit that tests waited for. False once another limiter's line has said it.</param>
    internal static string FormatSummary(AdaptiveLimiterSummary summary, string? processName = null, bool includeAdvice = true)
    {
        var text = new System.Text.StringBuilder();
        text.Append("[ParallelLimiter] ").Append(summary.Name);
        TestProcessName.AppendTo(text, processName).Append(": the limit ");
        AdaptiveParallelismSummary.AppendLimit(text, summary.StartLimit, summary.CurrentLimit, summary.LowestLimit, summary.HighestLimit, summary.Changes, summary.ChangesPutBack);

        if (summary.ThroughputRejections > 0)
        {
            text.Append(" Lowerings put back because fewer tests completed per second: ").Append(summary.ThroughputRejections).Append('.');
        }

        if (summary.LostMeasurements > 0)
        {
            text.Append(" Lowerings put back because queued throughput could no longer be measured: ").Append(summary.LostMeasurements).Append('.');
        }

        if (summary.Waited <= TimeSpan.Zero)
        {
            return text.ToString();
        }

        text.Append(" Tests waited for it for ").Append(AdaptiveParallelismSummary.FormatDuration(summary.Waited));

        if (summary.CanBeRaised)
        {
            if (summary.MostCommonRaiseBlocker != AdaptiveRaiseBlocker.None)
            {
                text.Append("; it was not raised mostly because ").Append(AdaptiveParallelismSummary.Describe(summary.MostCommonRaiseBlocker));
            }

            text.Append('.');
        }
        else
        {
            // The limit is the user's to change, so say what the wait cost and what the
            // machine was doing meanwhile.
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $" while the CPUs were {summary.CpuUtilizationWhileWaiting * 100:0}% busy.");

            // Part of the wait is adaptive parallelism's own doing when it took the limit
            // down: say so before any advice about the limit as declared.
            if (summary.LowestLimit < summary.StartLimit)
            {
                text.Append(" Adaptive parallelism lowered it while its tests saturated the CPUs, which is part of that wait.");
            }

            if (summary.DeclaredAdaptive)
            {
                // About this limiter's own bounds, so it is said for each.
                text.Append(" Its MaximumLimit is not above the limit it starts at, so it could not be raised: set a higher MaximumLimit to let it.");
            }
            else if (includeAdvice && summary.HasAdvice)
            {
                text.Append(" Adaptive parallelism never raises a declared limit. If it is not a hard cap, a higher limit, or no limiter, may shorten the run.");
            }
        }

        return text.ToString();
    }

    // A limiter appears when its lock is created: when the batch that holds its first test
    // is split into lanes, which can be well before that test starts, or when a test reaches
    // it by another path. The startup hold below is counted from the start of the run, not
    // from here or from the limiter's first test. Called with _lock held.
    private void AddNewLimiters()
    {
        var locks = _lockProvider.AdaptiveLocks;

        for (var i = _limiters.Count; i < locks.Length; i++)
        {
            // The hold is for the start of the run, when compilation and fixtures saturate
            // the CPUs whatever the limit. A limiter that appears later has only what is
            // left of it to wait.
            var startupLowerHold = AdaptiveParallelismPolicy.StartupLowerHold - _elapsed;

            _limiters.Add(new Limiter(locks[i], _processorCount, _explorationBudget, startupLowerHold > TimeSpan.Zero ? startupLowerHold : TimeSpan.Zero));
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
    private void Apply(Limiter limiter, AdaptiveDecision decision)
    {
        if (decision.Change == AdaptiveLimitChange.None)
        {
            return;
        }

        var previous = limiter.Lock.CurrentLimit;
        var limit = limiter.Lock.SetLimit(decision.Limit);

        if (limit == previous)
        {
            return;
        }

        _telemetry?.AdvanceLimiterEpoch(limiter.Lock.LimitType, limiter.Lock.LimitChanges);

        limiter.Lowest = Math.Min(limiter.Lowest, limit);
        limiter.Highest = Math.Max(limiter.Highest, limit);
        limiter.Changes++;

        if (AdaptiveParallelismSummary.IsPutBack(decision.Change))
        {
            limiter.ChangesPutBack++;
        }

        if (decision.Change == AdaptiveLimitChange.LowerReverted)
        {
            limiter.ThroughputRejections++;
        }
        else if (decision.Change == AdaptiveLimitChange.LowerLostMeasurement)
        {
            limiter.LostMeasurements++;
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug($"[ParallelLimiter] {limiter.Lock.LimitType.Name}: limit {previous} -> {limit} ({AdaptiveParallelismSummary.Describe(decision.Change)}){AdaptiveParallelismSummary.DescribeMeasurement(decision.Change, limiter.Policy)}");
        }
    }

    private sealed class Limiter(ParallelLimitLock parallelLimitLock, int processorCount, AdaptiveExplorationBudget explorationBudget, TimeSpan startupLowerHold)
    {
        private readonly TimeSpan[] _timeNotRaising = new TimeSpan[AdaptiveParallelismSummary.RaiseBlockerCount];
        private TimeSpan _waited;
        private double _cpuSecondsWhileWaiting;

        public ParallelLimitLock Lock { get; } = parallelLimitLock;

        public AdaptiveParallelismPolicy Policy { get; } = new(
            new ParallelismLimits(parallelLimitLock.Initial, parallelLimitLock.Minimum, parallelLimitLock.Maximum),
            processorCount,
            relievesMemoryPressure: false,
            startupLowerHold,
            explorationBudget,
            oneTestPerProcessorIsEnough: false,
            judgesLoweringByCpuTime: false);

        public long PreviousFinished { get; set; }
        public long PreviousFailed { get; set; }
        public long PreviousContentionFailed { get; set; }
        public int Lowest { get; set; } = parallelLimitLock.Initial;
        public int Highest { get; set; } = parallelLimitLock.Initial;
        public int Changes { get; set; }
        public int ChangesPutBack { get; set; }
        public int ThroughputRejections { get; set; }
        public int LostMeasurements { get; set; }

        public void Add(TimeSpan elapsed, bool hasUnmetDemand, double cpuUtilization)
        {
            if (!hasUnmetDemand)
            {
                return;
            }

            // Only while tests wait for the limit: the rest of the time it holds nothing back,
            // and whatever kept it from being raised then did not matter.
            _waited += elapsed;
            _cpuSecondsWhileWaiting += cpuUtilization * elapsed.TotalSeconds;

            // The policy's reason is from its last whole window. "Fewer tests were ready"
            // cannot explain a sample in which tests are waiting, so it is not charged with it.
            if (Policy.RaiseBlocker != AdaptiveRaiseBlocker.LimitNotReached)
            {
                _timeNotRaising[(int) Policy.RaiseBlocker] += elapsed;
            }
        }

        public AdaptiveLimiterSummary ToSummary() => new(
            Lock.LimitType.Name,
            Lock.Initial,
            Lock.CurrentLimit,
            Lowest,
            Highest,
            Changes,
            ChangesPutBack,
            CanBeRaised: Lock.Maximum > Lock.Initial,
            DeclaredAdaptive: Lock.IsDeclaredAdaptive,
            _waited,
            AdaptiveParallelismSummary.MostCommon(_timeNotRaising),
            _waited > TimeSpan.Zero ? _cpuSecondsWhileWaiting / _waited.TotalSeconds : 0,
            ThroughputRejections, LostMeasurements);
    }
}

/// <summary>
/// Where the limit of one [ParallelLimiter] went over the run, for its summary line.
/// </summary>
/// <param name="Name">The limiter's type name.</param>
/// <param name="StartLimit">The limit the run started at.</param>
/// <param name="CurrentLimit">The limit the run ended at.</param>
/// <param name="LowestLimit">The lowest limit of the run.</param>
/// <param name="HighestLimit">The highest limit of the run.</param>
/// <param name="Changes">How many times the limit changed.</param>
/// <param name="ChangesPutBack">How many of those changes undid one that did not help.</param>
/// <param name="CanBeRaised">Whether the limit may go above where it started: false for a limiter with a declared, fixed limit, and for an adaptive one whose highest limit is where it starts.</param>
/// <param name="DeclaredAdaptive">Whether the limiter is an <see cref="TUnit.Core.Interfaces.IAdaptiveParallelLimit"/>, so its own bounds are what to change.</param>
/// <param name="Waited">How long tests waited for the limiter while it was full.</param>
/// <param name="MostCommonRaiseBlocker">The reason that kept the limit from being raised for the longest of that time.</param>
/// <param name="CpuUtilizationWhileWaiting">Average share of the machine's CPU capacity in use over that time, 0 to 1.</param>
/// <param name="ThroughputRejections">Reductions undone after measuring lower throughput.</param>
/// <param name="LostMeasurements">Reductions undone because queued throughput could no longer be measured.</param>
internal readonly record struct AdaptiveLimiterSummary(
    string Name,
    int StartLimit,
    int CurrentLimit,
    int LowestLimit,
    int HighestLimit,
    int Changes,
    int ChangesPutBack,
    bool CanBeRaised,
    bool DeclaredAdaptive,
    TimeSpan Waited,
    AdaptiveRaiseBlocker MostCommonRaiseBlocker = AdaptiveRaiseBlocker.None,
    double CpuUtilizationWhileWaiting = 0,
    int ThroughputRejections = 0,
    int LostMeasurements = 0)
{
    /// <summary>
    /// Whether the line ends with advice that is the same for every declared limit, so one
    /// line of a run is enough to carry it.
    /// </summary>
    public bool HasAdvice => Waited > TimeSpan.Zero && !CanBeRaised && !DeclaredAdaptive;

    /// <summary>
    /// Whether the limiter gets a line in the output of every run.
    /// </summary>
    /// <param name="runTime">How long limits were followed for.</param>
    /// <remarks>
    /// A limit that moved always does. One that can be raised does when tests waited for it:
    /// a second is a couple of samples, and shorter than that is the limiter doing its job.
    /// A declared limit that stayed where it was is often a deliberate cap, such as one
    /// database connection, and its owner can do nothing with a line about it on every
    /// run. It is reported only when the wait is a share of the run worth acting on.
    /// </remarks>
    public bool IsWorthReporting(TimeSpan runTime)
    {
        if (Changes > 0)
        {
            return true;
        }

        if (Waited < TimeSpan.FromSeconds(1))
        {
            return false;
        }

        return CanBeRaised || Waited.Ticks >= runTime.Ticks * AdaptiveParallelismSummary.NotableShare;
    }
}
#endif
