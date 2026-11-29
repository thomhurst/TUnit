#if NET
using System.Diagnostics;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// One process's CPU time so far.
/// </summary>
/// <param name="StartTime">When the process started, in a unit of the reader's choosing. With the process ID it identifies the process.</param>
/// <param name="CpuTicks">The CPU time the process has used since it started, in 100 ns ticks.</param>
internal readonly record struct ProcessCpuTime(long StartTime, long CpuTicks);

/// <summary>
/// Reads the CPU time of the processes that descend from this one: the browsers, tools and
/// other programs the tests start, and whatever those start in turn.
/// </summary>
internal interface IProcessTreeReader
{
    /// <summary>
    /// Adds every live descendant to <paramref name="processes"/> by its process ID.
    /// </summary>
    bool TryRead(Dictionary<int, ProcessCpuTime> processes);
}

/// <summary>
/// Turns the cumulative CPU times of an <see cref="IProcessTreeReader"/> into how many
/// processors' worth of CPU time this process's descendants used since the previous sample.
/// </summary>
/// <remarks>
/// A descendant is found through its parent, so two kinds of work are not counted: a process
/// whose parent has exited, which the operating system hands to another parent, and a
/// container, which is a child of the container runtime. The CPU time a descendant uses between
/// the last sample it was seen in and its exit is not counted either. All three make the figure
/// too low, never too high.
/// </remarks>
internal sealed class ProcessTreeCpuSampler
{
    // A read can miss a live process: its file, or its parent's, could not be read at that
    // moment. It is remembered for this many samples, so that when it shows up again only the
    // time it used in between counts, not all the time since it started.
    internal const int SamplesBeforeForgetting = 8;

    private readonly IProcessTreeReader _reader;
    private readonly Dictionary<int, ProcessCpuTime> _current = [];
    private readonly Dictionary<int, (ProcessCpuTime Time, int LastSeen)> _known = [];
    private readonly List<int> _forgotten = [];
    private int _sample;
    private long _previousTimestamp;
    private bool _hasPrevious;
    private bool _failed;

    public ProcessTreeCpuSampler(IProcessTreeReader reader)
    {
        _reader = reader;
    }

    /// <summary>
    /// Returns a sampler for this operating system, or <c>null</c> when it has no reader.
    /// </summary>
    public static ProcessTreeCpuSampler? Create()
        => CreateReader() is { } reader ? new ProcessTreeCpuSampler(reader) : null;

    internal static IProcessTreeReader? CreateReader()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxProcessTreeReader();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsProcessTreeReader();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacProcessTreeReader();
        }

        return null;
    }

    public double? Sample() => Sample(Stopwatch.GetTimestamp());

    /// <summary>
    /// How many processors' worth of CPU time the descendants used since the previous call, or
    /// <c>null</c> when this is the first call, the first after <see cref="Reset"/>, or the
    /// tree could not be read.
    /// </summary>
    internal double? Sample(long timestamp)
    {
        if (_failed)
        {
            return null;
        }

        _current.Clear();

        try
        {
            if (!_reader.TryRead(_current))
            {
                Reset();
                return null;
            }
        }
        catch (Exception)
        {
            // A missing library or entry point fails the same way every time. The caller
            // then judges the process by its own CPU time alone.
            _failed = true;
            return null;
        }

        _sample++;
        long ticks = 0;

        foreach (var (processId, time) in _current)
        {
            // A process not seen before started since the previous sample, so all of its time
            // counts. One with another start time is a new process with a reused ID.
            ticks += _known.TryGetValue(processId, out var known) && known.Time.StartTime == time.StartTime
                ? Math.Max(0, time.CpuTicks - known.Time.CpuTicks)
                : time.CpuTicks;

            _known[processId] = (time, _sample);
        }

        foreach (var (processId, known) in _known)
        {
            if (_sample - known.LastSeen >= SamplesBeforeForgetting)
            {
                _forgotten.Add(processId);
            }
        }

        foreach (var processId in _forgotten)
        {
            _known.Remove(processId);
        }

        _forgotten.Clear();

        var elapsed = Stopwatch.GetElapsedTime(_previousTimestamp, timestamp);
        var hadPrevious = _hasPrevious;

        _previousTimestamp = timestamp;
        _hasPrevious = true;

        // Without a previous sample every process counted as new, which says nothing about now.
        return hadPrevious && elapsed > TimeSpan.Zero
            ? TimeSpan.FromTicks(ticks) / elapsed
            : null;
    }

    /// <summary>
    /// Forgets the previous sample, so the next one starts a new measurement. Call it when
    /// samples stop being taken regularly.
    /// </summary>
    public void Reset()
    {
        _hasPrevious = false;
        _known.Clear();
    }
}
#endif
