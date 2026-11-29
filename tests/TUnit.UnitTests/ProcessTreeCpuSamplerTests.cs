#if NET
using System.Diagnostics;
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

        reader.Processes[2] = Cpu(400, startTime: 7);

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
        var reader = new FakeReader { Processes = { [1] = Cpu(500, startTime: 1) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // Another start time: the ID now belongs to another process, which has used more
        // CPU time than the one before it.
        reader.Processes[1] = Cpu(600, startTime: 2);

        await AssertProcessors(sampler.Sample(Seconds(1)), 0.6);
    }

    [Test]
    public async Task A_Process_Missed_By_One_Read_Counts_Only_The_Time_In_Between()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(10_000), [2] = Cpu(100) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        // Its file could not be read at that moment.
        var missed = reader.Processes[1];
        reader.Processes.Remove(1);
        await AssertProcessors(sampler.Sample(Seconds(1)), 0);

        // Back with 10 ms more: not the ten seconds it has used since it started.
        reader.Processes[1] = missed with { CpuTicks = missed.CpuTicks + TimeSpan.FromMilliseconds(10).Ticks };

        await AssertProcessors(sampler.Sample(Seconds(2)), 0.01);
    }

    [Test]
    public async Task Forgets_A_Process_That_Stays_Away()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500), [2] = Cpu(100) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample(Seconds(0));

        var gone = reader.Processes[1];
        reader.Processes.Remove(1);

        for (var sample = 1; sample <= ProcessTreeCpuSampler.SamplesBeforeForgetting; sample++)
        {
            sampler.Sample(Seconds(sample));
        }

        // Forgotten, so it counts as new again. Remembering every process that ever ran
        // would grow without bound over a long run.
        reader.Processes[1] = gone;

        await AssertProcessors(sampler.Sample(Seconds(ProcessTreeCpuSampler.SamplesBeforeForgetting + 1)), 0.5);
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
    public async Task Stops_Reading_After_The_Reader_Throws()
    {
        var reader = new FakeReader { Processes = { [1] = Cpu(500) }, Throws = true };
        var sampler = new ProcessTreeCpuSampler(reader);

        await Assert.That(sampler.Sample(Seconds(0))).IsNull();

        reader.Throws = false;
        sampler.Sample(Seconds(1));
        reader.Processes[1] = Cpu(900);

        await Assert.That(sampler.Sample(Seconds(2))).IsNull();
        await Assert.That(reader.Reads).IsEqualTo(1);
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
        };

        // 7000 exited between the listing and the read.
        var reader = new LinuxProcessTreeReader(
            () => [1, ProcessId, 5000, 5001, 6000, 6001, 7000],
            path => files.TryGetValue(path, out var text) ? text : throw new FileNotFoundException(path),
            ProcessId,
            clockTicksPerSecond: 100);

        var processes = new Dictionary<int, ProcessCpuTime>();
        var read = reader.TryRead(processes);

        await Assert.That(read).IsTrue();
        await Assert.That(processes).IsEquivalentTo(new Dictionary<int, ProcessCpuTime>
        {
            [5000] = new(StartTime: 100, TimeSpan.FromMilliseconds(1500).Ticks),
            [5001] = new(StartTime: 100, TimeSpan.FromMilliseconds(100).Ticks),
        });
    }

    [Test]
    public async Task Linux_Reader_Fails_When_It_Cannot_See_Its_Own_Process()
    {
        var reader = new LinuxProcessTreeReader(() => [1], _ => null, ProcessId, clockTicksPerSecond: 100);

        await Assert.That(reader.TryRead([])).IsFalse();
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
        await Assert.That(LinuxProcessTreeReader.TryParseStat(stat, out _, out _, out _)).IsFalse();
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
        var processes = new Dictionary<int, ProcessCpuTime>();

        try
        {
            await Assert.That(reader.TryRead(processes)).IsTrue();
            await Assert.That(processes.Keys).Contains(childId);
            await Assert.That(processes[childId].CpuTicks).IsGreaterThanOrEqualTo(0);
            await Assert.That(processes[childId].StartTime).IsGreaterThan(0);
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

        await Assert.That(reader.TryRead(processes)).IsTrue();
        await Assert.That(processes.Keys).DoesNotContain(childId);
    }

    private static async Task AssertProcessors(double? actual, double expected)
    {
        await Assert.That(actual).IsNotNull();
        await Assert.That(actual!.Value).IsEqualTo(expected).Within(0.000001);
    }

    private static ProcessCpuTime Cpu(int milliseconds, long startTime = 1) => new(startTime, TimeSpan.FromMilliseconds(milliseconds).Ticks);

    private static long Seconds(double seconds) => (long) (seconds * Stopwatch.Frequency) + 1;

    private static string Stat(int processId, string name, int parent, long userTime, long systemTime)
        => $"{processId} ({name}) S {parent} {processId} {processId} 0 -1 4194560 100 0 0 0 {userTime} {systemTime} 0 0 20 0 1 0 100 1000000 200 18446744073709551615\n";

    private sealed class FakeReader : IProcessTreeReader
    {
        public Dictionary<int, ProcessCpuTime> Processes { get; } = [];

        public bool Fails { get; set; }

        public bool Throws { get; set; }

        public int Reads { get; private set; }

        public bool TryRead(Dictionary<int, ProcessCpuTime> processes)
        {
            Reads++;

            if (Throws)
            {
                throw new DllNotFoundException();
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
