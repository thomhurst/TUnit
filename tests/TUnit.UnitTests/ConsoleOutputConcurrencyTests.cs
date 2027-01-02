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
        // Uses a dedicated worker thread coordinated via explicit signals so saturated thread pools
        // cannot cause false timeouts.
        var reentered = false;
        ConsoleStreamWriter? writer = null;
        using var workerReady = new ManualResetEventSlim(false);
        using var triggerNestedWrite = new ManualResetEventSlim(false);
        using var nestedWriteDone = new ManualResetEventSlim(false);
        Exception? workerException = null;

        var worker = new Thread(() =>
        {
            workerReady.Set();
            triggerNestedWrite.Wait();
            try
            {
                writer!.WriteLine("from-second-thread");
            }
            catch (Exception ex)
            {
                workerException = ex;
            }
            finally
            {
                nestedWriteDone.Set();
            }
        })
        {
            IsBackground = true,
            Name = nameof(ConsoleStreamWriter_Does_Not_Hold_A_Lock_Across_Stream_Write)
        };

        var stream = new CallbackStream(() =>
        {
            if (!reentered)
            {
                reentered = true;
                triggerNestedWrite.Set();
                if (!nestedWriteDone.Wait(TimeSpan.FromSeconds(60)))
                {
                    throw new TimeoutException("ConsoleStreamWriter deadlocked across Stream.Write.");
                }
            }
        });
        writer = new ConsoleStreamWriter(stream) { NewLine = "\n" };

        worker.Start();
        workerReady.Wait();

        try
        {
            writer.WriteLine("from-first-thread");
        }
        finally
        {
            triggerNestedWrite.Set();
            worker.Join(TimeSpan.FromSeconds(60));
        }

        if (workerException is not null)
        {
            throw workerException;
        }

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

    [Test]
    public async Task ConsoleStreamWriter_Preserves_Surrogate_Pairs_Across_Sequential_Thread_Switches()
    {
        var stream = new RecordingWriteStream();
        using var writer = new ConsoleStreamWriter(stream) { NewLine = "\n" };

        const string emoji = "🌍";
        using var firstDone = new ManualResetEventSlim(false);
        Exception? secondException = null;

        var firstThread = new Thread(() =>
        {
            writer.Write(emoji[0]);
            firstDone.Set();
        })
        {
            IsBackground = true
        };

        var secondThread = new Thread(() =>
        {
            firstDone.Wait();
            try
            {
                writer.Write(emoji[1]);
                writer.WriteLine();
            }
            catch (Exception ex)
            {
                secondException = ex;
            }
        })
        {
            IsBackground = true
        };

        firstThread.Start();
        secondThread.Start();
        firstThread.Join(TimeSpan.FromSeconds(60));
        secondThread.Join(TimeSpan.FromSeconds(60));

        if (secondException is not null)
        {
            throw secondException;
        }

        var combined = string.Concat(stream.Writes);
        await Assert.That(combined).IsEqualTo("🌍\n");
    }

    [Test]
    public async Task ConsoleStreamWriter_Preserves_Surrogate_Pairs_When_NewLine_Is_Empty()
    {
        var stream = new RecordingWriteStream();
        using var writer = new ConsoleStreamWriter(stream) { NewLine = string.Empty };

        const string emoji = "🌍";
        writer.WriteLine(emoji[0]);
        writer.WriteLine();
        writer.Write(emoji[1]);
        writer.Flush();

        var combined = string.Concat(stream.Writes);
        await Assert.That(combined).IsEqualTo("🌍");
    }

    [Test]
    public async Task ConsoleOutLockedStream_Serializes_Large_Chunked_Writes()
    {
        const int workerCount = 4;
        const int messagesPerWorker = 20;
        const int payloadSize = 5000; // > 4096-byte Linux PIPE_BUF

        var chunkingStream = new ChunkingPipeStream(chunkSize: 4096);
        using var lockedStream = new ConsoleStreamWriter.ConsoleOutLockedStream(chunkingStream);
        using var writer = new ConsoleStreamWriter(lockedStream) { NewLine = "\n" };

        var expectedLines = new HashSet<string>(StringComparer.Ordinal);
        for (var w = 0; w < workerCount; w++)
        {
            var fill = new string((char)('A' + w), payloadSize);
            for (var i = 0; i < messagesPerWorker; i++)
            {
                expectedLines.Add($"worker-{w:D2}-msg-{i:D3}-{fill}");
            }
        }

        using var startGate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, workerCount).Select(w => Task.Run(() =>
        {
            startGate.Wait();
            var fill = new string((char)('A' + w), payloadSize);
            for (var i = 0; i < messagesPerWorker; i++)
            {
                writer.WriteLine($"worker-{w:D2}-msg-{i:D3}-{fill}");
            }
        })).ToArray();

        startGate.Set();
        await Task.WhenAll(tasks);

        var actualLines = chunkingStream.GetOutput()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        await Assert.That(actualLines.Length).IsEqualTo(expectedLines.Count);
        await Assert.That(new HashSet<string>(actualLines, StringComparer.Ordinal).SetEquals(expectedLines)).IsTrue();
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

    private sealed class ChunkingPipeStream(int chunkSize) : Stream
    {
        private readonly ConcurrentQueue<byte[]> _chunks = new();

        public string GetOutput()
        {
            using var ms = new MemoryStream();
            foreach (var chunk in _chunks)
            {
                ms.Write(chunk, 0, chunk.Length);
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }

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
            var remaining = count;
            var pos = offset;
            while (remaining > 0)
            {
                var toCopy = Math.Min(remaining, chunkSize);
                var copy = new byte[toCopy];
                Buffer.BlockCopy(buffer, pos, copy, 0, toCopy);
                _chunks.Enqueue(copy);
                pos += toCopy;
                remaining -= toCopy;
                if (remaining > 0)
                {
                    Thread.Yield();
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
