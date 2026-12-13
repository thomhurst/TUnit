using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Configuration;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Splits one parallel test budget between the test processes on this machine that name the
/// same budget in <c>TUNIT_SHARED_PARALLEL_BUDGET</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each process sizes its limit as if it had the whole machine, so three test projects run
/// at once on a 4-processor CI runner start 24 tests between them. With a shared budget each
/// process takes an equal part of one machine's worth, and takes over the parts of processes
/// that finish.
/// </para>
/// <para>
/// A process with a fixed limit is held to its part. With adaptive parallelism the part is
/// where the process starts, and where it comes back down to when another process joins: the
/// limit moves from there as the machine allows (see <see cref="MaxParallelismLimiter.SetShare"/>).
/// </para>
/// <para>
/// A test process that a member starts, from one of its tests, does not join: it runs
/// inside that test, and as a member it would take a part away from the process that started it.
/// </para>
/// <para>
/// A process is a member of the budget while it runs tests. It shows that by holding a file
/// in the budget's directory open with no sharing. The operating system closes the file when
/// the process ends, however it ends, so a crashed process gives its part back without any
/// timeout. Every process counts the members and sets its own part from the count, and since
/// all of them count the same files in the same order, the parts add up to the budget.
/// </para>
/// <para>
/// This is experimental: its behavior may change, or it may be removed, in a future release.
/// </para>
/// </remarks>
internal sealed class SharedParallelBudget : IDisposable
{
    // Other processes take up to this long to notice that one has started or finished.
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);

    private readonly MaxParallelismLimiter _limiter;
    private readonly ParallelLimitLockProvider? _lockProvider;
    private readonly ILogger _logger;
    private readonly string _name;
    private readonly int _budget;
    private readonly bool _isAutoConfigured;
    private readonly SharedParallelBudgetMembership _membership;
    private readonly SharedBudgetPressureGate _pressureGate = new();

    // Smoothed EWMA of this process's own CPU cores so single 500ms bursts never flap peers.
    private double _smoothedOwnCores;
    private bool _hasSmoothedOwnCores;

    // What the member variable held when this process started: set when it was started by a
    // member of another budget. Put back when this process leaves its own.
    private string? _inheritedMemberOf;

    // Never disposed: the refresh thread may still be waiting on it after Dispose returns.
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private Thread? _thread;

    // Guards the fields below, so no change lands after Dispose has reported the summary.
    private readonly Lock _stateLock = new();
    private bool _stopped;
    // The lowest and highest part this process has had. Set by the first count of the members.
    private int _lowestPart = int.MaxValue;
    private int _highestPart;
    private int _part;
    private int _mostMembers = 1;
    private bool _everEngagedAutoCap;
    private int _engagedBudget;
    private double _peakCollectiveCpuShare;

    private SharedParallelBudget(
        MaxParallelismLimiter limiter,
        ILogger logger,
        string name,
        bool isAutoConfigured,
        SharedParallelBudgetMembership membership,
        ParallelLimitLockProvider? lockProvider)
    {
        _limiter = limiter;
        _lockProvider = lockProvider;
        _logger = logger;
        _name = name;
        _isAutoConfigured = isAutoConfigured;
        _membership = membership;

        // What this process would run alone with a fixed limit. Processes that are
        // configured alike agree on it.
        _budget = limiter.Limits.SharedBudget;
    }

    /// <summary>
    /// The name of the budget this process shares, or <c>null</c> when it shares none.
    /// In adaptive mode inside a CI job, auto-derives a job-scoped budget unless explicitly
    /// disabled with <c>TUNIT_SHARED_PARALLEL_BUDGET=0|off|false|none</c>.
    /// </summary>
    public static string? GetConfiguredName(bool isAdaptive = false)
        => GetConfiguredName(isAdaptive, out _);

    public static string? GetConfiguredName(bool isAdaptive, out bool isAutoConfigured)
    {
        isAutoConfigured = false;
        var configured = Environment.GetEnvironmentVariable(EnvironmentConstants.SharedParallelBudget)?.Trim();
        if (configured is { Length: > 0 })
        {
            if (configured.Equals("0", StringComparison.OrdinalIgnoreCase)
                || configured.Equals("false", StringComparison.OrdinalIgnoreCase)
                || configured.Equals("off", StringComparison.OrdinalIgnoreCase)
                || configured.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (configured.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                isAutoConfigured = isAdaptive;
                return DeriveAutoBudgetName() ?? $"tunit-auto-local-{Environment.UserName}";
            }

            return configured;
        }

        if (!isAdaptive)
        {
            return null;
        }

        var autoName = DeriveAutoBudgetName();
        isAutoConfigured = autoName is not null;
        return autoName;
    }

    private static string? DeriveAutoBudgetName()
    {
        // Auto-coordinate sibling test processes sharing one CI runner job (e.g. dotnet test
        // over a multi-project solution) without affecting unrelated local runs.
        var ghRunId = Environment.GetEnvironmentVariable(EnvironmentConstants.GitHubRunId);
        if (!string.IsNullOrEmpty(ghRunId))
        {
            var ghJob = Environment.GetEnvironmentVariable(EnvironmentConstants.GitHubJob) ?? "job";
            var ghAttempt = Environment.GetEnvironmentVariable(EnvironmentConstants.GitHubRunAttempt) ?? "1";
            return $"tunit-ci-gh-{ghRunId}-{ghAttempt}-{ghJob}";
        }

        var gitlabJobId = Environment.GetEnvironmentVariable("CI_JOB_ID");
        if (!string.IsNullOrEmpty(gitlabJobId))
        {
            return $"tunit-ci-gl-{gitlabJobId}";
        }

        var azpJobId = Environment.GetEnvironmentVariable("SYSTEM_JOBID");
        if (!string.IsNullOrEmpty(azpJobId))
        {
            return $"tunit-ci-azp-{azpJobId}";
        }

        return null;
    }

    /// <summary>
    /// The directory that holds the member files of the budget called <paramref name="name"/>.
    /// </summary>
    internal static string GetDirectory(string name)
    {
        // The name is the user's, and may hold characters a file system does not allow.
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(name));
        var directoryName = BitConverter.ToString(hash, 0, 8).Replace("-", "");
        return Path.Combine(Path.GetTempPath(), "tunit-shared-parallel-budget", directoryName);
    }

    /// <summary>
    /// Joins the budget and starts keeping this process to its part of it. Returns
    /// <c>null</c> when no budget is configured, or when it cannot be joined.
    /// </summary>
    public static SharedParallelBudget? Start(MaxParallelismLimiter limiter, ILogger logger, ParallelLimitLockProvider? lockProvider = null)
    {
        if (!limiter.Limits.IsShared || GetConfiguredName(limiter.Limits.IsAdaptive, out var isAutoConfigured) is not { } name)
        {
            return null;
        }

        // Set by a member for the processes it starts, which inherit its environment. The
        // processes of one test run are started side by side by a script or a CI job, which
        // names the budget and does not set this.
        if (string.Equals(Environment.GetEnvironmentVariable(EnvironmentConstants.SharedParallelBudgetMember), name, StringComparison.Ordinal))
        {
            logger.LogDebug($"Shared parallel budget '{name}': this process was started by a test process that shares the budget, so it does not take a part of it");
            return null;
        }

#if NET
        // No threads and no other processes there.
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            return null;
        }
