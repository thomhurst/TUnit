#if NET
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Finds this process's descendants from the parent process ID in a snapshot of all processes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsProcessTreeReader : IProcessTreeReader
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

    // No process tree is this deep. The bound ends the walk if a reused process ID closes a loop.
    private const int MaxDepth = 64;

    private readonly int _processId = Environment.ProcessId;
    private readonly byte[] _entry = new byte[EntrySize];
    private readonly Dictionary<int, int> _parents = [];

    // Whether each process descends from this one, with its creation time: 0 when it does not.
    private readonly Dictionary<int, long> _created = [];

    public bool TryRead(Dictionary<int, ProcessCpuTime> processes)
    {
        if (!TryReadParents() || !GetProcessTimes(GetCurrentProcess(), out var created, out _, out _, out _))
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

    private bool TryReadParents()
    {
        _parents.Clear();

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
                _parents[processId] = BinaryPrimitives.ReadInt32LittleEndian(_entry.AsSpan(ParentProcessIdOffset));
            }
            while (Process32NextW(snapshot, _entry));

            return true;
        }
        finally
        {
            CloseHandle(snapshot);
        }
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

        // Fails for a process that has just exited, or one this user may not query.
        var handle = OpenProcess(QueryLimitedInformation, false, (uint) processId);
        if (handle == IntPtr.Zero)
        {
            return 0;
        }

        try
        {
            // Windows keeps the parent's ID after the parent has exited, and gives that ID to
            // a new process later. A real child was created after its parent.
            if (!GetProcessTimes(handle, out var created, out _, out var kernelTime, out var userTime) || created < parentCreated)
            {
                return 0;
            }

            // FILETIME is in 100 ns units, like TimeSpan ticks.
            processes[processId] = new ProcessCpuTime(created, kernelTime + userTime);
            _created[processId] = created;
            return created;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = false)]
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
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernelTime, out long userTime);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
#endif
