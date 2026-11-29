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
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);

        // CPU time since the children started says nothing about now.
        await Assert.That(sampler.Sample()).IsNull();
    }

    [Test]
    public async Task Reports_The_Cpu_Time_Used_Since_The_Previous_Sample()
    {
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500), [2] = Milliseconds(100) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample();

        reader.Processes[1] = Milliseconds(650);
        reader.Processes[2] = Milliseconds(100);

        await Assert.That(sampler.Sample()).IsEqualTo(TimeSpan.FromMilliseconds(150));
    }

    [Test]
    public async Task Counts_All_The_Time_Of_A_Process_That_Started_Since_The_Previous_Sample()
    {
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample();

        reader.Processes[2] = Milliseconds(40);

        await Assert.That(sampler.Sample()).IsEqualTo(TimeSpan.FromMilliseconds(40));
    }

    [Test]
    public async Task A_Process_That_Exited_Takes_Nothing_Away()
    {
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500), [2] = Milliseconds(900) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample();

        reader.Processes.Remove(2);
        reader.Processes[1] = Milliseconds(520);

        await Assert.That(sampler.Sample()).IsEqualTo(TimeSpan.FromMilliseconds(20));
    }

    [Test]
    public async Task A_Reused_Process_Id_Counts_As_A_New_Process()
    {
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample();

        // Less time than before: the ID now belongs to another process.
        reader.Processes[1] = Milliseconds(30);

        await Assert.That(sampler.Sample()).IsEqualTo(TimeSpan.FromMilliseconds(30));
    }

    [Test]
    public async Task Starts_Again_After_A_Reset_Or_A_Failed_Read()
    {
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500) } };
        var sampler = new ProcessTreeCpuSampler(reader);
        sampler.Sample();

        sampler.Reset();
        reader.Processes[1] = Milliseconds(900);
        await Assert.That(sampler.Sample()).IsNull();

        reader.Fails = true;
        await Assert.That(sampler.Sample()).IsNull();

        reader.Fails = false;
        reader.Processes[1] = Milliseconds(950);
        await Assert.That(sampler.Sample()).IsNull();

        reader.Processes[1] = Milliseconds(960);
        await Assert.That(sampler.Sample()).IsEqualTo(TimeSpan.FromMilliseconds(10));
    }

    [Test]
    public async Task Stops_Reading_After_The_Reader_Throws()
    {
        var reader = new FakeReader { Processes = { [1] = Milliseconds(500) }, Throws = true };
        var sampler = new ProcessTreeCpuSampler(reader);

        await Assert.That(sampler.Sample()).IsNull();

        reader.Throws = false;
        sampler.Sample();
        reader.Processes[1] = Milliseconds(900);

        await Assert.That(sampler.Sample()).IsNull();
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

        var processes = new Dictionary<int, long>();
        var read = reader.TryRead(processes);

        await Assert.That(read).IsTrue();
        await Assert.That(processes).IsEquivalentTo(new Dictionary<int, long>
        {
            [5000] = TimeSpan.FromMilliseconds(1500).Ticks,
            [5001] = TimeSpan.FromMilliseconds(100).Ticks,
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
    public async Task Linux_Reader_Rejects_A_Malformed_Stat_File(string stat)
    {
        await Assert.That(LinuxProcessTreeReader.TryParseStat(stat, out _, out _)).IsFalse();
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
        var processes = new Dictionary<int, long>();

        try
        {
            await Assert.That(reader.TryRead(processes)).IsTrue();
            await Assert.That(processes.Keys).Contains(childId);
            await Assert.That(processes[childId]).IsGreaterThanOrEqualTo(0);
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

    private static long Milliseconds(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds).Ticks;

    private static string Stat(int processId, string name, int parent, long userTime, long systemTime)
        => $"{processId} ({name}) S {parent} {processId} {processId} 0 -1 4194560 100 0 0 0 {userTime} {systemTime} 0 0 20 0 1 0 100 1000000 200 18446744073709551615\n";

    private sealed class FakeReader : IProcessTreeReader
    {
        public Dictionary<int, long> Processes { get; } = [];

        public bool Fails { get; set; }

        public bool Throws { get; set; }

        public int Reads { get; private set; }

        public bool TryRead(Dictionary<int, long> cpuTicksByProcess)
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

            foreach (var (processId, cpuTicks) in Processes)
            {
                cpuTicksByProcess[processId] = cpuTicks;
            }

            return true;
        }
    }
}
#endif