#endif

        SharedParallelBudget budget;

        try
        {
            var membership = SharedParallelBudgetMembership.Join(GetDirectory(name));
            budget = new SharedParallelBudget(limiter, logger, name, isAutoConfigured, membership, lockProvider);

            try
            {
                // Before the first test starts, so this process never runs more than its part.
                budget.Refresh();
            }
            catch
            {
                // Nothing has been handed to the caller to dispose yet.
                membership.Dispose();
                limiter.ClearShare();
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger.LogWarning($"The shared parallel budget '{name}' could not be joined, so this process uses its whole parallel test limit of {limiter.Limits.Initial}: {ex.Message}");
            return null;
        }

        budget._inheritedMemberOf = Environment.GetEnvironmentVariable(EnvironmentConstants.SharedParallelBudgetMember);
        Environment.SetEnvironmentVariable(EnvironmentConstants.SharedParallelBudgetMember, name);

        // A dedicated thread: the part must follow the other processes while every pool
        // thread is busy or blocked.
        var thread = new Thread(budget.Run)
        {
            IsBackground = true,
            Name = "TUnit shared parallel budget",
        };
        budget._thread = thread;
        thread.Start();
        return budget;
    }

    /// <summary>
    /// The part of <paramref name="budget"/> that goes to the member at
    /// <paramref name="position"/> of <paramref name="members"/>, counted in an order every
    /// member agrees on. The parts differ by at most one and add up to the budget, except
    /// that every member gets at least one, so that none of them is starved.
    /// </summary>
    internal static int GetPart(int budget, int members, int position)
    {
        if (members <= 1)
        {
            return Math.Max(1, budget);
        }

        var part = budget / members + (position < budget % members ? 1 : 0);
        return Math.Max(1, part);
    }

