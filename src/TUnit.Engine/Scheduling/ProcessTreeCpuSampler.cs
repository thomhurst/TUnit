#if NET
namespace TUnit.Engine.Scheduling;

/// <summary>
/// Reads the CPU time of the processes that descend from this one: the browsers, tools and
/// other programs the tests start, and whatever those start in turn.
/// </summary>
internal interface IProcessTreeReader
{
    /// <summary>
    /// Adds every live descendant to <paramref name="cpuTicksByProcess"/>: its process ID and
    /// the CPU time it has used since it started, in 100 ns ticks.
    /// </summary>
    bool TryRead(Dictionary<int, long> cpuTicksByProcess);
}

/// <summary>
/// Turns the cumulative CPU times of an <see cref="IProcessTreeReader"/> into the CPU time this
/// process's descendants used since the previous sample.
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
    private readonly IProcessTreeReader _reader;
    private Dictionary<int, long> _previous = [];
    private Dictionary<int, long> _current = [];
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

    /// <summary>
    /// The CPU time the descendants used since the previous call, or <c>null</c> when this is
    /// the first call, the first after <see cref="Reset"/>, or the tree could not be read.
    /// </summary>
    public TimeSpan? Sample()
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

        TimeSpan? used = null;

        if (_hasPrevious)
        {
            long ticks = 0;

            foreach (var (processId, cpuTicks) in _current)
            {
                // A process seen for the first time started since the previous sample, so all
                // of its time counts. So does that of one whose time went backwards: its ID
                // has been given to a new process.
                ticks += _previous.TryGetValue(processId, out var before) && cpuTicks >= before
                    ? cpuTicks - before
                    : cpuTicks;
            }

            used = TimeSpan.FromTicks(ticks);
        }

        (_previous, _current) = (_current, _previous);
        _hasPrevious = true;
        return used;
    }

    /// <summary>
    /// Forgets the previous sample, so the next one starts a new measurement. Call it when
    /// samples stop being taken at every interval.
    /// </summary>
    public void Reset()
    {
        _hasPrevious = false;
        _previous.Clear();
    }
}
#endif
