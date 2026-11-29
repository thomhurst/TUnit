#if NET
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Finds this process's descendants from the parent process ID in a snapshot of all processes.
/// </summary>
internal sealed class WindowsProcessTreeReader : IProcessTreeReader
{
    /// <summary>
    /// Reads when a process was created and the CPU time it has used, both in 100 ns units.
    /// Returns <c>false</c> for a process that has exited or that this user may not query.
    /// </summary>
    internal delegate bool ReadProcessTimes(int processId, out long created, out long cpuTicks);

    // No process tree is this deep. The bound ends the walk if a reused process ID closes a loop.
    private const int MaxDepth = 64;

    private readonly Func<Dictionary<int, int>, bool> _readParents;
    private readonly ReadProcessTimes _readTimes;
    private readonly Func<long> _getTime;
    private readonly int _processId;
    private readonly Dictionary<int, int> _parents = [];

    // The creation time of each process visited that descends from this one, and 0 for each that does not.
    private readonly Dictionary<int, long> _created = [];

    [SupportedOSPlatform("windows")]
    public WindowsProcessTreeReader() : this(new Native())
    {
    }

    [SupportedOSPlatform("windows")]
    private WindowsProcessTreeReader(Native native)
        : this(native.TryReadParents, Native.TryReadTimes, static () => DateTime.UtcNow.ToFileTimeUtc(), Environment.ProcessId)
    {
    }

    /// <param name="readParents">Fills a dictionary with the parent process ID of every process, by process ID.</param>
    /// <param name="readTimes">Reads one process's creation and CPU time.</param>
    /// <param name="getTime">The current time on the clock of the creation times.</param>
    /// <param name="processId">This process.</param>
    internal WindowsProcessTreeReader(Func<Dictionary<int, int>, bool> readParents, ReadProcessTimes readTimes, Func<long> getTime, int processId)
    {
        _readParents = readParents;
        _readTimes = readTimes;
        _getTime = getTime;
        _processId = processId;
    }

    public bool TryRead(Dictionary<int, ProcessCpuTime> processes, out long now)
    {
        _parents.Clear();

        // Before the snapshot, so that a process which starts during the walk counts as new.
        now = _getTime();

        if (!_readParents(_parents) || !_readTimes(_processId, out var created, out _))
        {
            return false;
        }

        _created.Clear();
        _created[_processId] = created;

        foreach (var processId in _parents.Keys)
        {
            Visit(processId, processes, depth: 0);
        }

        return true;
    }

    /// <summary>
    /// Returns the creation time of <paramref name="processId"/> when it descends from this
    /// process, or 0. Adds the CPU time of each descendant it finds on the way.
    /// </summary>
    private long Visit(int processId, Dictionary<int, ProcessCpuTime> processes, int depth)
    {
        if (_created.TryGetValue(processId, out var known))
        {
            return known;
        }

        // Set before the parent is visited, so a loop of reused process IDs ends here.
        _created[processId] = 0;

        if (depth >= MaxDepth || processId == 0 || !_parents.TryGetValue(processId, out var parent) || parent == processId)
        {
            return 0;
        }

        var parentCreated = Visit(parent, processes, depth + 1);
        if (parentCreated == 0)
        {
            return 0;
        }

        // Windows keeps the parent's ID after the parent has exited, and gives that ID to a
        // new process later. A real child was created after its parent.
        if (!_readTimes(processId, out var created, out var cpuTicks) || created <= 0 || created < parentCreated)
        {
            return 0;
        }

        processes[processId] = new ProcessCpuTime(created, cpuTicks);
        _created[processId] = created;
        return created;
    }

    [SupportedOSPlatform("windows")]
    private sealed class Native
    {
        private const uint SnapshotProcesses = 0x2;
        private const uint QueryLimitedInformation = 0x1000;
        private static readonly IntPtr InvalidHandle = new(-1);

        // PROCESSENTRY32W: dwSize, cntUsage, th32ProcessID, th32DefaultHeapID (a pointer, so
        // aligned to 8 bytes in a 64-bit process), th32ModuleID, cntThreads,
        // th32ParentProcessID, pcPriClassBase, dwFlags, then the 260-character file name.
        private static readonly int EntrySize = IntPtr.Size == 8 ? 568 : 556;
        private static readonly int ParentProcessIdOffset = IntPtr.Size == 8 ? 32 : 24;
        private const int ProcessIdOffset = 8;

        private readonly byte[] _entry = new byte[EntrySize];

        public bool TryReadParents(Dictionary<int, int> parents)
        {
            var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
            if (snapshot == InvalidHandle)
            {
                return false;
            }

            try
            {
                BinaryPrimitives.WriteInt32LittleEndian(_entry, EntrySize);

                if (!Process32FirstW(snapshot, _entry))
                {
                    return false;
                }

                do
                {
                    var processId = BinaryPrimitives.ReadInt32LittleEndian(_entry.AsSpan(ProcessIdOffset));
                    parents[processId] = BinaryPrimitives.ReadInt32LittleEndian(_entry.AsSpan(ParentProcessIdOffset));
                }
                while (Process32NextW(snapshot, _entry));

                return true;
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        public static bool TryReadTimes(int processId, out long created, out long cpuTicks)
        {
            created = 0;
            cpuTicks = 0;

            var handle = OpenProcess(QueryLimitedInformation, false, (uint) processId);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                // FILETIME is in 100 ns units, like TimeSpan ticks.
                if (!GetProcessTimes(handle, out created, out _, out var kernelTime, out var userTime))
                {
                    return false;
                }

                cpuTicks = kernelTime + userTime;
                return true;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32FirstW(IntPtr snapshot, [In, Out] byte[] entry);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32NextW(IntPtr snapshot, [In, Out] byte[] entry);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernelTime, out long userTime);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
#endif