#if NET
    [System.Runtime.Versioning.UnsupportedOSPlatform("browser")]
#endif
    private void Run()
    {
        try
        {
            var failing = false;

            while (!_stopSignal.Wait(RefreshInterval))
            {
                try
                {
                    Refresh();
                    failing = false;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The directory could not be read this time. This process is still a
                    // member, and the others still count it, so it keeps the part it had
                    // and counts again on the next round.
                    if (!failing)
                    {
                        failing = true;
                        _logger.LogDebug($"Shared parallel budget '{_name}': the other test processes could not be counted, so this one keeps its part for now: {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // An exception escaping a dedicated thread terminates the process. This process
            // can no longer follow the others, so it leaves the budget: its file is closed,
            // the others split the budget without it, and it runs as it would alone.
            _logger.LogDebug($"Shared parallel budget '{_name}' stopped after an error; this process left the budget and uses its whole limit again: {ex}");
            _membership.Dispose();

            // No longer a member, so a test process started from here on is not started by
            // one of this budget. It may still run under a member of another.
            Environment.SetEnvironmentVariable(EnvironmentConstants.SharedParallelBudgetMember, _inheritedMemberOf);

            lock (_stateLock)
            {
                if (!_stopped)
                {
                    _limiter.ClearShare();
                }
            }
        }
    }

    /// <summary>
    /// Work-conserving Max-Min Fair water-filling allocation of <paramref name="totalBudget"/>
    /// across sibling processes according to their live <paramref name="demands"/>. A process
    /// blocked in a serial phase or behind a narrow [ParallelLimiter] takes only what it can
    /// use, releasing idle slots immediately to siblings with queued work (#7915).
    /// </summary>
    internal static int ComputeDemandWeightedPart(int totalBudget, ReadOnlySpan<int> demands, int ownIndex)
    {
        var members = demands.Length;
        if (members <= 1)
        {
            return Math.Max(1, totalBudget);
        }

        if (ownIndex < 0 || ownIndex >= members)
        {
            return GetPart(totalBudget, members, Math.Clamp(ownIndex, 0, members - 1));
        }

        if (totalBudget <= members)
        {
            return 1;
        }

        Span<int> allocation = members <= 64 ? stackalloc int[members] : new int[members];
        allocation.Fill(1);
        var remaining = totalBudget - members;

        while (remaining > 0)
        {
            var progressed = false;
            for (var i = 0; i < members && remaining > 0; i++)
            {
                if (allocation[i] < demands[i])
                {
                    allocation[i]++;
                    remaining--;
                    progressed = true;
                }
            }

            if (!progressed)
            {
                // All members' current demands are satisfied; distribute spare headroom evenly
                // so any member whose demand rises next has room without waiting a full cycle.
                var extra = remaining / members;
                var remainder = remaining % members;
                return allocation[ownIndex] + extra + (ownIndex < remainder ? 1 : 0);
            }
        }

        return allocation[ownIndex];
    }

    /// <summary>
    /// Computes the machine-wide shared budget when multiple sibling processes share a runner.
    /// A solo process (<paramref name="members"/> &lt;= 1) is never contracted or expanded by
    /// the shared budget: its own adaptive controller manages it directly.
    /// </summary>
    internal static int ComputeDynamicBudget(
        int fixedBudget,
        int maxAdaptiveBudget,
        int processorCount,
        double collectiveOwnCores,
        int members,
        bool isAdaptive)
    {
        if (!isAdaptive || members <= 1)
        {
            return Math.Max(1, fixedBudget);
        }

        var cores = Math.Max(1, processorCount);
        var utilization = collectiveOwnCores / cores;

        if (utilization >= SharedBudgetPressureGate.EngageUtilization)
        {
            // Siblings are collectively saturating the machine: cap total concurrency near 1.5x cores
            // so cores stay fed without N * Initial thread oversubscription.
            var cpuBoundTarget = Math.Max(members, Math.Min(fixedBudget, (int) Math.Ceiling(cores * 1.5)));
            return Math.Max(1, cpuBoundTarget);
        }

        if (utilization <= SharedBudgetPressureGate.ReleaseUtilization)
        {
            // Siblings are I/O-bound with ample CPU headroom: allow each sibling room without
            // artificially dividing the fixed budget below what the machine comfortably handles.
            var ioTarget = Math.Min(maxAdaptiveBudget, Math.Max(fixedBudget, cores * 4));
            return Math.Max(fixedBudget, ioTarget);
        }

        return Math.Max(members, fixedBudget);
    }

    private void Refresh()
    {
        var ownDemand = EstimateOwnDemand();
        var rawOwnCores = _limiter.OwnCpuCores;
        if (_hasSmoothedOwnCores)
        {
            _smoothedOwnCores = _smoothedOwnCores * 0.75 + rawOwnCores * 0.25;
        }
        else
        {
            _smoothedOwnCores = rawOwnCores;
            _hasSmoothedOwnCores = rawOwnCores > 0;
        }

        _membership.PublishDemand(ownDemand, _smoothedOwnCores);

        var snapshot = _membership.ReadMembersWithDemand(_budget, ownDemand, _smoothedOwnCores);
        var processorCount = Math.Max(1, Environment.ProcessorCount);
        var collectiveCpuShare = snapshot.CollectiveOwnCores / processorCount;
        _limiter.UpdateCollectiveBudgetCpuShare(collectiveCpuShare);

        if (!_limiter.Limits.IsAdaptive)
        {
            var fixedPart = ComputeDemandWeightedPart(_budget, snapshot.Demands, snapshot.OwnPosition);
            SetPart(fixedPart, snapshot.Members);
            return;
        }

        if (_isAutoConfigured)
        {
            // CI auto-coordination is completely passive when running alone or when sibling
            // processes are I/O-bound. It engages a demand-weighted soft CPU ceiling only
            // after sustained collective CPU saturation across multiple sibling processes,
            // with hysteresis so limits never flap on 500ms bursts (#7915).
            var engaged = _pressureGate.Update(RefreshInterval, collectiveCpuShare, snapshot.Members);
            if (!engaged)
            {
                SetAutoCap(cap: null, sharedCpuBudget: 0, snapshot.Members, collectiveCpuShare);
                return;
            }

            var sharedCpuBudget = Math.Max(snapshot.Members, Math.Min(_budget, (int) Math.Ceiling(processorCount * 1.5)));
            var cap = ComputeDemandWeightedPart(sharedCpuBudget, snapshot.Demands, snapshot.OwnPosition);
            SetAutoCap(cap, sharedCpuBudget, snapshot.Members, collectiveCpuShare);
            return;
        }

        // Explicit TUNIT_SHARED_PARALLEL_BUDGET in adaptive mode: a solo process runs at its
        // full budget without flapping; multiple siblings split the budget by live demand.
        var explicitBudget = snapshot.Members <= 1 ? _budget : Math.Max(snapshot.Members, _budget);
        var part = ComputeDemandWeightedPart(explicitBudget, snapshot.Demands, snapshot.OwnPosition);
        SetPart(part, snapshot.Members);
    }

    private int EstimateOwnDemand()
    {
        if (_limiter.Activity.InSequentialPhase)
        {
            return 1;
        }

        var additionalLimiterDemand = 0;
        if (_lockProvider is not null)
        {
            foreach (var lockItem in _lockProvider.AllLocks)
            {
                // Running limiter tests already hold session slots (HeldSlots). Add only
                // queued limiter tests that can still enter free places of their limiter.
                var freePlaces = Math.Max(0, lockItem.CurrentLimit - lockItem.HeldPlaces);
                var waitingForLimiter = lockItem.Backlog + lockItem.Waiting;
                if (freePlaces > 0 && waitingForLimiter > 0)
                {
                    additionalLimiterDemand += Math.Min(freePlaces, waitingForLimiter);
                }
            }
        }

        // Before tests enter workers (initial startup), default to full fixed budget so we don't
        // advertise 0 demand before ExecuteGroupedTestsAsync populates the backlog.
        var estimated = _limiter.EstimateDemandedSlots(additionalLimiterDemand);
        return estimated > 0 ? estimated : _budget;
    }

    private void SetAutoCap(int? cap, int sharedCpuBudget, int members, double collectiveCpuShare)
    {
        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            var previous = _part;
            _mostMembers = Math.Max(_mostMembers, members);
            if (members > 1 && collectiveCpuShare > _peakCollectiveCpuShare)
            {
                _peakCollectiveCpuShare = collectiveCpuShare;
            }
            _limiter.SetAdaptiveSharedCeiling(cap, members);

            if (cap is { } value)
            {
                _part = value;
                _everEngagedAutoCap = true;
                _engagedBudget = sharedCpuBudget;
                _lowestPart = Math.Min(_lowestPart, value);
                _highestPart = Math.Max(_highestPart, value);

                if (value != previous && _logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug($"Shared parallel budget '{_name}': {members} test processes collectively saturated the CPUs; soft cap for this process is {value} of {sharedCpuBudget} tests in parallel");
                }
            }
            else if (previous != 0)
            {
                _part = 0;
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug($"Shared parallel budget '{_name}': collective CPU pressure eased; shared soft cap released");
                }
            }
        }
    }

    private void SetPart(int part, int members)
    {
        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            var previous = _part;
            _part = part;
            _limiter.SetShare(part, members);
            _lowestPart = Math.Min(_lowestPart, part);
            _highestPart = Math.Max(_highestPart, part);
            _mostMembers = Math.Max(_mostMembers, members);

            if (part != previous && _logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug($"Shared parallel budget '{_name}': {members} test {(members == 1 ? "process shares" : "processes share")} a budget of {_budget}, so this one's part is {part} tests in parallel");
            }
        }
    }

    /// <param name="name">The budget's name.</param>
    /// <param name="budget">The number of parallel tests the members split.</param>
    /// <param name="lowestPart">The smallest part this process had.</param>
    /// <param name="highestPart">The largest part this process had.</param>
    /// <param name="mostMembers">The most processes that shared the budget at once.</param>
    /// <param name="adaptive">Whether the limit is adaptive, so the part is where it starts and not the most tests that ran.</param>
    /// <param name="processName">The test process the line is from.</param>
    internal static string FormatSummary(string name, int budget, int lowestPart, int highestPart, int mostMembers, bool adaptive = false, string? processName = null)
    {
        var range = lowestPart == highestPart ? $"{lowestPart}" : $"{lowestPart} to {highestPart}";

        // Only explain that the part grew as other processes finished when multiple processes shared it.
        var grows = lowestPart == highestPart || mostMembers <= 1 ? "" : " (the part grows as other processes finish)";

        var parts = adaptive
            ? $"had a part of {range} tests in parallel{grows}, which is where its adaptive limit starts"
            : $"ran at most {range} tests in parallel";

        var source = processName is null ? "" : $" ({processName})";

        return mostMembers <= 1
            ? $"Shared parallel budget '{name}'{source}: no other test process shared the budget of {budget}, so this one {parts}"
            : $"Shared parallel budget '{name}'{source}: up to {mostMembers} test processes shared a budget of {budget}, and this one {parts}";
    }

    internal static string FormatAutoCoordinatedSummary(
        string name,
        int mostMembers,
        bool everEngagedCap,
        int engagedBudget,
        int lowestCap,
        int highestCap,
        string? processName = null,
        double peakCollectiveCpuShare = 0)
    {
        var source = processName is null ? "" : $" ({processName})";

        if (mostMembers <= 1)
        {
            return $"Shared parallel budget '{name}'{source}: no other test process joined this CI job, so no shared cap was applied";
        }

        if (!everEngagedCap)
        {
            var thresholdPercent = SharedBudgetPressureGate.EngageUtilization * 100;
            if (peakCollectiveCpuShare > 0)
            {
                var peakPercent = Math.Min(1.0, peakCollectiveCpuShare) * 100;
                if (peakCollectiveCpuShare < SharedBudgetPressureGate.EngageUtilization
                    && Math.Round(peakPercent) < Math.Round(thresholdPercent))
                {
                    return FormattableString.Invariant(
                        $"Shared parallel budget '{name}'{source}: up to {mostMembers} test processes coordinated on this runner; measured test-process CPU peaked at {peakPercent:0}% of capacity (below the {thresholdPercent:0}% shared-cap threshold; only sampled test-process CPU counts toward this cap), so no shared cap was applied");
                }

                return FormattableString.Invariant(
                    $"Shared parallel budget '{name}'{source}: up to {mostMembers} test processes coordinated on this runner; test processes briefly peaked at {peakPercent:0}% of CPU capacity (did not sustain {thresholdPercent:0}% for {SharedBudgetPressureGate.EngageDuration.TotalSeconds:0}s), so no shared cap was applied");
            }

            return FormattableString.Invariant(
                $"Shared parallel budget '{name}'{source}: up to {mostMembers} test processes coordinated on this runner; test-process CPU stayed below the {thresholdPercent:0}% shared-cap threshold (excluding containers/external processes), so no shared cap was applied");
        }

        var range = lowestCap == highestCap ? $"{lowestCap}" : $"{lowestCap} to {highestCap}";
        return $"Shared parallel budget '{name}'{source}: up to {mostMembers} test processes coordinated under collective CPU load (shared CPU budget {engagedBudget}), capping this process to {range} tests in parallel";
    }

    public void Dispose()
    {
        _stopSignal.Set();

        // The thread wakes on the signal, and a refresh opens a few files, so this returns
        // at once. The timeout only guards against a file system that hangs.
        _thread?.Join(TimeSpan.FromSeconds(1));

        string summary;
        bool logAsSessionMessage;

        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            // From here a refresh that outlived the join can no longer change the limit.
            _stopped = true;
            if (_isAutoConfigured)
            {
                // A solo CI process with auto-coordination needs no session-level budget line.
                logAsSessionMessage = _mostMembers > 1;
                summary = FormatAutoCoordinatedSummary(
                    _name,
                    _mostMembers,
                    _everEngagedAutoCap,
                    _engagedBudget,
                    _lowestPart,
                    _highestPart,
                    TestProcessName.Current,
                    _peakCollectiveCpuShare);
            }
            else
            {
                logAsSessionMessage = true;
                summary = FormatSummary(_name, _budget, _lowestPart, _highestPart, _mostMembers, _limiter.Limits.IsAdaptive, TestProcessName.Current);
            }
        }

        // The other processes take this one's part once its file is closed.
        _membership.Dispose();

        // Processes started from here on are not started by a member of this budget. The
        // value this process inherited is put back: it may run under a member of another.
        Environment.SetEnvironmentVariable(EnvironmentConstants.SharedParallelBudgetMember, _inheritedMemberOf);

        if (logAsSessionMessage)
        {
            // Information, not Debug: a failure that depends on how many tests ran at once can
            // only be understood from a log that says how many did.
            _logger.LogSessionMessage(summary);
        }
        else if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug(summary);
        }
    }
}

