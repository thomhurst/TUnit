using System.Text;
using TUnit.Core;
using TUnit.Core.Logging;

#pragma warning disable CS8765 // Nullability of type of parameter doesn't match overridden member (possibly because of nullability attributes).

namespace TUnit.Engine.Logging;

/// <summary>
/// Console interceptor that captures output and routes it to registered sinks.
/// While a session is running, the interceptor itself doesn't write anywhere - it only routes to sinks:
/// - TestOutputSink: accumulates to Context.OutputWriter/ErrorOutputWriter
/// - ConsoleOutputSink: writes to actual console
/// - RealTimeOutputSink: streams to IDEs
/// Output that belongs to no context and has no sink to go to, such as reporter messages printed after
/// the session has closed, passes straight through to the original console stream (#8107).
/// </summary>
internal abstract class OptimizedConsoleInterceptor : TextWriter
{
    public override Encoding Encoding => Encoding.UTF8;

    /// <summary>
    /// Gets the log level to use when routing console output to sinks.
    /// </summary>
    protected abstract LogLevel SinkLogLevel { get; }

    /// <summary>
    /// Gets the line buffer from the current context.
    /// This ensures each test has its own buffer, preventing output mixing between parallel tests.
    /// Locking is handled internally by <see cref="ConsoleLineBuffer"/> using the efficient Lock type.
    /// </summary>
    protected abstract ConsoleLineBuffer GetLineBuffer();

    /// <summary>
    /// Returns the current context's line buffer and marks the context as having captured
    /// console output, so TestCoordinator can skip the FlushAsync state machines when nothing
    /// was written. Called from write paths only.
    /// </summary>
    private ConsoleLineBuffer GetLineBufferForWrite()
    {
        Context.Current.MarkConsoleOutputCaptured();
        return GetLineBuffer();
    }

    /// <summary>
    /// Whether output written now belongs to no context and has no sink to go to. Late output from a
    /// finished test or session still has a context, so it never leaks into the console.
    /// </summary>
    // Outside an execution scope Context.Current is the process-wide global context.
    private static bool IsUnowned => Context.Current is GlobalContext && TUnitLoggerFactory.GetSinks().Length == 0;

    /// <summary>
    /// Writes to the original stream, bypassing the line buffer and the sinks.
    /// </summary>
    private void WriteToOriginalOut(string? value, bool newLine = false)
    {
        // Text buffered while a sink was still registered comes first.
        value = GetLineBuffer().AppendAndDrain(value);

        if (newLine)
        {
            GetOriginalOut().WriteLine(value);
        }
        else
        {
            GetOriginalOut().Write(value);
        }
    }

    private protected abstract TextWriter GetOriginalOut();

    private protected abstract void ResetDefault();

    /// <summary>
    /// Routes the message to registered log sinks.
    /// </summary>
    private void RouteToSinks(string? message)
    {
        if (message is not null && message.Length > 0)
        {
            // Outside an execution scope Context.Current is the process-wide global context.
            LogSinkRouter.RouteToSinks(SinkLogLevel, message, null, Context.Current, fromConsole: true);
        }
    }

    /// <summary>
    /// Routes the message to registered log sinks asynchronously.
    /// </summary>
    private async ValueTask RouteToSinksAsync(string? message)
    {
        if (message is not null && message.Length > 0)
        {
            await LogSinkRouter.RouteToSinksAsync(SinkLogLevel, message, null, Context.Current, fromConsole: true).ConfigureAwait(false);
        }
    }

#if NET
    public override ValueTask DisposeAsync()
    {
        // ResetDefault is intentionally a no-op for Standard{Out,Error}ConsoleInterceptor
        // (#6001): under MTP server mode the interceptor is installed exactly once for the
        // process and must outlive any individual session's disposal.
        ResetDefault();
        return ValueTask.CompletedTask;
    }
#endif

