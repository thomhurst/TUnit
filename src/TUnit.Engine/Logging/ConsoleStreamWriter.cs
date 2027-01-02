using System.Buffers;
using System.Text;

namespace TUnit.Engine.Logging;

/// <summary>
/// A stateless, lock-free <see cref="TextWriter"/> that encodes each write (including any trailing
/// newline) into a single buffer and issues one <see cref="Stream.Write(byte[], int, int)"/> call.
/// </summary>
/// <remarks>
/// Standard console streams may be written concurrently from parallel test threads (for example via
/// <see cref="ConsoleOutputSink"/> with <c>--output Detailed</c>). A plain <see cref="StreamWriter"/>
/// is not thread-safe and corrupts its shared internal buffer under concurrent writes, while
/// <see cref="TextWriter.Synchronized"/> can deadlock on Unix (.NET 10 and earlier) where
/// <c>UnixConsoleStream.Write</c> acquires the <c>Console.Out</c> lock internally (#8277).
/// Sending each complete line in a single stream write avoids both shared-buffer corruption and
/// cross-lock deadlocks.
/// </remarks>
internal sealed class ConsoleStreamWriter : TextWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Stream _stream;
    private readonly Encoding _encoding;

    public ConsoleStreamWriter(Stream stream, Encoding? encoding = null)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _encoding = encoding ?? Utf8NoBom;
    }

    public override Encoding Encoding => _encoding;

    public override void Write(char value) => WriteString(value.ToString(), appendNewLine: false);

    public override void Write(string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            WriteString(value, appendNewLine: false);
        }
    }

    public override void Write(char[]? buffer)
    {
        if (buffer is { Length: > 0 })
        {
            WriteChars(buffer, 0, buffer.Length, appendNewLine: false);
        }
    }

    public override void Write(char[] buffer, int index, int count) =>
        WriteChars(buffer, index, count, appendNewLine: false);

    public override void WriteLine() => WriteString(null, appendNewLine: true);

    public override void WriteLine(char value) => WriteString(value.ToString(), appendNewLine: true);

    public override void WriteLine(string? value) => WriteString(value, appendNewLine: true);

    public override void WriteLine(char[]? buffer)
    {
        if (buffer is null || buffer.Length == 0)
        {
            WriteString(null, appendNewLine: true);
        }
        else
        {
            WriteChars(buffer, 0, buffer.Length, appendNewLine: true);
        }
    }

    public override void WriteLine(char[] buffer, int index, int count) =>
        WriteChars(buffer, index, count, appendNewLine: true);

#if NET
    public override void Write(ReadOnlySpan<char> buffer)
    {
        if (!buffer.IsEmpty)
        {
            WriteSpan(buffer, appendNewLine: false);
        }
    }

    public override void WriteLine(ReadOnlySpan<char> buffer) =>
        WriteSpan(buffer, appendNewLine: true);

    public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        Write(buffer.Span);
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        WriteLine(buffer.Span);
        return Task.CompletedTask;
    }
#endif

    public override Task WriteAsync(char value)
    {
        Write(value);
        return Task.CompletedTask;
    }

    public override Task WriteAsync(string? value)
    {
        Write(value);
        return Task.CompletedTask;
    }

    public override Task WriteAsync(char[] buffer, int index, int count)
    {
        Write(buffer, index, count);
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync()
    {
        WriteLine();
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync(char value)
    {
        WriteLine(value);
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync(string? value)
    {
        WriteLine(value);
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync(char[] buffer, int index, int count)
    {
        WriteLine(buffer, index, count);
        return Task.CompletedTask;
    }

    public override void Flush() => _stream.Flush();

    public override Task FlushAsync() => _stream.FlushAsync();

    private void WriteString(string? value, bool appendNewLine)
    {
        var newLine = appendNewLine ? NewLine : string.Empty;
        var valueLen = value?.Length ?? 0;
        var totalChars = valueLen + newLine.Length;
        if (totalChars == 0)
        {
            return;
        }

        var maxBytes = _encoding.GetMaxByteCount(totalChars);
        var bytes = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var offset = 0;
            if (valueLen > 0)
            {
                offset = _encoding.GetBytes(value!, 0, valueLen, bytes, 0);
            }

            if (newLine.Length > 0)
            {
                offset += _encoding.GetBytes(newLine, 0, newLine.Length, bytes, offset);
            }

            _stream.Write(bytes, 0, offset);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private void WriteChars(char[] buffer, int index, int count, bool appendNewLine)
    {
        if (buffer is null)
        {
            throw new ArgumentNullException(nameof(buffer));
        }

        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        if (buffer.Length - index < count)
        {
            throw new ArgumentException("Offset and length were out of bounds for the array.");
        }

        var newLine = appendNewLine ? NewLine : string.Empty;
        var totalChars = count + newLine.Length;
        if (totalChars == 0)
        {
            return;
        }

        var maxBytes = _encoding.GetMaxByteCount(totalChars);
        var bytes = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var offset = 0;
            if (count > 0)
            {
                offset = _encoding.GetBytes(buffer, index, count, bytes, 0);
            }

            if (newLine.Length > 0)
            {
                offset += _encoding.GetBytes(newLine, 0, newLine.Length, bytes, offset);
            }

            _stream.Write(bytes, 0, offset);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

#if NET
    private void WriteSpan(ReadOnlySpan<char> buffer, bool appendNewLine)
    {
        var newLine = appendNewLine ? NewLine : string.Empty;
        var totalChars = buffer.Length + newLine.Length;
        if (totalChars == 0)
        {
            return;
        }

        var maxBytes = _encoding.GetMaxByteCount(totalChars);
        var bytes = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var offset = 0;
            if (!buffer.IsEmpty)
            {
                offset = _encoding.GetBytes(buffer, bytes);
            }

            if (newLine.Length > 0)
            {
                offset += _encoding.GetBytes(newLine.AsSpan(), bytes.AsSpan(offset));
            }

            _stream.Write(bytes, 0, offset);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }
#endif
}