/// <summary>
/// Hysteretic collective-CPU pressure gate for auto-coordinated sibling processes.
/// Prevents single-sample 500ms flapping and avoids throttling I/O-bound or solo processes.
/// </summary>
internal sealed class SharedBudgetPressureGate
{
    internal const double EngageUtilization = 0.85;
    internal const double ReleaseUtilization = 0.65;
    internal static readonly TimeSpan EngageDuration = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan ReleaseDuration = TimeSpan.FromSeconds(3);

    private bool _engaged;
    private TimeSpan _highDuration;
    private TimeSpan _lowDuration;

    public bool IsEngaged => _engaged;

    public bool Update(TimeSpan elapsed, double collectiveCpuUtilization, int members)
    {
        if (members <= 1)
        {
            _engaged = false;
            _highDuration = TimeSpan.Zero;
            _lowDuration = TimeSpan.Zero;
            return false;
        }

        if (!_engaged)
        {
            if (collectiveCpuUtilization >= EngageUtilization)
            {
                _highDuration += elapsed;
                if (_highDuration >= EngageDuration)
                {
                    _engaged = true;
                    _highDuration = TimeSpan.Zero;
                    _lowDuration = TimeSpan.Zero;
                }
            }
            else
            {
                _highDuration = TimeSpan.Zero;
            }
        }
        else
        {
            if (collectiveCpuUtilization <= ReleaseUtilization)
            {
                _lowDuration += elapsed;
                if (_lowDuration >= ReleaseDuration)
                {
                    _engaged = false;
                    _highDuration = TimeSpan.Zero;
                    _lowDuration = TimeSpan.Zero;
                }
            }
            else
            {
                _lowDuration = TimeSpan.Zero;
            }
        }

        return _engaged;
    }
}

