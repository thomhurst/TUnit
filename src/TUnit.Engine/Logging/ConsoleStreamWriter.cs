using System.Buffers;
using System.Runtime.InteropServices;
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
    private int _pendingHighSurrogate;

    public ConsoleStreamWriter(Stream stream, Encoding? encoding = null)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _encoding = encoding ?? Utf8NoBom;
    }

    /// <summary>
    /// Wraps a standard console stream on Unix runtimes earlier than .NET 10 so multi-chunk native
    /// writes larger than <c>PIPE_BUF</c> are serialized under the <see cref="Console.Out"/> lock
    /// (matching .NET 10+'s runtime locking without introducing a second lock that could invert lock
    /// order with <c>ConsolePal</c>).
    /// </summary>
    internal static Stream WrapStandardStream(Stream stream) =>
        !RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && Environment.Version.Major < 10
            ? new ConsoleOutLockedStream(stream)
            : stream;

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

    public override void Flush()
    {
        var pending = (char)Interlocked.Exchange(ref _pendingHighSurrogate, 0);
        if (pending != '\0')
        {
            WriteRawChars([pending], 0, 1, string.Empty);
        }

        _stream.Flush();
    }

    public override Task FlushAsync()
    {
        Flush();
        return _stream.FlushAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Flush();
        }

        base.Dispose(disposing);
    }

    private void WriteString(string? value, bool appendNewLine)
    {
        var valueLen = value?.Length ?? 0;
        var newLine = appendNewLine ? NewLine : string.Empty;
        if (valueLen == 0 && newLine.Length == 0)
        {
            return;
        }

        // Defer a trailing high surrogate on partial writes (including WriteLine when NewLine is
        // empty) so a low surrogate in the next sequential write—even after a thread switch—encodes
        // as a single valid UTF-8 code point rather than U+FFFD (#8277).
        var deferTrailing = newLine.Length == 0 && valueLen > 0 && char.IsHighSurrogate(value![valueLen - 1]);
        var trailing = deferTrailing ? value![valueLen - 1] : '\0';
        if (deferTrailing)
        {
            valueLen--;
        }

        var pending = (char)Interlocked.Exchange(ref _pendingHighSurrogate, trailing);

        var prefixLen = pending != '\0' ? 1 : 0;
        var totalChars = prefixLen + valueLen + newLine.Length;
        if (totalChars == 0)
        {
            return;
        }

        if (prefixLen == 0)
        {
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
        else
        {
            var chars = ArrayPool<char>.Shared.Rent(prefixLen + valueLen);
            try
            {
                chars[0] = pending;
                if (valueLen > 0)
                {
                    value!.CopyTo(0, chars, 1, valueLen);
                }

                WriteRawChars(chars, 0, prefixLen + valueLen, newLine);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(chars);
            }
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
        if (count == 0 && newLine.Length == 0)
        {
            return;
        }

        var deferTrailing = newLine.Length == 0 && count > 0 && char.IsHighSurrogate(buffer[index + count - 1]);
        var trailing = deferTrailing ? buffer[index + count - 1] : '\0';
        if (deferTrailing)
        {
            count--;
        }

        var pending = (char)Interlocked.Exchange(ref _pendingHighSurrogate, trailing);

        var prefixLen = pending != '\0' ? 1 : 0;
        if (prefixLen + count + newLine.Length == 0)
        {
            return;
        }

        if (prefixLen == 0)
        {
            WriteRawChars(buffer, index, count, newLine);
        }
        else
        {
            var chars = ArrayPool<char>.Shared.Rent(prefixLen + count);
            try
            {
                chars[0] = pending;
                if (count > 0)
                {
                    Array.Copy(buffer, index, chars, 1, count);
                }

                WriteRawChars(chars, 0, prefixLen + count, newLine);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(chars);
            }
        }
    }

    private void WriteRawChars(char[] chars, int index, int count, string newLine)
    {
        var maxBytes = _encoding.GetMaxByteCount(count + newLine.Length);
        var bytes = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var offset = 0;
            if (count > 0)
            {
                offset = _encoding.GetBytes(chars, index, count, bytes, 0);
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
        if (buffer.IsEmpty && newLine.Length == 0)
        {
            return;
        }

        var deferTrailing = newLine.Length == 0 && !buffer.IsEmpty && char.IsHighSurrogate(buffer[^1]);
        var trailing = deferTrailing ? buffer[^1] : '\0';
        if (deferTrailing)
        {
            buffer = buffer[..^1];
        }

        var pending = (char)Interlocked.Exchange(ref _pendingHighSurrogate, trailing);

        var prefixLen = pending != '\0' ? 1 : 0;
        var totalChars = prefixLen + buffer.Length + newLine.Length;
        if (totalChars == 0)
        {
            return;
        }

        if (prefixLen == 0)
        {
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
        else
        {
            var chars = ArrayPool<char>.Shared.Rent(prefixLen + buffer.Length);
            try
            {
                chars[0] = pending;
                buffer.CopyTo(chars.AsSpan(1));
                WriteRawChars(chars, 0, prefixLen + buffer.Length, newLine);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(chars);
            }
        }
    }
#endif

    /// <summary>
    /// Serializes writes to an underlying stream under <see cref="Console.Out"/> so multi-chunk
    /// native writes on Unix runtimes earlier than .NET 10 cannot interleave across <c>PIPE_BUF</c>
    /// boundaries while avoiding a separate lock that could invert lock order with <c>ConsolePal</c>.
    /// </summary>
    internal sealed class ConsoleOutLockedStream(Stream inner) : Stream
    {
        private readonly Stream _inner = inner ?? throw new ArgumentNullException(nameof(inner));

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush()
        {
            lock (Console.Out)
            {
                _inner.Flush();
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (Console.Out)
            {
                _inner.Write(buffer, offset, count);
            }
        }

#if NET
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (Console.Out)
            {
                _inner.Write(buffer);
            }
        }
#endif

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
    }
}
