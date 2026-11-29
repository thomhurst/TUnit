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
/// the last sample it was seen in and its exit is not counted either, nor is the time of a
/// process that one sample missed. All of these make the figure too low, never too high.
/// </remarks>
internal sealed class ProcessTreeCpuSampler
{
    private readonly IProcessTreeReader _reader;
    private Dictionary<int, ProcessCpuTime> _previous = [];
    private Dictionary<int, ProcessCpuTime> _current = [];

    // The latest start time among the processes seen up to the previous sample. A process
    // that started later is new. One that did not was there before and was missed.
    private long _latestStartTime = long.MinValue;
    private long _previousTimestamp;
    private bool _hasPrevious;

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

    /// <summary>
    /// Whether the reader cannot work on this machine, so no sample will ever give a reading.
    /// </summary>
    public bool Unavailable { get; private set; }

    public double? Sample() => Sample(Stopwatch.GetTimestamp());

    /// <summary>
    /// How many processors' worth of CPU time the descendants used since the previous call, or
    /// <c>null</c> when this is the first call, the first after <see cref="Reset"/>, or the
    /// tree could not be read.
    /// </summary>
    internal double? Sample(long timestamp)
    {
        if (Unavailable)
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
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            // Fails the same way every time. The caller then judges the process by its own
            // CPU time alone.
            Unavailable = true;
            Reset();
            return null;
        }
        catch (Exception)
        {
            // Anything else may pass, so the next sample starts a new measurement.
            Reset();
            return null;
        }

        long ticks = 0;
        var latestStartTime = _latestStartTime;

        foreach (var (processId, time) in _current)
        {
            if (_previous.TryGetValue(processId, out var before) && before.StartTime == time.StartTime)
            {
                ticks += Math.Max(0, time.CpuTicks - before.CpuTicks);
            }
            else if (time.StartTime > _latestStartTime)
            {
                // Started since the previous sample, so all of its time falls in this one.
                // That includes a new process that was given an ID seen before.
                ticks += time.CpuTicks;
            }

            // Otherwise the process is older than the previous sample, which missed it: its
            // file, or its parent's, could not be read at that moment. How much of its time
            // falls in this sample is not known, so none is counted and the next sample
            // measures from here. Counting all of it would charge minutes of CPU time to one sample.

            latestStartTime = Math.Max(latestStartTime, time.StartTime);
        }

        _latestStartTime = latestStartTime;

        var elapsed = Stopwatch.GetElapsedTime(_previousTimestamp, timestamp);
        var hadPrevious = _hasPrevious;

        (_previous, _current) = (_current, _previous);
        _previousTimestamp = timestamp;
        _hasPrevious = true;

        // Without a previous sample there is nothing to measure from.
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
        _previous.Clear();
    }
}

/// <summary>
/// Keeps the latest reading of the CPU time this process's descendants use, reading the
/// process tree only while asked to and only every few samples.
/// </summary>
internal sealed class ChildProcessLoadTracker
{
    private readonly ProcessTreeCpuSampler? _sampler;
    private readonly int _samplesPerRead;
    private int _samplesSinceRead;
    private double _cores;

    public ChildProcessLoadTracker(ProcessTreeCpuSampler? sampler, int samplesPerRead)
    {
        _sampler = sampler;
        _samplesPerRead = samplesPerRead;
        _samplesSinceRead = samplesPerRead;
    }

    /// <summary>
    /// Whether the process tree cannot be read on this machine.
    /// </summary>
    public bool Unavailable => _sampler?.Unavailable ?? true;

    /// <summary>
    /// Returns how many processors' worth of CPU time the descendants use, as of the latest
    /// read. Call it once per sample.
    /// </summary>
    /// <param name="timestamp">The time of this sample, from <see cref="Stopwatch.GetTimestamp"/>.</param>
    /// <param name="wanted">Whether the figure can change a decision now. While it cannot, the tree is not read and the figure is 0.</param>
    public double Update(long timestamp, bool wanted)
    {
        if (!wanted)
        {
            _sampler?.Reset();
            _cores = 0;

            // So that the first sample that wants the figure reads at once.
            _samplesSinceRead = _samplesPerRead;
            return 0;
        }

        if (++_samplesSinceRead >= _samplesPerRead)
        {
            _samplesSinceRead = 0;

            // No reading on the first read, which only sets what the next is measured from,
            // or when the tree could not be read. An earlier reading is not kept then:
            // children that have since stopped would go on counting.
            _cores = _sampler?.Sample(timestamp) ?? 0;
        }

        return _cores;
    }
}
#endif