/// <summary>
/// One process's membership of a shared parallel budget: a file in the budget's directory
/// that the process holds open with no sharing for as long as it is a member.
/// </summary>
internal sealed class SharedParallelBudgetMembership : IDisposable
{
    private const string Extension = ".member";
    private const string DemandExtension = ".demand";

    // Off Windows a file is created first and locked second, so for a moment a new member's
    // file exists unlocked. A file younger than this is taken to belong to a live process
    // without being opened: opening it could take the lock its owner is about to take.
    internal static readonly TimeSpan JoinGrace = TimeSpan.FromSeconds(5);

    private readonly string _directory;
    private readonly Func<DateTime> _utcNow;

    // Guards the two fields below and _disposed, so a file that replaces a deleted one is
    // never created after Dispose, where nothing would close it.
    private readonly Lock _fileLock = new();
    private string _fileName;
    private FileStream _file;
    private bool _disposed;

    private SharedParallelBudgetMembership(string directory, Func<DateTime> utcNow)
    {
        _directory = directory;
        _utcNow = utcNow;
        (_fileName, _file) = CreateFile(directory);
    }

    /// <param name="directory">The budget's directory.</param>
    /// <param name="utcNow">The clock that files' ages are measured by. The system clock when <c>null</c>.</param>
    public static SharedParallelBudgetMembership Join(string directory, Func<DateTime>? utcNow = null)
        => new(directory, utcNow ?? (static () => DateTime.UtcNow));

