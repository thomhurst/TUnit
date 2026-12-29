using TUnit.Core.Logging;
using TUnit.Engine.Logging;

namespace TUnit.UnitTests;

/// <summary>
/// Console output that belongs to no context must reach the original stream when no log sink is
/// left to receive it, for example reporter messages printed after the session has closed (#8107).
/// </summary>
[NotInParallel]
public class ConsoleInterceptorFallbackTests
{
    // The most recently started request receives context-free output, so this stands in for the
    // process-wide sinks without touching those of the session that is running these tests.
    private readonly TUnitLoggerFactory.SinkCollection _contextFreeSinks = new();
    private readonly TestInterceptor _interceptor = new();

    [Before(Test)]
    public void SetUp() => _contextFreeSinks.BeginRequest();

    [After(Test)]
    public void TearDown() => _contextFreeSinks.EndRequest();

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Context_Free_Output_Without_Sinks_Reaches_The_Original_Stream(bool async)
    {
        await RunWithoutContext(() => WriteLine("message", async));

        await Assert.That(_interceptor.Original.ToString()).IsEqualTo("message\n");
    }

    [Test]
    public async Task Context_Free_Partial_Writes_Without_Sinks_Reach_The_Original_Stream_Unchanged()
    {
        await RunWithoutContext(async () =>
        {
            _interceptor.Write("pre");
            _interceptor.Flush();
            _interceptor.Write('f');
            await _interceptor.FlushAsync();
            _interceptor.Write("ix".ToCharArray());
            _interceptor.WriteLine(" suffix");
            _interceptor.WriteLine();
            _interceptor.WriteLine(string.Empty);
            // Never flushed or terminated, as in a ProcessExit handler.
            _interceptor.Write("end");
        });

        await Assert.That(_interceptor.Original.ToString()).IsEqualTo("prefix suffix\n\n\nend");
    }

    [Test]
    public async Task Text_Buffered_While_A_Sink_Was_Registered_Comes_First()
    {
        TUnitLoggerFactory.SinkCollection.Add(new RecordingSink(), _contextFreeSinks);

        await RunWithoutContext(() =>
        {
            _interceptor.Write("before ");
            _contextFreeSinks.Drain();
            return WriteLine("after", async: false);
        });

        await Assert.That(_interceptor.Original.ToString()).IsEqualTo("before after\n");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Context_Free_Output_With_A_Sink_Goes_Only_To_The_Sink(bool async)
    {
        var sink = new RecordingSink();
        TUnitLoggerFactory.SinkCollection.Add(sink, _contextFreeSinks);

        await RunWithoutContext(() => WriteLine("message", async));

        await Assert.That(sink.Messages).IsEquivalentTo(["message"]);
        await Assert.That(_interceptor.Original.ToString()).IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Output_Of_A_Context_Without_Sinks_Does_Not_Reach_The_Original_Stream(bool async)
    {
        await RunWithoutContext(() =>
        {
            // A context whose session has closed keeps its own, now empty, sinks.
            BeforeTestDiscoveryContext.Current = new BeforeTestDiscoveryContext
            {
                TestFilter = null,
                LogSinks = new TUnitLoggerFactory.SinkCollection(),
            };

            return WriteLine("message", async);
        });

        await Assert.That(_interceptor.Original.ToString()).IsEmpty();
    }

    private async Task WriteLine(string message, bool async)
    {
        if (async)
        {
            await _interceptor.WriteLineAsync(message);
        }
        else
        {
            _interceptor.WriteLine(message);
        }
    }

    private static Task RunWithoutContext(Func<Task> action)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(action);
        }
    }

    private sealed class TestInterceptor : OptimizedConsoleInterceptor
    {
        private readonly ConsoleLineBuffer _lineBuffer = new();

        public StringWriter Original { get; } = new() { NewLine = "\n" };

        protected override LogLevel SinkLogLevel => LogLevel.Information;

        protected override ConsoleLineBuffer GetLineBuffer() => _lineBuffer;

        private protected override TextWriter GetOriginalOut() => Original;

        private protected override void ResetDefault()
        {
        }
    }

    private sealed class RecordingSink : ILogSink
    {
        public List<string> Messages { get; } = [];

        public bool IsEnabled(LogLevel level) => true;

        public void Log(LogLevel level, string message, Exception? exception, Context? context) => Messages.Add(message);

        public ValueTask LogAsync(LogLevel level, string message, Exception? exception, Context? context)
        {
            Log(level, message, exception, context);
            return ValueTask.CompletedTask;
        }
    }
}
