#if NET
using System.Globalization;
using System.Runtime.InteropServices;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Finds this process's descendants from the parent process ID in each <c>/proc/[pid]/stat</c>.
/// </summary>
internal sealed class LinuxProcessTreeReader : IProcessTreeReader
{
    // sysconf(_SC_CLK_TCK): the unit of the CPU times in /proc/[pid]/stat.
    private const int ClockTicksPerSecondName = 2;
    private const int DefaultClockTicksPerSecond = 100;

    // No process tree is this deep. The bound ends the walk if a reused process ID closes a loop.
    private const int MaxDepth = 64;

    private readonly Func<IEnumerable<int>> _listProcessIds;
    private readonly Func<string, string?> _readFile;
    private readonly int _processId;
    private readonly long _ticksPerClockTick;
    private readonly Dictionary<int, (int Parent, long CpuClockTicks, long StartTime)> _processes = [];

    public LinuxProcessTreeReader()
        : this(ListProcessIds, File.ReadAllText, Environment.ProcessId, ReadClockTicksPerSecond())
    {
    }

    internal LinuxProcessTreeReader(Func<IEnumerable<int>> listProcessIds, Func<string, string?> readFile, int processId, int clockTicksPerSecond)
    {
        _listProcessIds = listProcessIds;
        _readFile = readFile;
        _processId = processId;
        _ticksPerClockTick = TimeSpan.TicksPerSecond / Math.Max(1, clockTicksPerSecond);
    }

    public bool TryRead(Dictionary<int, ProcessCpuTime> processes)
    {
        _processes.Clear();

        foreach (var processId in _listProcessIds())
        {
            // A process that exits between the listing and the read is simply left out.
            if (TryParseStat(Read($"/proc/{processId.ToString(CultureInfo.InvariantCulture)}/stat"), out var parent, out var cpuClockTicks, out var startTime))
            {
                _processes[processId] = (parent, cpuClockTicks, startTime);
            }
        }

        if (!_processes.ContainsKey(_processId))
        {
            return false;
        }

        foreach (var (processId, process) in _processes)
        {
            if (processId != _processId && DescendsFromThisProcess(process.Parent))
            {
                processes[processId] = new ProcessCpuTime(process.StartTime, process.CpuClockTicks * _ticksPerClockTick);
            }
        }

        return true;
    }

    private bool DescendsFromThisProcess(int parent)
    {
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            if (parent == _processId)
            {
                return true;
            }

            if (!_processes.TryGetValue(parent, out var process))
            {
                return false;
            }

            parent = process.Parent;
        }

        return false;
    }

    /// <summary>
    /// Reads the parent process ID (field 4), the user and system CPU time (fields 14 and 15)
    /// and the start time (field 22) from the text of <c>/proc/[pid]/stat</c>.
    /// </summary>
    internal static bool TryParseStat(string? stat, out int parent, out long cpuClockTicks, out long startTime)
    {
        parent = 0;
        cpuClockTicks = 0;
        startTime = 0;

        if (stat is null)
        {
            return false;
        }

        // Field 2 is the program name in parentheses, and the name may itself contain
        // spaces and parentheses. The fields after it start behind the last ')'.
        var nameEnd = stat.LastIndexOf(')');
        if (nameEnd < 0)
        {
            return false;
        }

        var fields = stat.AsSpan(nameEnd + 1);
        long userTime = 0;
        long systemTime = 0;

        // The first field after the name is field 3.
        var field = 2;

        foreach (var range in fields.Split(' '))
        {
            var value = fields[range];
            if (value.IsEmpty)
            {
                continue;
            }

            field++;

            if (field == 4 && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parent))
            {
                return false;
            }

            if (field == 14 && !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out userTime))
            {
                return false;
            }

            if (field == 15 && !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out systemTime))
            {
                return false;
            }

            if (field == 22)
            {
                cpuClockTicks = userTime + systemTime;
                return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out startTime);
            }
        }

        return false;
    }

    private string? Read(string path)
    {
        try
        {
            return _readFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<int> ListProcessIds()
    {
        IEnumerable<string> directories;

        try
        {
            directories = Directory.EnumerateDirectories("/proc");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var directory in directories)
        {
            if (int.TryParse(directory.AsSpan("/proc/".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var processId))
            {
                yield return processId;
            }
        }
    }

    private static int ReadClockTicksPerSecond()
    {
        try
        {
            var ticks = sysconf(ClockTicksPerSecondName);
            return ticks > 0 ? (int) ticks : DefaultClockTicksPerSecond;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return DefaultClockTicksPerSecond;
        }
    }

    [DllImport("libc")]
    private static extern nint sysconf(int name);
}
#endif
