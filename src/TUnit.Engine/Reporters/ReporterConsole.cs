using TUnit.Engine.Logging;

namespace TUnit.Engine.Reporters;

/// <summary>
/// Where reporter messages go. Reporters print when the session finishes, but Console.Out and
/// Console.Error are intercepted into per-session log sinks (StandardOutConsoleInterceptor and
/// StandardErrorConsoleInterceptor) that are gone by then, so anything written through them
/// never reaches the terminal (#8107). Reporters write to the original streams instead.
/// <para>
/// The interceptors create those writers synchronized, so overlapping MTP sessions that
/// finish at the same time do not race on the underlying stream buffers.
/// </para>
/// </summary>
internal static class ReporterConsole
{
    internal static TextWriter Out => StandardOutConsoleInterceptor.DefaultOut;

    internal static TextWriter Error => StandardErrorConsoleInterceptor.DefaultError;
}
