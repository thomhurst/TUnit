using System.Text;
using TUnit.Engine.Logging;
using TUnit.Engine.Reporters;

namespace TUnit.UnitTests;

public class ReporterConsoleTests
{
    [Test]
    public async Task Each_Call_Is_One_Stream_Write()
    {
        var stream = new RecordingStream();
        var writer = new ConsoleStreamWriter(stream) { NewLine = "\n" };

        writer.WriteLine("line é");
        writer.WriteLine("{0}-{1}", 1, 2);
        writer.WriteLine();
        writer.Write("text");
        writer.Write((string?)null);
        await writer.WriteLineAsync("async");

        await Assert.That(string.Join("|", stream.Writes)).IsEqualTo("line é\n|1-2\n|\n|text|async\n");
    }

    // A console write can need the Console.Out lock, which another thread may hold while it waits to
    // write here. A lock around the stream write would therefore deadlock, so the second write has to
    // reach the stream while the first is still inside it.
    [Test]
    [Timeout(120_000)]
    public async Task Writes_Do_Not_Wait_For_Each_Other(CancellationToken cancellationToken)
    {
        var stream = new MeetingStream();
        var writer = new ConsoleStreamWriter(stream);

        await Task.WhenAll(
            Task.Factory.StartNew(() => writer.WriteLine("reporter"), TaskCreationOptions.LongRunning),
            Task.Factory.StartNew(() => writer.WriteLine("sink"), TaskCreationOptions.LongRunning)).WaitAsync(cancellationToken);
    }

    [Test]
    public async Task The_Console_Defaults_Take_No_Lock()
    {
        await Assert.That(StandardOutConsoleInterceptor.DefaultOut).IsTypeOf<ConsoleStreamWriter>();
        await Assert.That(StandardErrorConsoleInterceptor.DefaultError).IsTypeOf<ConsoleStreamWriter>();
        await Assert.That(ReporterConsole.Out).IsSameReferenceAs(StandardOutConsoleInterceptor.DefaultOut);
        await Assert.That(ReporterConsole.Error).IsSameReferenceAs(StandardErrorConsoleInterceptor.DefaultError);
    }

    private sealed class RecordingStream : MemoryStream
    {
        public List<string> Writes { get; } = [];

        public override void Write(byte[] buffer, int offset, int count) => Writes.Add(Encoding.UTF8.GetString(buffer, offset, count));
    }

    private sealed class MeetingStream : MemoryStream
    {
        private readonly CountdownEvent _bothInside = new(2);

        public override void Write(byte[] buffer, int offset, int count)
        {
            _bothInside.Signal();
            _bothInside.Wait();
        }
    }
}
