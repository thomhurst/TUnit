using TUnit.Engine.Logging;

namespace TUnit.Engine.Reporters;

/// <summary>
/// Where reporter messages go. Reporters print when the session finishes, but Console.Out and
/// Console.Error are intercepted into per-session log sinks (StandardOutConsoleInterceptor and
/// StandardErrorConsoleInterceptor) that are gone by then, so anything written through them
/// never reaches the terminal (#8107). Reporters write to the original streams instead.
/// <para>
/// The returned writers are synchronized: the defaults are process-wide shared
/// <c>StreamWriter</c>s, and overlapping MTP sessions can finish at the same time, so
/// concurrent reporter writes must not race on the underlying stream buffers.
/// </para>
/// </summary>
internal static class ReporterConsole
{
    private static readonly TextWriter OutWriter = TextWriter.Synchronized(StandardOutConsoleInterceptor.DefaultOut);
    private static readonly TextWriter ErrorWriter = TextWriter.Synchronized(StandardErrorConsoleInterceptor.DefaultError);

    internal static TextWriter Out => OutWriter;

    internal static TextWriter Error => ErrorWriter;
}
