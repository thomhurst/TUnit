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

    // Discovers the overloads, so one added by a newer framework cannot split a line unnoticed.
    [Test]
    public async Task Every_Write_Overload_Is_One_Stream_Write()
    {
        // More than one chunk, which the base class would write separately.
        var builder = new StringBuilder("a", 1).Append('b', 20_000).Append('c');
        var arguments = new Dictionary<Type, object?>
        {
            [typeof(bool)] = true,
            [typeof(char)] = 'c',
            [typeof(int)] = 1,
            [typeof(uint)] = 1u,
            [typeof(long)] = 1L,
            [typeof(ulong)] = 1UL,
            [typeof(float)] = 1f,
            [typeof(double)] = 1d,
            [typeof(decimal)] = 1m,
            [typeof(string)] = "text",
            [typeof(object)] = "text",
            [typeof(char[])] = "text".ToCharArray(),
            [typeof(StringBuilder)] = builder,
            [typeof(ReadOnlyMemory<char>)] = "text".AsMemory(),
        };

        var tested = 0;
        foreach (var method in typeof(TextWriter).GetMethods().Where(m => m.Name is "Write" or "WriteLine" or "WriteAsync" or "WriteLineAsync"))
        {
            var parameters = method.GetParameters();
            // Spans cannot be passed through reflection; the format overloads all call the string one.
            if (parameters.Length != 1 && !(parameters.Length == 2 && parameters[1].ParameterType == typeof(CancellationToken))
                || !arguments.TryGetValue(parameters[0].ParameterType, out var argument))
            {
                continue;
            }

            var stream = new RecordingStream();
            var writer = new ConsoleStreamWriter(stream);
            var result = method.Invoke(writer, parameters.Length == 1 ? [argument] : [argument, CancellationToken.None]);
            if (result is Task task)
            {
                await task;
            }

            await Assert.That(stream.Writes).HasCount().EqualTo(1).Because(method.ToString()!);
            tested++;
        }

        await Assert.That(tested).IsGreaterThan(20);

        var spanStream = new RecordingStream();
        var spanWriter = new ConsoleStreamWriter(spanStream) { NewLine = "\n" };
        spanWriter.WriteLine("text".AsSpan());
        spanWriter.WriteLine("text".ToCharArray(), 1, 2);
        await Assert.That(string.Join("|", spanStream.Writes)).IsEqualTo("text\n|ex\n");
    }

    [Test]
    public async Task Cancelled_StringBuilder_Writes_Produce_No_Output()
    {
        var stream = new RecordingStream();
        var writer = new ConsoleStreamWriter(stream);
        var cancelled = new CancellationToken(canceled: true);

        await Assert.That(writer.WriteAsync(new StringBuilder("text"), cancelled).IsCanceled).IsTrue();
        await Assert.That(writer.WriteLineAsync(new StringBuilder("text"), cancelled).IsCanceled).IsTrue();
        await Assert.That(stream.Writes).IsEmpty();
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
