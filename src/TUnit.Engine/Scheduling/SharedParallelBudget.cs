using System.Security.Cryptography;
using System.Text;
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
    private readonly ILogger _logger;
    private readonly string _name;
    private readonly int _budget;
    private readonly SharedParallelBudgetMembership _membership;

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

    private SharedParallelBudget(MaxParallelismLimiter limiter, ILogger logger, string name, SharedParallelBudgetMembership membership)
    {
        _limiter = limiter;
        _logger = logger;
        _name = name;
        _membership = membership;

        // What this process would run alone with a fixed limit. Processes that are
        // configured alike agree on it.
        _budget = limiter.Limits.SharedBudget;
    }

    /// <summary>
    /// The name of the budget this process shares, or <c>null</c> when it shares none.
    /// </summary>
    public static string? GetConfiguredName()
    {
        var name = Environment.GetEnvironmentVariable(EnvironmentConstants.SharedParallelBudget)?.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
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
    public static SharedParallelBudget? Start(MaxParallelismLimiter limiter, ILogger logger)
    {
        if (!limiter.Limits.IsShared || GetConfiguredName() is not { } name)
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
            budget = new SharedParallelBudget(limiter, logger, name, membership);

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

    private void Refresh()
    {
        var (members, position) = _membership.CountMembers();
        SetPart(GetPart(_budget, members, position), members);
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

        // A range reads as a setting unless the line says what moved it.
        var grows = lowestPart == highestPart ? "" : " (the part grows as other processes finish)";

        var parts = adaptive
            ? $"had a part of {range} tests in parallel{grows}, which is where its adaptive limit starts"
            : $"ran at most {range} tests in parallel";

        var source = processName is null ? "" : $" ({processName})";

        return mostMembers <= 1
            ? $"Shared parallel budget '{name}'{source}: no other test process shared the budget of {budget}, so this one {parts}"
            : $"Shared parallel budget '{name}'{source}: up to {mostMembers} test processes shared a budget of {budget}, and this one {parts}";
    }

    public void Dispose()
    {
        _stopSignal.Set();

        // The thread wakes on the signal, and a refresh opens a few files, so this returns
        // at once. The timeout only guards against a file system that hangs.
        _thread?.Join(TimeSpan.FromSeconds(1));

        string summary;

        lock (_stateLock)
        {
            if (_stopped)
            {
                return;
            }

            // From here a refresh that outlived the join can no longer change the limit.
            _stopped = true;
            summary = FormatSummary(_name, _budget, _lowestPart, _highestPart, _mostMembers, _limiter.Limits.IsAdaptive, TestProcessName.Current);
        }

        // The other processes take this one's part once its file is closed.
        _membership.Dispose();

        // Processes started from here on are not started by a member of this budget. The
        // value this process inherited is put back: it may run under a member of another.
        Environment.SetEnvironmentVariable(EnvironmentConstants.SharedParallelBudgetMember, _inheritedMemberOf);

        // Information, not Debug: a failure that depends on how many tests ran at once can
        // only be understood from a log that says how many did.
        _logger.LogSessionMessage(summary);
    }
}

/// <summary>
/// One process's membership of a shared parallel budget: a file in the budget's directory
/// that the process holds open with no sharing for as long as it is a member.
/// </summary>
internal sealed class SharedParallelBudgetMembership : IDisposable
{
    private const string Extension = ".member";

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
        lock (_fileLock)
        {
            _disposed = true;
            _file.Dispose();
        }
    }
}