    private static (string FileName, FileStream File) CreateFile(string directory)
    {
        Directory.CreateDirectory(directory);

        // Unique, so two processes never contend for one file, and a process id that the
        // operating system reuses is not mistaken for the process that had it before.
        var fileName = Guid.NewGuid().ToString("N") + Extension;

        // Deleted by the operating system or the runtime when it is closed.
        var file = new FileStream(
            Path.Combine(directory, fileName),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 1,
            FileOptions.DeleteOnClose);

        try
        {
            VerifyFileIsLocked(Path.Combine(directory, fileName));
        }
        catch
        {
            file.Dispose();
            throw;
        }

        return (fileName, file);
    }

    /// <summary>
    /// Throws when holding a file open does not keep others from opening it. Off Windows the
    /// runtime locks files only where the file system supports it, and not at all when
    /// DOTNET_SYSTEM_IO_DISABLEFILELOCKING is set. Without locks every member's file would
    /// look abandoned to the others, who would delete it and take the whole budget each.
    /// </summary>
    private static void VerifyFileIsLocked(string path)
    {
        try
        {
            // No DeleteOnClose: this is the file the process is about to rely on.
            using var second = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
        }
        catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
        {
            // A sharing violation, as it should be.
            return;
        }

        throw new NotSupportedException("files in the temporary directory are not locked while they are open, so test processes cannot tell which of them are still running");
    }

