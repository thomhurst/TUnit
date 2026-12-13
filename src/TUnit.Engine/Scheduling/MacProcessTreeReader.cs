#if NET
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Finds this process's descendants by asking the kernel for the children of each process in
/// turn, starting from this one.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacProcessTreeReader : IProcessTreeReader
{
    private const string SystemLibrary = "/usr/lib/libSystem.dylib";

    // proc_listpids: the processes whose parent is the given one.
    private const uint ParentProcessOnly = 6;

    // RUSAGE_INFO_V0: a 16-byte UUID, then 64-bit counters. User and system time are the
    // first two, so they are elements 2 and 3 of a ulong buffer.
    private const int RusageInfoV0 = 0;
    private const int RusageInfoV0Length = 12;
    private const int UserTimeIndex = 2;
    private const int SystemTimeIndex = 3;
    private const int StartTimeIndex = 10;

    private const int MaxChildren = 1 << 16;

    // The unit of the kernel's CPU times: nanoseconds on Intel, 125/3 nanoseconds on Apple silicon.
    private static readonly double TicksPerTimeUnit = ReadTicksPerTimeUnit();

    private readonly int _processId = Environment.ProcessId;
    private readonly ulong[] _usage = new ulong[RusageInfoV0Length];
    private readonly Queue<(int Pid, int RootChildPid)> _parents = new();
    private int[] _children = new int[64];
    private long? _lastReapedChildrenTicks;

    public bool TryRead(Dictionary<int, ProcessCpuTime> processes, out long now)
    {
        // Read reaped-children CPU BEFORE walking the live process tree so any child that exits
        // and is reaped during/after the walk cannot already be included in _lastReapedChildrenTicks
        // while still present in processes (which would double-count it and its exited grandchildren).
        _lastReapedChildrenTicks = ReadReapedChildrenCpuTicks();

        // The clock of ri_proc_start_abstime. Before the processes, so that one which starts
        // during the walk counts as new.
        now = (long) mach_absolute_time();

        _parents.Clear();
        _parents.Enqueue((_processId, 0));

        while (_parents.TryDequeue(out var entry))
        {
            var (parent, rootChildPid) = entry;
            var count = ListChildren(parent);

            for (var index = 0; index < count; index++)
            {
                var child = _children[index];

                // Already seen means a reused process ID has closed a loop.
                if (child <= 0 || child == _processId || processes.ContainsKey(child))
                {
                    continue;
                }

                // Fails for a process that has just exited.
                if (proc_pid_rusage(child, RusageInfoV0, _usage) != 0)
                {
                    continue;
                }

                var childRoot = parent == _processId ? child : rootChildPid;
                processes[child] = new ProcessCpuTime(
                    (long) _usage[StartTimeIndex],
                    (long) ((_usage[UserTimeIndex] + _usage[SystemTimeIndex]) * TicksPerTimeUnit),
                    childRoot);
                _parents.Enqueue((child, childRoot));
            }
        }

        return true;
    }

    private int ListChildren(int parent)
    {
        while (true)
        {
            // Returns the number of bytes written, and fills the buffer when there are more.
            var bytes = proc_listpids(ParentProcessOnly, (uint) parent, _children, _children.Length * sizeof(int));
            if (bytes <= 0)
            {
                return 0;
            }

            var count = bytes / sizeof(int);
            if (count < _children.Length || _children.Length >= MaxChildren)
            {
                return count;
            }

            _children = new int[_children.Length * 2];
        }
    }

    private static double ReadTicksPerTimeUnit()
    {
        var nanosecondsPerUnit = mach_timebase_info(out var timebase) == 0 && timebase.Denominator != 0
            ? (double) timebase.Numerator / timebase.Denominator
            : 1;

        return nanosecondsPerUnit / TimeSpan.NanosecondsPerTick;
    }

    private const int RusageChildren = -1;

    public long? TryReadReapedChildrenCpuTicks() => _lastReapedChildrenTicks;

    private static long? ReadReapedChildrenCpuTicks()
    {
        if (getrusage(RusageChildren, out var usage) != 0)
        {
            return null;
        }

        var userTicks = usage.UserSeconds * TimeSpan.TicksPerSecond + usage.UserMicroseconds * 10L;
        var sysTicks = usage.SystemSeconds * TimeSpan.TicksPerSecond + usage.SystemMicroseconds * 10L;
        return Math.Max(0, userTicks + sysTicks);
    }

    [DllImport(SystemLibrary)]
    private static extern int proc_listpids(uint type, uint typeInfo, [Out] int[] buffer, int bufferSize);

    [DllImport(SystemLibrary)]
    private static extern int proc_pid_rusage(int processId, int flavor, [Out] ulong[] buffer);

    [DllImport(SystemLibrary)]
    private static extern int mach_timebase_info(out Timebase info);

    [DllImport(SystemLibrary)]
    private static extern ulong mach_absolute_time();

    [DllImport(SystemLibrary)]
    private static extern int getrusage(int who, out Rusage usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct Timebase
    {
        public uint Numerator;
        public uint Denominator;
    }

    // macOS struct rusage (64-bit): starts with two struct timeval (long tv_sec + int tv_usec + 4 bytes padding),
    // followed by 14 long counters (total 144 bytes).
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Rusage
    {
        [FieldOffset(0)] public long UserSeconds;
        [FieldOffset(8)] public int UserMicroseconds;
        [FieldOffset(16)] public long SystemSeconds;
        [FieldOffset(24)] public int SystemMicroseconds;
    }
}
#endif
