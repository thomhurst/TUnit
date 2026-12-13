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

    // The fields read end well within this: a line is a few hundred bytes.
    private const int StatBufferLength = 1024;

    /// <summary>
    /// Reads the start of a file into <paramref name="buffer"/> and returns how many bytes it
    /// read, or -1 when the file could not be read.
    /// </summary>
    internal delegate int ReadFile(string path, Span<byte> buffer);

    private readonly Func<IEnumerable<int>> _listProcessIds;
    private readonly ReadFile _readFile;

    // One buffer for every file of every walk: a walk reads one file for each process on
    // the machine, at a time when the machine is short of CPU.
    private readonly byte[] _stat = new byte[StatBufferLength];
    private readonly int _processId;
    private readonly long _ticksPerClockTick;
    private readonly int _clockTicksPerSecond;
    private readonly Dictionary<int, (int Parent, long CpuClockTicks, long StartTime)> _processes = [];

    public LinuxProcessTreeReader()
        : this(ListProcessIds, ReadStart, Environment.ProcessId, ReadClockTicksPerSecond())
    {
    }

    internal LinuxProcessTreeReader(Func<IEnumerable<int>> listProcessIds, ReadFile readFile, int processId, int clockTicksPerSecond)
    {
        _listProcessIds = listProcessIds;
        _readFile = readFile;
        _processId = processId;
        _clockTicksPerSecond = Math.Max(1, clockTicksPerSecond);
        _ticksPerClockTick = TimeSpan.TicksPerSecond / _clockTicksPerSecond;
    }

    private long? _lastSelfReapedClockTicks;

    public bool TryRead(Dictionary<int, ProcessCpuTime> processes, out long now)
    {
        _processes.Clear();
        _lastSelfReapedClockTicks = null;

        // Capture our own reaped-children counter BEFORE walking descendant /proc/[pid]/stat files
        // so a child that exits and is reaped during the walk cannot appear in both the reaped
        // total and the live snapshot.
        var selfLength = _readFile(string.Create(CultureInfo.InvariantCulture, $"/proc/{_processId}/stat"), _stat);
        if (selfLength > 0 && TryParseStat(_stat.AsSpan(0, selfLength), out _, out _, out var selfReapedClockTicks, out _))
        {
            _lastSelfReapedClockTicks = selfReapedClockTicks;
        }

        // Before the processes, so that one which starts during the walk counts as new.
        now = ReadUptimeClockTicks();

        foreach (var processId in _listProcessIds())
        {
            // A process that exits between the listing and the read is simply left out.
            var length = _readFile(string.Create(CultureInfo.InvariantCulture, $"/proc/{processId}/stat"), _stat);

            if (length > 0 && TryParseStat(_stat.AsSpan(0, length), out var parent, out var cpuClockTicks, out _, out var startTime))
            {
                _processes[processId] = (parent, cpuClockTicks, startTime);

                // No process starts in the future. If the two clocks disagree, the later one
                // is used, which errs toward counting too little.
                now = Math.Max(now, startTime);
            }
        }

        if (!_processes.ContainsKey(_processId))
        {
            return false;
        }

        foreach (var (processId, process) in _processes)
        {
            if (processId != _processId && TryGetRootChildPid(processId, process.Parent, out var rootChildPid))
            {
                processes[processId] = new ProcessCpuTime(process.StartTime, process.CpuClockTicks * _ticksPerClockTick, rootChildPid);
            }
        }

        return true;
    }

    public long? TryReadReapedChildrenCpuTicks()
        => _lastSelfReapedClockTicks is { } clockTicks ? clockTicks * _ticksPerClockTick : null;

    // /proc/uptime starts with the seconds since boot, to a hundredth: "12345.67 ...". Start
    // times in /proc/[pid]/stat are clock ticks on the same clock.
    private long ReadUptimeClockTicks()
    {
        var length = _readFile("/proc/uptime", _stat);
        if (length <= 0)
        {
            return 0;
        }

        var text = _stat.AsSpan(0, length);
        var end = text.IndexOfAny((byte) ' ', (byte) '\n');

        return double.TryParse(end < 0 ? text : text[..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
            ? (long) (seconds * _clockTicksPerSecond)
            : 0;
    }

    private bool TryGetRootChildPid(int processId, int parent, out int rootChildPid)
    {
        var current = processId;

        // A chain of parents is no longer than the number of processes, unless a reused
        // process ID has closed a loop, which this bound ends.
        for (var depth = 0; depth <= _processes.Count; depth++)
        {
            if (parent == _processId)
            {
                rootChildPid = current;
                return true;
            }

            if (!_processes.TryGetValue(parent, out var process))
            {
                rootChildPid = 0;
                return false;
            }

            current = parent;
            parent = process.Parent;
        }

        rootChildPid = 0;
        return false;
    }

    /// <summary>
    /// Reads the parent process ID (field 4), the user and system CPU time (fields 14 and 15),
    /// the reaped children user and system CPU time (fields 16 and 17), and the start time (field 22)
    /// from the text of <c>/proc/[pid]/stat</c>.
    /// </summary>
    internal static bool TryParseStat(ReadOnlySpan<byte> stat, out int parent, out long cpuClockTicks, out long startTime)
        => TryParseStat(stat, out parent, out cpuClockTicks, out _, out startTime);

    internal static bool TryParseStat(ReadOnlySpan<byte> stat, out int parent, out long cpuClockTicks, out long reapedChildrenClockTicks, out long startTime)
    {
        parent = 0;
        cpuClockTicks = 0;
        reapedChildrenClockTicks = 0;
        startTime = 0;

        // Field 2 is the program name in parentheses, and the name may itself contain
        // spaces and parentheses. The fields after it start behind the last ')'.
        var nameEnd = stat.LastIndexOf((byte) ')');
        if (nameEnd < 0)
        {
            return false;
        }

        var fields = stat[(nameEnd + 1)..];
        long userTime = 0;
        long childUserTime = 0;

        // The first field after the name is field 3.
        var field = 2;

        while (!fields.IsEmpty)
        {
            var separator = fields.IndexOfAny((byte) ' ', (byte) '\n');
            var value = separator < 0 ? fields : fields[..separator];
            fields = separator < 0 ? [] : fields[(separator + 1)..];

            if (value.IsEmpty)
            {
                continue;
            }

            field++;

            if (field is not (4 or 14 or 15 or 16 or 17 or 22))
            {
                continue;
            }

            if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }

            switch (field)
            {
                case 4:
                    if (number is < int.MinValue or > int.MaxValue)
                    {
                        return false;
                    }

                    parent = (int) number;
                    break;
                case 14:
                    userTime = number;
                    break;
                case 15:
                    cpuClockTicks = userTime + number;
                    break;
                case 16:
                    childUserTime = number;
                    break;
                case 17:
                    reapedChildrenClockTicks = Math.Max(0, childUserTime + number);
                    break;
                default:
                    startTime = number;
                    return true;
            }
        }

        return false;
    }

    // No string for the content. A process that exited between the listing and the read
    // fails the open, which is rare enough to leave to the exception.
    private static int ReadStart(string path, Span<byte> buffer)
    {
        try
        {
            using var handle = File.OpenHandle(path);
            return RandomAccess.Read(handle, buffer, 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return -1;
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