    public void PublishDemand(int demandedSlots, double ownCores)
    {
        string path;
        lock (_fileLock)
        {
            if (_disposed)
            {
                return;
            }

            path = GetDemandPath(_directory, _fileName);
        }

        try
        {
            var coresMilli = (int) Math.Clamp(Math.Round(ownCores * 1000), 0, 1_000_000);
            var payload = FormattableString.Invariant($"{Math.Max(0, demandedSlots)} {coresMilli}\n");
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, bufferSize: 64);
            var bytes = Encoding.ASCII.GetBytes(payload);
            stream.Write(bytes, 0, bytes.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort telemetry: peers fall back to full demand and 0 cores if unreadable.
        }
    }

    internal readonly record struct MemberDemandSnapshot(int Members, int OwnPosition, int[] Demands, double CollectiveOwnCores);

    public MemberDemandSnapshot ReadMembersWithDemand(int defaultDemand, int ownDemand, double ownCores)
    {
        var files = ListFiles();
        string ownFileName;

        lock (_fileLock)
        {
            if (_disposed)
            {
                return new MemberDemandSnapshot(1, 0, [ownDemand], ownCores);
            }

            if (Array.IndexOf(files, Path.Combine(_directory, _fileName)) < 0)
            {
                _file.Dispose();
                (_fileName, _file) = CreateFile(_directory);
                files = ListFiles();
            }

            ownFileName = _fileName;
        }

        var live = new List<(string FileName, int Demand, double Cores)>
        {
            (ownFileName, Math.Max(0, ownDemand), Math.Max(0, ownCores))
        };
        var now = _utcNow();

        foreach (var path in files)
        {
            var fileName = Path.GetFileName(path);

            if (string.Equals(fileName, ownFileName, StringComparison.Ordinal) || !IsHeldByAnotherProcess(path, now))
            {
                continue;
            }

            var (demand, cores) = TryReadPeerDemand(GetDemandPath(_directory, fileName), defaultDemand);
            live.Add((fileName, demand, cores));
        }

        live.Sort(static (a, b) => string.CompareOrdinal(a.FileName, b.FileName));

        var demands = new int[live.Count];
        var ownPosition = 0;
        var collectiveCores = 0.0;
        for (var i = 0; i < live.Count; i++)
        {
            demands[i] = live[i].Demand;
            collectiveCores += live[i].Cores;
            if (string.Equals(live[i].FileName, ownFileName, StringComparison.Ordinal))
            {
                ownPosition = i;
            }
        }

        return new MemberDemandSnapshot(live.Count, ownPosition, demands, collectiveCores);
    }

