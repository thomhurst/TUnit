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

    private readonly Func<Dictionary<int, int>, bool> _readParents;
    private readonly ReadProcessTimes _readTimes;
    private readonly Func<long> _getTime;
    private readonly Func<long?>? _readJobDescendantCpuTicks;
    private readonly int _processId;
    private readonly Dictionary<int, int> _parents = [];

    // The creation time of each process visited that descends from this one, and 0 for each that does not.
    private readonly Dictionary<int, long> _created = [];

    // The processes between the one being placed and its nearest ancestor already placed.
    private readonly List<int> _path = [];

    [SupportedOSPlatform("windows")]
    public WindowsProcessTreeReader() : this(new Native())
    {
    }

    [SupportedOSPlatform("windows")]
    private WindowsProcessTreeReader(Native native)
        : this(native.TryReadParents, Native.TryReadTimes, static () => DateTime.UtcNow.ToFileTimeUtc(), Environment.ProcessId, native.TryReadJobDescendantCpuTicks)
    {
    }

    /// <param name="readParents">Fills a dictionary with the parent process ID of every process, by process ID.</param>
    /// <param name="readTimes">Reads one process's creation and CPU time.</param>
    /// <param name="getTime">The current time on the clock of the creation times.</param>
    /// <param name="processId">This process.</param>
    /// <param name="readJobDescendantCpuTicks">Optional OS Job Object reader for aggregate live + exited descendant CPU ticks.</param>
    internal WindowsProcessTreeReader(
        Func<Dictionary<int, int>, bool> readParents,
        ReadProcessTimes readTimes,
        Func<long> getTime,
        int processId,
        Func<long?>? readJobDescendantCpuTicks = null)
    {
        _readParents = readParents;
        _readTimes = readTimes;
        _getTime = getTime;
        _processId = processId;
        _readJobDescendantCpuTicks = readJobDescendantCpuTicks;
    }

    public long? TryReadTotalDescendantCpuTicks() => _readJobDescendantCpuTicks?.Invoke();

    /// <summary>
    /// Eagerly attaches this process to an anonymous Windows Job Object before any test or
    /// fixture spawns child processes, so early workers are always included in job accounting.
    /// Safe to call multiple times; no-op if nested job assignment is disallowed.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void EnsureJobAttached() => Native.EnsureSharedJobAttached();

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
            Place(processId, processes);
        }

        return true;
    }

    /// <summary>
    /// Works out whether <paramref name="processId"/> descends from this process, and adds
    /// it and each of its ancestors below this process that do.
    /// </summary>
    private void Place(int processId, Dictionary<int, ProcessCpuTime> processes)
    {
        _path.Clear();
        long parentCreated;

        // Up through the parents, to the nearest process whose answer is known. A loop, not
        // recursion, so a long chain costs no stack.
        while (!_created.TryGetValue(processId, out parentCreated))
        {
            // Recorded as no descendant until shown otherwise. A chain that comes back to a
            // process on this path (reused process IDs can close such a loop) ends at this
            // record, and everything on the path then stays out.
            _created[processId] = 0;

            if (processId == 0 || !_parents.TryGetValue(processId, out var parent) || parent == processId)
            {
                break;
            }

            _path.Add(processId);
            processId = parent;
        }

        // Back down. Each process is a descendant when its parent is one and it was created
        // after that parent: Windows keeps the parent's ID after the parent has exited, and
        // gives that ID to a new process later.
        for (var index = _path.Count - 1; index >= 0 && parentCreated != 0; index--)
        {
            // Fails for a process that has exited, or one this user may not query.
            if (!_readTimes(_path[index], out var created, out var cpuTicks) || created <= 0 || created < parentCreated)
            {
                break;
            }

            processes[_path[index]] = new ProcessCpuTime(created, cpuTicks);
            _created[_path[index]] = created;
            parentCreated = created;
        }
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
        private static readonly Lock SharedJobLock = new();
        private static IntPtr _sharedJobHandle;
        private static bool _sharedJobInitialized;

        // Attaches this process once to an anonymous Job Object (without KILL_ON_JOB_CLOSE)
        // so Windows tracks live AND short-lived exited descendant CPU time in one kernel call.
        // Calling EnsureSharedJobAttached() before tests start guarantees early child processes
        // inherit the job; falls back to null if nested job assignment is disallowed.
        public static void EnsureSharedJobAttached()
        {
            if (_sharedJobInitialized)
            {
                return;
            }

            lock (SharedJobLock)
            {
                if (_sharedJobInitialized)
                {
                    return;
                }

                _sharedJobInitialized = true;
                var job = CreateJobObjectW(IntPtr.Zero, null);
                if (job != IntPtr.Zero)
                {
                    if (AssignProcessToJobObject(job, GetCurrentProcess()))
                    {
                        _sharedJobHandle = job;
                    }
                    else
                    {
                        CloseHandle(job);
                    }
                }
            }
        }

        public long? TryReadJobDescendantCpuTicks()
        {
            if (!_sharedJobInitialized)
            {
                EnsureSharedJobAttached();
            }

            var jobHandle = _sharedJobHandle;
            if (jobHandle == IntPtr.Zero)
            {
                return null;
            }

            if (!QueryInformationJobObject(jobHandle, JobObjectBasicAccountingInformation, out var accounting, (uint) Marshal.SizeOf<JobObjectBasicAccounting>(), out _))
            {
                return null;
            }

            if (!GetProcessTimes(GetCurrentProcess(), out _, out _, out var selfKernel, out var selfUser))
            {
                return null;
            }

            var jobTotal = accounting.TotalUserTime + accounting.TotalKernelTime;
            var selfTotal = selfKernel + selfUser;
            return Math.Max(0, jobTotal - selfTotal);
        }

        private const int JobObjectBasicAccountingInformation = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicAccounting
        {
            public long TotalUserTime;
            public long TotalKernelTime;
            public long ThisPeriodTotalUserTime;
            public long ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount;
            public uint TotalProcesses;
            public uint ActiveProcesses;
            public uint TotalTerminatedProcesses;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObjectW(IntPtr jobAttributes, string? name);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(
            IntPtr job,
            int infoClass,
            out JobObjectBasicAccounting info,
            uint infoLength,
            out uint returnLength);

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

                // A process that has exited stays in the snapshot, with its times readable,
                // for as long as anything holds a handle to it: its parent, antivirus, a
                // debugger. It uses no CPU any more, and counted as running it would keep an
                // exited child among this process's children (#7909). Asked through its exit
                // code: the exit time GetProcessTimes returns is undefined while the process
                // runs, and a live child skipped by mistake would have its CPU time left out.
                // A process that cannot be asked counts as running, as it did before.
                if (GetExitCodeProcess(handle, out var exitCode) && exitCode != StillActive)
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

        // What GetExitCodeProcess reports for a process that has not exited.
        private const uint StillActive = 259;

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
#endif
