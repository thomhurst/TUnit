using TUnit.Engine.Logging;
using TUnit.Engine.Reporters;

namespace TUnit.UnitTests;

public class ReporterConsoleTests
{
    // TextWriter.Synchronized returns its argument only when that argument is already synchronized.
    [Test]
    public async Task Default_Streams_Are_Synchronized()
    {
        await Assert.That(TextWriter.Synchronized(StandardOutConsoleInterceptor.DefaultOut))
            .IsSameReferenceAs(StandardOutConsoleInterceptor.DefaultOut);
        await Assert.That(TextWriter.Synchronized(StandardErrorConsoleInterceptor.DefaultError))
            .IsSameReferenceAs(StandardErrorConsoleInterceptor.DefaultError);
    }

    // The console sink writes to the same defaults. Separate wrappers would not share a lock.
    [Test]
    public async Task Reporters_Share_The_Writers_The_Console_Sink_Uses()
    {
        await Assert.That(ReporterConsole.Out).IsSameReferenceAs(StandardOutConsoleInterceptor.DefaultOut);
        await Assert.That(ReporterConsole.Error).IsSameReferenceAs(StandardErrorConsoleInterceptor.DefaultError);
    }
}