    private static string GetDemandPath(string directory, string memberFileName)
        => Path.Combine(directory, Path.ChangeExtension(memberFileName, DemandExtension));

    private static (int Demand, double Cores) TryReadPeerDemand(string demandPath, int defaultDemand)
    {
        try
        {
            using var stream = new FileStream(demandPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 64);
            var buffer = new byte[64];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                return (defaultDemand, 0);
            }

            var text = Encoding.ASCII.GetString(buffer, 0, read).Trim();
            var space = text.IndexOf(' ');
            if (space <= 0)
            {
                return (defaultDemand, 0);
            }

            if (int.TryParse(text.Substring(0, space), NumberStyles.None, CultureInfo.InvariantCulture, out var demand)
                && int.TryParse(text.Substring(space + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var coresMilli))
            {
                return (Math.Max(0, demand), Math.Max(0, coresMilli) / 1000.0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return (defaultDemand, 0);
    }

    /// <summary>
    /// Counts the processes that are members now, this one included, and says where this one
    /// comes in the order every member sees them in.
    /// </summary>
    public (int Members, int Position) CountMembers()
    {
        var files = ListFiles();
        string ownFileName;

        lock (_fileLock)
        {
            if (_disposed)
            {
                return (1, 0);
            }

            if (Array.IndexOf(files, Path.Combine(_directory, _fileName)) < 0)
            {
                // Something deleted this process's file, so the other processes no longer
                // count it. Join again. A cleaner of temporary files can do that, and so can
                // another member: one that looks at the file after the grace period, in the
                // moment before this process has locked it, finds it unlocked and removes it.
                _file.Dispose();
                (_fileName, _file) = CreateFile(_directory);
                files = ListFiles();
            }

            ownFileName = _fileName;
        }

        var members = 1;
        var position = 0;
        var now = _utcNow();

        foreach (var path in files)
        {
            var fileName = Path.GetFileName(path);

            if (string.Equals(fileName, ownFileName, StringComparison.Ordinal) || !IsHeldByAnotherProcess(path, now))
            {
                continue;
            }

            members++;

            if (string.CompareOrdinal(fileName, ownFileName) < 0)
            {
                position++;
            }
        }

        return (members, position);
    }

    private string[] ListFiles()
    {
        try
        {
            return Directory.GetFiles(_directory, "*" + Extension);
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>
    /// Whether the process that created the file still holds it. A file nobody holds was
    /// left by a process that was killed before the file could be deleted, and is removed.
    /// </summary>
    private static bool IsHeldByAnotherProcess(string path, DateTime utcNow)
    {
        try
        {
            // A missing file reads as the year 1601, which is past the grace period.
            if (utcNow - File.GetLastWriteTimeUtc(path) < JoinGrace)
            {
                return true;
            }

            // Opening it with no sharing succeeds only when no process holds it.
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
            TryDeleteFile(Path.ChangeExtension(path, DemandExtension));
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            // A sharing violation: its process is alive.
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Another user's process. It runs tests on this machine all the same.
            return true;
        }
    }

    public void Dispose()
    {
        string? demandPath = null;
        lock (_fileLock)
        {
            _disposed = true;
            demandPath = GetDemandPath(_directory, _fileName);
            _file.Dispose();
        }

        TryDeleteFile(demandPath);
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
