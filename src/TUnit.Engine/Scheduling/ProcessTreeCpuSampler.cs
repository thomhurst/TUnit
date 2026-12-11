#if NET
using System.Diagnostics;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// One process's CPU time so far.
/// </summary>
/// <param name="StartTime">When the process started, on a clock of the reader's choosing. With the process ID it identifies the process.</param>
/// <param name="CpuTicks">The CPU time the process has used since it started, in 100 ns ticks.</param>
/// <param name="RootChildPid">
/// The PID of this process's direct-child ancestor (the process whose parent is this test process,
/// or this process's own PID when it is a direct child), or <c>0</c> if unknown. Used to hold
/// exited grandchild CPU credits until their direct-child ancestor exits and rolls into this
/// process's reaped-children counter.
/// </param>
internal readonly record struct ProcessCpuTime(long StartTime, long CpuTicks, int RootChildPid = 0);

/// <summary>
/// Reads the CPU time of the processes that descend from this one: the browsers, tools and
/// other programs the tests start, and whatever those start in turn.
/// </summary>
internal interface IProcessTreeReader
{
    /// <summary>
    /// Adds every live descendant to <paramref name="processes"/> by its process ID.
    /// </summary>
    /// <param name="processes">Receives the descendants.</param>
    /// <param name="now">The time of the read, on the clock of <see cref="ProcessCpuTime.StartTime"/>.</param>
    bool TryRead(Dictionary<int, ProcessCpuTime> processes, out long now);

    /// <summary>
    /// Cumulative CPU time (in 100 ns ticks) of already-reaped child processes when the OS
    /// provides it (e.g., Linux /proc/self/stat cutime+cstime, macOS getrusage(RUSAGE_CHILDREN)),
    /// or <c>null</c> when unavailable.
    /// </summary>
    long? TryReadReapedChildrenCpuTicks() => null;

    /// <summary>
    /// Total cumulative descendant CPU time (live + exited, in 100 ns ticks) when the OS
    /// provides direct aggregate accounting (e.g., Windows Job Objects), or <c>null</c> to
    /// use <see cref="TryRead"/> + <see cref="TryReadReapedChildrenCpuTicks"/>.
    /// </summary>
    long? TryReadTotalDescendantCpuTicks() => null;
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

    // When the previous sample was read, on the reader's clock. A process that started later
    // is new. One that did not was there before, and that sample missed it.
    private long _previousRead;
    private long _previousTimestamp;
    private long? _previousReapedTicks;
    private long _unreapedAccountedTicks;
    // Exited grandchild CPU already counted live, held per live direct-child ancestor until
    // that direct child exits and can roll its subtree into this process's reaped counter.
    private readonly Dictionary<int, (long StartTime, long ExitedDescendantTicks)> _liveRootChildCredits = [];
    private long? _previousTotalDescendantTicks;
    private bool? _lastUsedAggregateSource;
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
        long now;

