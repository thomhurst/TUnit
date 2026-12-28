namespace TUnit.Core.Logging;

/// <summary>
/// Internal helper for routing log messages to all registered sinks.
/// </summary>
internal static class LogSinkRouter
{
    // Use a TextWriter that bypasses any console interceptor to avoid recursion.
    // Console.OpenStandardError() returns the raw stderr stream, unaffected by Console.SetError().
    private static readonly TextWriter SafeStdErr = TextWriter.Synchronized(
        new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });

    /// <summary>
    /// Routes the message to the sinks of <paramref name="context"/>.
    /// </summary>
    /// <returns><c>false</c> when no sinks are registered, so nothing received the message.</returns>
    public static bool RouteToSinks(LogLevel level, string message, Exception? exception, Context? context, bool fromConsole = false)
    {
        var sinks = TUnitLoggerFactory.GetSinks(fromConsole && context is GlobalContext ? null : context);
        if (sinks.Length == 0)
        {
            return false;
        }

        foreach (var sink in sinks)
        {
            if (!sink.IsEnabled(level))
            {
                continue;
            }

            try
            {
                sink.Log(level, message, exception, context);
            }
            catch (Exception ex)
            {
                // Write directly to raw stderr to avoid recursion through console interceptors
                SafeStdErr.WriteLine(
                    $"[TUnit] Log sink {sink.GetType().Name} failed: {ex.Message}");
            }
        }

        return true;
    }

    /// <inheritdoc cref="RouteToSinks"/>
    public static async ValueTask<bool> RouteToSinksAsync(LogLevel level, string message, Exception? exception, Context? context, bool fromConsole = false)
    {
        var sinks = TUnitLoggerFactory.GetSinks(fromConsole && context is GlobalContext ? null : context);
        if (sinks.Length == 0)
        {
            return false;
        }

        foreach (var sink in sinks)
        {
            if (!sink.IsEnabled(level))
            {
                continue;
            }

            try
            {
                await sink.LogAsync(level, message, exception, context).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Write directly to raw stderr to avoid recursion through console interceptors
                await SafeStdErr.WriteLineAsync(
                    $"[TUnit] Log sink {sink.GetType().Name} failed: {ex.Message}").ConfigureAwait(false);
            }
        }

        return true;
    }
}