    public override void Flush()
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(null);
            return;
        }

        var content = GetLineBuffer().FlushIfNonEmpty();
        if (content != null)
        {
            RouteToSinks(content);
        }
    }

    public override async Task FlushAsync()
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(null);
            return;
        }

        var content = GetLineBuffer().FlushIfNonEmpty();
        if (content != null)
        {
            await RouteToSinksAsync(content).ConfigureAwait(false);
        }
    }

    // Write methods - buffer partial writes until we get a complete line
    public override void Write(bool value) => Write(value.ToString());
    public override void Write(char value)
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(value.ToString());
            return;
        }

        GetLineBufferForWrite().Append(value);
    }
    public override void Write(char[]? buffer)
    {
        if (buffer != null)
        {
            Write(buffer, 0, buffer.Length);
        }
    }
    public override void Write(decimal value) => Write(value.ToString());
    public override void Write(double value) => Write(value.ToString());
    public override void Write(int value) => Write(value.ToString());
    public override void Write(long value) => Write(value.ToString());
    public override void Write(object? value) => Write(value?.ToString() ?? string.Empty);
    public override void Write(float value) => Write(value.ToString());
    public override void Write(string? value)
    {
        if (value == null) return;
        if (IsUnowned)
        {
            WriteToOriginalOut(value);
            return;
        }

        GetLineBufferForWrite().Append(value);
    }
    public override void Write(uint value) => Write(value.ToString());
    public override void Write(ulong value) => Write(value.ToString());
    public override void Write(char[] buffer, int index, int count)
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(new string(buffer, index, count));
            return;
        }

        GetLineBufferForWrite().Append(buffer, index, count);
    }
    public override void Write(string format, object? arg0) => Write(string.Format(format, arg0));
    public override void Write(string format, object? arg0, object? arg1) => Write(string.Format(format, arg0, arg1));
    public override void Write(string format, object? arg0, object? arg1, object? arg2) => Write(string.Format(format, arg0, arg1, arg2));
    public override void Write(string format, params object?[] arg) => Write(string.Format(format, arg));

    // WriteLine methods - flush buffer and route complete line to sinks
    public override void WriteLine()
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(null, newLine: true);
            return;
        }

        RouteToSinks(GetLineBufferForWrite().Drain());
    }

    public override void WriteLine(bool value) => WriteLine(value.ToString());
    public override void WriteLine(char value) => WriteLine(value.ToString());
    public override void WriteLine(char[]? buffer) => WriteLine(buffer != null ? new string(buffer) : string.Empty);
    public override void WriteLine(char[] buffer, int index, int count) => WriteLine(new string(buffer, index, count));
    public override void WriteLine(decimal value) => WriteLine(value.ToString());
    public override void WriteLine(double value) => WriteLine(value.ToString());
    public override void WriteLine(int value) => WriteLine(value.ToString());
    public override void WriteLine(long value) => WriteLine(value.ToString());
    public override void WriteLine(object? value) => WriteLine(value?.ToString() ?? string.Empty);
    public override void WriteLine(float value) => WriteLine(value.ToString());

    public override void WriteLine(string? value)
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(value, newLine: true);
            return;
        }

        // Prepend any buffered content
        value = GetLineBufferForWrite().AppendAndDrain(value);
        RouteToSinks(value);
    }

    public override void WriteLine(uint value) => WriteLine(value.ToString());
    public override void WriteLine(ulong value) => WriteLine(value.ToString());
    public override void WriteLine(string format, object? arg0) => WriteLine(string.Format(format, arg0));
    public override void WriteLine(string format, object? arg0, object? arg1) => WriteLine(string.Format(format, arg0, arg1));
    public override void WriteLine(string format, object? arg0, object? arg1, object? arg2) => WriteLine(string.Format(format, arg0, arg1, arg2));
    public override void WriteLine(string format, params object?[] arg) => WriteLine(string.Format(format, arg));

    // Async methods
    public override Task WriteLineAsync() => WriteLineAsync(string.Empty);
    public override Task WriteAsync(char value) { Write(value); return Task.CompletedTask; }
    public override Task WriteAsync(char[] buffer, int index, int count) { Write(buffer, index, count); return Task.CompletedTask; }
    public override Task WriteAsync(string? value) { Write(value); return Task.CompletedTask; }

    public override async Task WriteLineAsync(char value)
    {
        await WriteLineAsync(value.ToString()).ConfigureAwait(false);
    }

    public override async Task WriteLineAsync(char[] buffer, int index, int count)
    {
        await WriteLineAsync(new string(buffer, index, count)).ConfigureAwait(false);
    }

    public override async Task WriteLineAsync(string? value)
    {
        if (IsUnowned)
        {
            WriteToOriginalOut(value, newLine: true);
            return;
        }

        value = GetLineBufferForWrite().AppendAndDrain(value);
        await RouteToSinksAsync(value).ConfigureAwait(false);
    }

#if NET
    // StringBuilder overrides intentionally omitted — base TextWriter iterates chunks
    // via GetChunks() and calls Write(ReadOnlySpan<char>) per chunk, avoiding ToString()
    // which races with concurrent StringBuilder mutation (see #5411).
    public override void Write(ReadOnlySpan<char> buffer) => Write(new string(buffer));
    public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = new())
        => WriteAsync(new string(buffer.Span));
    public override void WriteLine(ReadOnlySpan<char> buffer) => WriteLine(new string(buffer));
    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = new())
        => WriteLineAsync(new string(buffer.Span));
#endif

    public override IFormatProvider FormatProvider => GetOriginalOut().FormatProvider;

    public override string NewLine
    {
        get => GetOriginalOut().NewLine;
        set => GetOriginalOut().NewLine = value;
    }

    public override void Close()
    {
        Flush();
        // ResetDefault is a no-op for Standard{Out,Error}ConsoleInterceptor under
        // MTP server mode — see DisposeAsync above and the subclass overrides.
        ResetDefault();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Flush();
        }
        base.Dispose(disposing);
    }
}
