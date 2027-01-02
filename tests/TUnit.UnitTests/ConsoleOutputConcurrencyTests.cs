using System.Collections.Concurrent;
using System.Text;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;

namespace TUnit.UnitTests;

/// <summary>
/// Verifies that parallel log writes through <see cref="ConsoleOutputSink"/> and
/// <see cref="StandardOutConsoleInterceptor.DefaultOut"/> /
/// <see cref="StandardErrorConsoleInterceptor.DefaultError"/> do not corrupt or interleave lines
/// and do not wrap an unsynchronized <see cref="StreamWriter"/> (#8277).
/// </summary>
public class ConsoleOutputConcurrencyTests
{
    [Test]
    public async Task DefaultOut_And_DefaultError_Are_Not_Unsynchronized_StreamWriters()
    {
        await Assert.That(StandardOutConsoleInterceptor.DefaultOut).IsTypeOf<ConsoleStreamWriter>();
        await Assert.That(StandardErrorConsoleInterceptor.DefaultError).IsTypeOf<ConsoleStreamWriter>();
    }

    [Test]
    public async Task Parallel_ConsoleOutputSink_Writes_Produce_Intact_Single_Write_Lines()
    {
        const int workerCount = 8;
        const int messagesPerWorker = 200;

        var stdoutStream = new RecordingWriteStream();
        var stderrStream = new RecordingWriteStream();
        var stdout = new ConsoleStreamWriter(stdoutStream) { NewLine = "\n" };
        var stderr = new ConsoleStreamWriter(stderrStream) { NewLine = "\n" };
        var sink = new ConsoleOutputSink(stdout, stderr);

        var expectedStdout = new HashSet<string>(StringComparer.Ordinal);
        var expectedStderr = new HashSet<string>(StringComparer.Ordinal);
        for (var w = 0; w < workerCount; w++)
        {
            for (var i = 0; i < messagesPerWorker; i++)
            {
                var payload = new string((char)('a' + (w % 26)), 80);
                expectedStdout.Add($"worker-{w:D2}-info-{i:D4}-{payload}\n");
                expectedStderr.Add($"worker-{w:D2}-err-{i:D4}-{payload}\n");
            }
        }

        using var startGate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, workerCount).Select(w => Task.Run(() =>
        {
            startGate.Wait();
            var payload = new string((char)('a' + (w % 26)), 80);
            for (var i = 0; i < messagesPerWorker; i++)
            {
                sink.Log(LogLevel.Information, $"worker-{w:D2}-info-{i:D4}-{payload}", null, null);
                sink.Log(LogLevel.Error, $"worker-{w:D2}-err-{i:D4}-{payload}", null, null);
            }
        })).ToArray();

        startGate.Set();
        await Task.WhenAll(tasks);

        await Assert.That(stdoutStream.Writes.Count).IsEqualTo(expectedStdout.Count);
        await Assert.That(stderrStream.Writes.Count).IsEqualTo(expectedStderr.Count);
        await Assert.That(new HashSet<string>(stdoutStream.Writes, StringComparer.Ordinal).SetEquals(expectedStdout)).IsTrue();
        await Assert.That(new HashSet<string>(stderrStream.Writes, StringComparer.Ordinal).SetEquals(expectedStderr)).IsTrue();
    }

    [Test]
    public async Task ConsoleStreamWriter_Does_Not_Hold_A_Lock_Across_Stream_Write()
    {
        // Simulates Unix .NET 10 ConsoleStream.Write taking an outer lock while another thread
        // calls ConsoleStreamWriter.WriteLine while already holding that lock (#8248, #8277).
        var reentered = false;
        ConsoleStreamWriter? writer = null;
        var stream = new CallbackStream(() =>
        {
            if (!reentered)
            {
                reentered = true;
                var inner = Task.Run(() => writer!.WriteLine("from-second-thread"));
                if (!inner.Wait(TimeSpan.FromSeconds(5)))
                {
                    throw new TimeoutException("ConsoleStreamWriter deadlocked across Stream.Write.");
                }
            }
        });
        writer = new ConsoleStreamWriter(stream) { NewLine = "\n" };

        writer.WriteLine("from-first-thread");

        await Assert.That(reentered).IsTrue();
        await Assert.That(stream.Writes.Count).IsEqualTo(2);
    }

    [Test]
    public async Task ConsoleStreamWriter_Handles_All_Overloads_And_MultiByte_Utf8()
    {
        var stream = new RecordingWriteStream();
        var writer = new ConsoleStreamWriter(stream) { NewLine = "\n" };

        writer.Write('A');
        writer.Write("BC");
        writer.Write("DEF".ToCharArray(), 1, 2);
        writer.WriteLine();
        writer.WriteLine('X');
        writer.WriteLine("hello 🌍 日本語");
        writer.WriteLine("012345".ToCharArray(), 2, 3);
#if NET
        writer.Write("span".AsSpan());
        writer.WriteLine("-end".AsSpan());
#else
        writer.Write("span");
        writer.WriteLine("-end");
#endif
        await writer.WriteAsync("async-");
        await writer.WriteLineAsync("line");
        writer.Flush();
        await writer.FlushAsync();

        var combined = string.Concat(stream.Writes);
        await Assert.That(combined).IsEqualTo("ABCEF\nX\nhello 🌍 日本語\n234\nspan-end\nasync-line\n");
    }

    [Test]
    public async Task ConsoleStreamWriter_Preserves_Surrogate_Pairs_Split_Across_Sequential_Writes()
    {
        var stream = new RecordingWriteStream();
        using var writer = new ConsoleStreamWriter(stream) { NewLine = "\n" };

        const string emoji = "🌍";
        foreach (var c in emoji)
        {
            writer.Write(c);
        }

        writer.Write(" hi" + emoji[0]);
        writer.Write(emoji[1] + "!");
        writer.WriteLine();

        var combined = string.Concat(stream.Writes);
        await Assert.That(combined).IsEqualTo("🌍 hi🌍!\n");
    }

    private sealed class RecordingWriteStream : Stream
    {
        public ConcurrentQueue<string> Writes { get; } = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Writes.Enqueue(Encoding.UTF8.GetString(buffer, offset, count));
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class CallbackStream(Action onWrite) : Stream
    {
        public ConcurrentQueue<string> Writes { get; } = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            onWrite();
            Writes.Enqueue(Encoding.UTF8.GetString(buffer, offset, count));
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
