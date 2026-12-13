#if NET
using System.Diagnostics;
using System.Text;
using TUnit.Engine.Scheduling;

namespace TUnit.UnitTests;

public class ProcessTreeCpuSamplerTests
{
    private const int ProcessId = 4242;

    [Test]
    public async Task First_Sample_Reports_Nothing()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);

        // CPU time since the children started says nothing about now.
        await Assert.That(sampler.Sample(Seconds(0))).IsNull();
    }

    [Test]
    public async Task Reports_The_Processors_Used_Since_The_Previous_Sample()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500), [2] = Cpu(100) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // 1.5 s of CPU time in one second: one and a half processors.
        reader.Processes[1] = Cpu(2000);
        reader.Processes[2] = Cpu(100);

        await AssertProcessors(sampler.Sample(Seconds(1)), 1.5);
    }

    [Test]
    public async Task Counts_All_The_Time_Of_A_Process_That_Started_Since_The_Previous_Sample()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // Started after the previous read.
        reader.Processes[2] = Cpu(400, startTime: reader.Now + 1);

        await AssertProcessors(sampler.Sample(Seconds(1)), 0.4);
    }

    [Test]
    public async Task A_Process_That_Exited_Takes_Nothing_Away()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500), [2] = Cpu(900) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        reader.Processes.Remove(2);
        reader.Processes[1] = Cpu(700);

        await AssertProcessors(sampler.Sample(Seconds(1)), 0.2);
    }

    [Test]
    public async Task A_Reused_Process_Id_Counts_As_A_New_Process()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // A later start time: the ID now belongs to another process, which has used more
        // CPU time than the one before it.
        reader.Processes[1] = Cpu(600, startTime: reader.Now + 1);

        await AssertProcessors(sampler.Sample(Seconds(1)), 0.6);
    }

    [Test]
    [Arguments(1)]
    [Arguments(20)]
    public async Task A_Process_That_Reads_Missed_Is_Not_Charged_Its_Lifetime_When_It_Returns(int samplesMissed)
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(10_000), [2] = Cpu(100) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // Its file could not be read for a while.
        var missed = reader.Processes[1];
        reader.Processes.Remove(1);

        for (var sample = 1; sample <= samplesMissed; sample++)
        {
            await AssertProcessors(sampler.Sample(Seconds(sample)), 0);
        }

        // Back, having used 300 ms more. It is older than the previous sample, so it is not
        // a new process, and how much of that time falls in this sample is not known.
        reader.Processes[1] = missed with { CpuTicks = missed.CpuTicks + TimeSpan.FromMilliseconds(300).Ticks };
        await AssertProcessors(sampler.Sample(Seconds(samplesMissed + 1)), 0);

        // From then on it is measured as before.
        reader.Processes[1] = reader.Processes[1] with { CpuTicks = reader.Processes[1].CpuTicks + TimeSpan.FromMilliseconds(200).Ticks };
        await AssertProcessors(sampler.Sample(Seconds(samplesMissed + 2)), 0.2);
    }

    [Test]
    public async Task A_Process_The_First_Read_Missed_Is_Not_Charged_Its_Lifetime()
    {
        // The newest child of all, with a minute of CPU time, and the first read misses it.
        var reader = new FakeReader { Processes = { [1] = Cpu(500, startTime: -5) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // It started after every process seen so far, but before the previous read.
        reader.Processes[2] = Cpu(60_000, startTime: -1);

        await AssertProcessors(sampler.Sample(Seconds(1)), 0);
    }

    [Test]
    public async Task Starts_Again_After_A_Reset_Or_A_Failed_Read()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        sampler.Reset();
        reader.Processes[1] = Cpu(900);
        await Assert.That(sampler.Sample(Seconds(1))).IsNull();

        reader.Fails = true;
        await Assert.That(sampler.Sample(Seconds(2))).IsNull();

        reader.Fails = false;
        reader.Processes[1] = Cpu(950);
        await Assert.That(sampler.Sample(Seconds(3))).IsNull();

        reader.Processes[1] = Cpu(1050);
        await AssertProcessors(sampler.Sample(Seconds(4)), 0.1);
    }

    [Test]
    public async Task Stops_Reading_When_The_Reader_Cannot_Work_On_This_Machine()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) }, Throws = new DllNotFoundException() };
        var sampler = new ProcessTreeCpuSampler(reader);

        await Assert.That(sampler.Sample(Seconds(0))).IsNull();
        await Assert.That(sampler.Unavailable).IsTrue();

        reader.Throws = null;
        sampler.Sample(Seconds(1));
        reader.Processes[1] = Cpu(900);

        await Assert.That(sampler.Sample(Seconds(2))).IsNull();
        await Assert.That(reader.Reads).IsEqualTo(1);
    }

    [Test]
    public async Task Starts_Again_After_An_Error_That_May_Pass()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        reader.Throws = new InvalidOperationException();
        await Assert.That(sampler.Sample(Seconds(1))).IsNull();
        await Assert.That(sampler.Unavailable).IsFalse();

        reader.Throws = null;
        reader.Processes[1] = Cpu(900);
        await Assert.That(sampler.Sample(Seconds(2))).IsNull();

        reader.Processes[1] = Cpu(1000);
        await AssertProcessors(sampler.Sample(Seconds(3)), 0.1);
    }

    [Test]
    public async Task Tracker_Reads_The_Tree_Only_While_Wanted_And_Every_Few_Samples()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(0) } };
        var tracker = new ChildProcessLoadTracker(new ProcessTreeCpuSampler(reader), samplesPerRead: 4);

        // Not wanted: no reads at all.
        for (var sample = 0; sample < 10; sample++)
        {
            await Assert.That(tracker.Update(Seconds(sample), wanted: false)).IsEqualTo(0);
        }

        await Assert.That(reader.Reads).IsEqualTo(0);

        // The first wanted sample reads at once, to have something to measure from.
        await Assert.That(tracker.Update(Seconds(10), wanted: true)).IsEqualTo(0);
        await Assert.That(reader.Reads).IsEqualTo(1);

        // Then every fourth sample. Two seconds of CPU time over four seconds: half a processor.
        reader.Processes[1] = Cpu(2000);
        await Assert.That(tracker.Update(Seconds(11), wanted: true)).IsEqualTo(0);
        await Assert.That(tracker.Update(Seconds(12), wanted: true)).IsEqualTo(0);
        await Assert.That(tracker.Update(Seconds(13), wanted: true)).IsEqualTo(0);
        await Assert.That(reader.Reads).IsEqualTo(1);

        await Assert.That(tracker.Update(Seconds(14), wanted: true)).IsEqualTo(0.5).Within(0.000001);
        await Assert.That(reader.Reads).IsEqualTo(2);

        // The reading is kept between reads.
        await Assert.That(tracker.Update(Seconds(15), wanted: true)).IsEqualTo(0.5).Within(0.000001);
        await Assert.That(reader.Reads).IsEqualTo(2);
    }

    [Test]
    public async Task Tracker_Drops_Its_Reading_When_A_Read_Fails_Or_It_Is_No_Longer_Wanted()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(0) } };
        var tracker = new ChildProcessLoadTracker(new ProcessTreeCpuSampler(reader), samplesPerRead: 1);
        tracker.Update(Seconds(0), wanted: true);

        reader.Processes[1] = Cpu(1000);
        await Assert.That(tracker.Update(Seconds(1), wanted: true)).IsEqualTo(1).Within(0.000001);

        // Children that have stopped must not go on counting.
        reader.Fails = true;
        await Assert.That(tracker.Update(Seconds(2), wanted: true)).IsEqualTo(0);

        reader.Fails = false;
        tracker.Update(Seconds(3), wanted: true);
        reader.Processes[1] = Cpu(2000);
        await Assert.That(tracker.Update(Seconds(4), wanted: true)).IsEqualTo(1).Within(0.000001);

        await Assert.That(tracker.Update(Seconds(5), wanted: false)).IsEqualTo(0);
    }

    [Test]
    public async Task Tracker_Says_Whether_Its_Figure_Is_A_Reading()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(0) } };
        var tracker = new ChildProcessLoadTracker(new ProcessTreeCpuSampler(reader), samplesPerRead: 2);

        await Assert.That(tracker.HasReading).IsFalse();

        // The first read only sets what the next is measured from, and its zero is kept
        // until then: neither is a reading of no CPU use.
        tracker.Update(Seconds(0), wanted: true);
        await Assert.That(tracker.HasReading).IsFalse();
        tracker.Update(Seconds(1), wanted: true);
        await Assert.That(tracker.HasReading).IsFalse();

        tracker.Update(Seconds(2), wanted: true);
        await Assert.That(tracker.HasReading).IsTrue();
        tracker.Update(Seconds(3), wanted: true);
        await Assert.That(tracker.HasReading).IsTrue();

        reader.Fails = true;
        tracker.Update(Seconds(4), wanted: true);
        await Assert.That(tracker.HasReading).IsFalse();

        reader.Fails = false;
        tracker.Update(Seconds(5), wanted: true);
        tracker.Update(Seconds(6), wanted: true);
        tracker.Update(Seconds(7), wanted: false);
        await Assert.That(tracker.HasReading).IsFalse();
    }

    [Test]
    public async Task Tracker_Without_A_Reader_Reports_Nothing()
    {
        var tracker = new ChildProcessLoadTracker(null, samplesPerRead: 1);

        await Assert.That(tracker.Update(Seconds(0), wanted: true)).IsEqualTo(0);
        await Assert.That(tracker.Unavailable).IsTrue();
    }

    [Test]
    public async Task Windows_Reader_Finds_Children_And_Their_Children()
    {
        var reader = WindowsReader(
            parents: new() { [0] = 0, [4] = 0, [ProcessId] = 4, [5000] = ProcessId, [5001] = 5000, [6000] = 4, [6001] = 6000 },
            times: new()
            {
                [ProcessId] = (Created: 100, Cpu: 900),
                [5000] = (200, 150),
                [5001] = (300, 10),
                [6000] = (150, 400),
                [6001] = (250, 400),
            });

        var processes = new Dictionary<int, ProcessCpuTime>();
        var read = reader.TryRead(processes, out _);

        await Assert.That(read).IsTrue();
        await Assert.That(processes).IsEquivalentTo(new Dictionary<int, ProcessCpuTime>
        {
            [5000] = new(200, 150),
            [5001] = new(300, 10),
        });
    }

    [Test]
    public async Task Windows_Reader_Rejects_A_Process_Older_Than_The_Parent_It_Names()
    {
        // 5000 names this process as its parent, but was created before it: its real parent
        // exited, and this process was later given that parent's ID. Its own child goes with it.
        var reader = WindowsReader(
            parents: new() { [ProcessId] = 4, [5000] = ProcessId, [5001] = 5000, [5002] = ProcessId },
            times: new()
            {
                [ProcessId] = (Created: 100, Cpu: 900),
                [5000] = (50, 150),
                [5001] = (60, 10),
                [5002] = (120, 7),
            });

        var processes = new Dictionary<int, ProcessCpuTime>();
        reader.TryRead(processes, out _);

        await Assert.That(processes.Keys).IsEquivalentTo([5002]);
    }

    [Test]
    public async Task Windows_Reader_Leaves_Out_Processes_It_Cannot_Place()
    {
        var parents = new Dictionary<int, int>
        {
            [ProcessId] = 4,
            // Its parent has exited and is not in the snapshot.
            [5000] = 9999,
            // Two processes that name each other, through reused IDs.
            [5001] = 5002,
            [5002] = 5001,
            // A process that names itself.
            [5003] = 5003,
            // A child that exited before its times could be read, and the child it left.
            [5004] = ProcessId,
            [5005] = 5004,
        };

        var times = new Dictionary<int, (long Created, long Cpu)> { [ProcessId] = (100, 900), [5005] = (300, 5) };
        foreach (var processId in parents.Keys.Where(x => x is not (5004 or 5005) && x != ProcessId))
        {
            times[processId] = (processId, 1);
        }

        var processes = new Dictionary<int, ProcessCpuTime>();
        var read = WindowsReader(parents, times).TryRead(processes, out _);

        await Assert.That(read).IsTrue();
        await Assert.That(processes).IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Windows_Reader_Finds_A_Long_Chain_In_Whatever_Order_The_Snapshot_Lists_It(bool deepestFirst)
    {
        // 500 processes, each the child of the one before, hanging off this process.
        var chain = Enumerable.Range(7000, 500);
        var parents = new Dictionary<int, int> { [ProcessId] = 4 };
        var times = new Dictionary<int, (long Created, long Cpu)> { [ProcessId] = (100, 900) };

        // A dictionary that nothing was removed from lists its entries in the order they were added.
        foreach (var processId in deepestFirst ? chain.Reverse() : chain)
        {
            parents[processId] = processId == 7000 ? ProcessId : processId - 1;
            times[processId] = (processId, 1);
        }

        var processes = new Dictionary<int, ProcessCpuTime>();
        WindowsReader(parents, times).TryRead(processes, out _);

        await Assert.That(processes.Keys.Order()).IsEquivalentTo(chain);
    }

    [Test]
    public async Task Windows_Reader_Fails_Without_A_Snapshot_Or_Its_Own_Times()
    {
        var noSnapshot = new WindowsProcessTreeReader(_ => false, (int _, out long created, out long cpu) => { created = 1; cpu = 1; return true; }, () => 1, ProcessId);
        var noTimes = WindowsReader(parents: new() { [ProcessId] = 4 }, times: []);

        await Assert.That(noSnapshot.TryRead([], out _)).IsFalse();
        await Assert.That(noTimes.TryRead([], out _)).IsFalse();
    }

    [Test]
    public async Task Linux_Reader_Finds_Children_And_Their_Children()
    {
        var files = new Dictionary<string, string>
        {
            ["/proc/1/stat"] = Stat(1, "systemd", parent: 0, userTime: 900, systemTime: 100),
            [$"/proc/{ProcessId}/stat"] = Stat(ProcessId, "MyTests", parent: 1, userTime: 300, systemTime: 50),
            // A name with spaces and parentheses, as browsers have.
            ["/proc/5000/stat"] = Stat(5000, "chrome (renderer) x", parent: ProcessId, userTime: 120, systemTime: 30),
            ["/proc/5001/stat"] = Stat(5001, "gpu-process", parent: 5000, userTime: 7, systemTime: 3),
            // Another test process and its child.
            ["/proc/6000/stat"] = Stat(6000, "OtherTests", parent: 1, userTime: 400, systemTime: 40),
            ["/proc/6001/stat"] = Stat(6001, "chrome", parent: 6000, userTime: 400, systemTime: 40),
            ["/proc/uptime"] = "12.34 56.78\n",
        };

        // 7000 exited between the listing and the read.
        var reader = new LinuxProcessTreeReader(
            () => [1, ProcessId, 5000, 5001, 6000, 6001, 7000],
            (path, buffer) => files.TryGetValue(path, out var text) ? Encoding.ASCII.GetBytes(text, buffer) : -1,
            ProcessId,
            clockTicksPerSecond: 100);

        var processes = new Dictionary<int, ProcessCpuTime>();
        var read = reader.TryRead(processes, out var now);

        await Assert.That(read).IsTrue();

        // 12.34 seconds since boot, in the clock ticks the start times use.
        await Assert.That(now).IsEqualTo(1234);
        await Assert.That(processes).IsEquivalentTo(new Dictionary<int, ProcessCpuTime>
        {
            [5000] = new(StartTime: 100, TimeSpan.FromMilliseconds(1500).Ticks, RootChildPid: 5000),
            [5001] = new(StartTime: 100, TimeSpan.FromMilliseconds(100).Ticks, RootChildPid: 5000),
        });
    }

    [Test]
    public async Task Linux_Reader_Finds_A_Long_Chain_And_Ends_On_A_Loop()
    {
        // 500 processes, each the child of the one before, hanging off this process, and
        // two more that name each other as parent.
        var chain = Enumerable.Range(7000, 500).ToArray();
        var files = new Dictionary<string, string>
        {
            [$"/proc/{ProcessId}/stat"] = Stat(ProcessId, "MyTests", parent: 1, userTime: 300, systemTime: 50),
            ["/proc/9001/stat"] = Stat(9001, "a", parent: 9002, userTime: 1, systemTime: 1),
            ["/proc/9002/stat"] = Stat(9002, "b", parent: 9001, userTime: 1, systemTime: 1),
        };

        foreach (var processId in chain)
        {
            files[$"/proc/{processId}/stat"] = Stat(processId, "child", parent: processId == 7000 ? ProcessId : processId - 1, userTime: 1, systemTime: 0);
        }

        var reader = new LinuxProcessTreeReader(
            () => [ProcessId, 9001, 9002, .. chain],
            (path, buffer) => files.TryGetValue(path, out var text) ? Encoding.ASCII.GetBytes(text, buffer) : -1,
            ProcessId,
            clockTicksPerSecond: 100);

        var processes = new Dictionary<int, ProcessCpuTime>();
        reader.TryRead(processes, out _);

        await Assert.That(processes.Keys.Order()).IsEquivalentTo(chain);
    }

    [Test]
    public async Task Linux_Reader_Fails_When_It_Cannot_See_Its_Own_Process()
    {
        var reader = new LinuxProcessTreeReader(() => [1], (_, _) => -1, ProcessId, clockTicksPerSecond: 100);

        await Assert.That(reader.TryRead([], out _)).IsFalse();
    }

    [Test]
    [Arguments("")]
    [Arguments("5000 chrome S 4242")]
    [Arguments("5000 (chrome) S notanumber 1 1 0 -1 0 0 0 0 0 1 2 0 0")]
    [Arguments("5000 (chrome) S 4242 1 1 0 -1 0 0 0 0 0 12")]
    // No start time.
    [Arguments("5000 (chrome) S 4242 1 1 0 -1 0 0 0 0 0 12 3 0 0 20 0 1 0")]
    public async Task Linux_Reader_Rejects_A_Malformed_Stat_File(string stat)
    {
        await Assert.That(LinuxProcessTreeReader.TryParseStat(Encoding.ASCII.GetBytes(stat), out _, out _, out _)).IsFalse();
    }

    [Test]
    public async Task Finds_A_Real_Child_Process_Until_It_Exits()
    {
        var reader = ProcessTreeCpuSampler.CreateReader();
        if (reader is null)
        {
            Skip.Test("No process tree reader for this operating system");
            return;
        }

        // `sort` exists on Windows, Linux and macOS, and waits for its input to end.
        var child = Process.Start(new ProcessStartInfo("sort")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;

        var childId = child.Id;
        var childStartTime = 0L;
        var processes = new Dictionary<int, ProcessCpuTime>();

        try
        {
            await Assert.That(reader.TryRead(processes, out var now)).IsTrue();
            await Assert.That(processes.Keys).Contains(childId);
            await Assert.That(processes[childId].CpuTicks).IsGreaterThanOrEqualTo(0);

            // The read's time is on the clock of the start times: no process starts after it.
            await Assert.That(processes[childId].StartTime).IsGreaterThan(0);
            await Assert.That(processes[childId].StartTime).IsLessThanOrEqualTo(now);

            childStartTime = processes[childId].StartTime;
        }
        finally
        {
            child.StandardInput.Close();

            // The timeout only bounds a hang: `sort` exits as soon as its input ends.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await child.WaitForExitAsync(timeout.Token);
            child.Dispose();
        }

        processes.Clear();

        await Assert.That(reader.TryRead(processes, out _)).IsTrue();

        // By ID and start time together: the operating system reuses process IDs quickly,
        // and other tests start child processes at the same time, so the ID alone can be
        // that of a new process (#7909).
        var stillListed = processes.TryGetValue(childId, out var listed) && listed.StartTime == childStartTime;

        await Assert.That(stillListed).IsFalse();
    }

    private static async Task AssertProcessors(double? actual, double expected)
    {
        await Assert.That(actual).IsNotNull();
        await Assert.That(actual!.Value).IsEqualTo(expected).Within(0.000001);
    }

    // By default a process that started before the first read.
    private static ProcessCpuTime Cpu(int milliseconds, long startTime = 0) => new(startTime, TimeSpan.FromMilliseconds(milliseconds).Ticks);

    private static long Seconds(double seconds) => (long) (seconds * Stopwatch.Frequency) + 1;

    private static string Stat(int processId, string name, int parent, long userTime, long systemTime)
        => $"{processId} ({name}) S {parent} {processId} {processId} 0 -1 4194560 100 0 0 0 {userTime} {systemTime} 0 0 20 0 1 0 100 1000000 200 18446744073709551615\n";

    private static WindowsProcessTreeReader WindowsReader(Dictionary<int, int> parents, Dictionary<int, (long Created, long Cpu)> times)
        => new(
            snapshot =>
            {
                foreach (var (processId, parent) in parents)
                {
                    snapshot[processId] = parent;
                }

                return true;
            },
            (int processId, out long created, out long cpuTicks) =>
            {
                var found = times.TryGetValue(processId, out var time);
                (created, cpuTicks) = time;
                return found;
            },
            () => 1_000_000,
            ProcessId);

    private sealed class FakeReader : IProcessTreeReader
    {
        public Dictionary<int, ProcessCpuTime> Processes { get; } = [];

        public bool Fails { get; set; }

        public Exception? Throws { get; set; }

        public int Reads { get; private set; }

        // The time of each read, on the clock of the start times: one more than the last.
        public long Now { get; set; }

        public bool TryRead(Dictionary<int, ProcessCpuTime> processes, out long now)
        {
            Reads++;
            now = ++Now;

            if (Throws is not null)
            {
                throw Throws;
            }

            if (Fails)
            {
                return false;
            }

            foreach (var (processId, time) in Processes)
            {
                processes[processId] = time;
            }

            return true;
        }
    }
}
#endif