        try
        {
            // Fast path: OS-level aggregate descendant accounting (e.g., Windows Job Object)
            // captures both live and short-lived exited children in a single kernel call.
            if (_reader.TryReadTotalDescendantCpuTicks() is { } totalDescendantTicks)
            {
                if (_lastUsedAggregateSource == false)
                {
                    Reset();
                }

                var aggregateElapsed = Stopwatch.GetElapsedTime(_previousTimestamp, timestamp);
                var prevTotal = _previousTotalDescendantTicks;
                _previousTotalDescendantTicks = totalDescendantTicks;
                _previousTimestamp = timestamp;
                _lastUsedAggregateSource = true;
                _hasPrevious = true;

                if (prevTotal is { } beforeTotal && aggregateElapsed > TimeSpan.Zero)
                {
                    var deltaTicks = Math.Max(0, totalDescendantTicks - beforeTotal);
                    return TimeSpan.FromTicks(deltaTicks) / aggregateElapsed;
                }

                return null;
            }

            if (_lastUsedAggregateSource == true)
            {
                // Re-baseline when falling back from aggregate accounting to a tree walk so
                // neither source mixes timestamps or charges pre-existing child lifetime CPU.
                Reset();
            }

            if (!_reader.TryRead(_current, out now))
            {
                Reset();
                return null;
            }

            _lastUsedAggregateSource = false;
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

        foreach (var (processId, time) in _current)
        {
            if (_previous.TryGetValue(processId, out var before) && before.StartTime == time.StartTime)
            {
                ticks += Math.Max(0, time.CpuTicks - before.CpuTicks);
            }
            else if (time.StartTime > _previousRead)
            {
                // Started since the previous sample, so all of its time falls in this one.
                // That includes a new process that was given an ID seen before.
                ticks += time.CpuTicks;
            }

            // Otherwise the process is older than the previous sample, which missed it: its
            // file, or its parent's, could not be read at that moment. How much of its time
            // falls in this sample is not known, so none is counted and the next sample
            // measures from here. Counting all of it would charge minutes of CPU time to one sample.
        }

        // Retain previously counted live CPU of any descendant that exited in this sample
        // until it can be absorbed into this process's OS reaped-children counter.
        // Grandchildren whose direct-child ancestor is still alive are held on that root child
        // rather than in _unreapedAccountedTicks, so unrelated short-lived children that get
        // reaped in the meantime are never subtracted against a still-live subtree's credit.
        foreach (var (processId, before) in _previous)
        {
            if (!_current.TryGetValue(processId, out var after) || after.StartTime != before.StartTime)
            {
                var rootPid = before.RootChildPid;
                if (rootPid != 0
                    && rootPid != processId
                    && _current.TryGetValue(rootPid, out var liveRoot)
                    && (!_previous.TryGetValue(rootPid, out var prevRoot) || prevRoot.StartTime == liveRoot.StartTime))
                {
                    if (_liveRootChildCredits.TryGetValue(rootPid, out var existing) && existing.StartTime == liveRoot.StartTime)
                    {
                        _liveRootChildCredits[rootPid] = (liveRoot.StartTime, existing.ExitedDescendantTicks + before.CpuTicks);
                    }
                    else
                    {
                        _liveRootChildCredits[rootPid] = (liveRoot.StartTime, before.CpuTicks);
                    }
                }
                else
                {
                    _unreapedAccountedTicks += before.CpuTicks;

                    if (_liveRootChildCredits.Remove(processId, out var rootCredit) && rootCredit.StartTime == before.StartTime)
                    {
                        _unreapedAccountedTicks += rootCredit.ExitedDescendantTicks;
                    }
                }
            }
        }

        // Account for short-lived children that exited and were reaped between samples
        // (e.g., 0.4s pwsh processes missed by the periodic tree walk), crediting any
        // previously counted live CPU before adding the unaccounted remainder.
        var reapedTicks = _reader.TryReadReapedChildrenCpuTicks();
        if (reapedTicks is { } currentReaped && _previousReapedTicks is { } previousReaped && currentReaped > previousReaped)
        {
            var reapedDelta = currentReaped - previousReaped;
            var alreadyCounted = Math.Min(reapedDelta, _unreapedAccountedTicks);
            _unreapedAccountedTicks -= alreadyCounted;
            ticks += reapedDelta - alreadyCounted;
        }

        _previousReapedTicks = reapedTicks;
        _previousRead = now;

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
        _previousReapedTicks = null;
        _unreapedAccountedTicks = 0;
        _liveRootChildCredits.Clear();
        _previousTotalDescendantTicks = null;
        _lastUsedAggregateSource = null;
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
    /// Whether the figure <see cref="Update"/> last returned is a reading. It is not while
    /// the figure is not wanted, on the first read (which only sets what the next is measured
    /// from), and when the tree could not be read.
    /// </summary>
    public bool HasReading { get; private set; }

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
            HasReading = false;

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
            var cores = _sampler?.Sample(timestamp);
            HasReading = cores is not null;
            _cores = cores ?? 0;
        }

        return _cores;
    }
}
#endif
