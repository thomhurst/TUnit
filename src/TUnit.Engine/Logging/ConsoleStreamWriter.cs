using System.Text;

namespace TUnit.Engine.Logging;

/// <summary>
/// Writes to an original console stream without a buffer or a lock of its own: every call is encoded
/// and sent in one stream write, so parallel callers cannot corrupt shared state or split a line.
/// <para>
/// A lock here can deadlock. On Unix, .NET 10 and earlier take the <c>Console.Out</c> lock inside each
/// console stream write, and <c>Console.WriteLine</c> already holds that lock when an intercepted
/// line reaches <see cref="ConsoleOutputSink"/>. The two would be taken in opposite orders.
/// </para>
/// </summary>
internal sealed class ConsoleStreamWriter(Stream stream) : TextWriter
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public override Encoding Encoding => Utf8;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var bytes = Utf8.GetBytes(value!);
        stream.Write(bytes, 0, bytes.Length);
    }

    public override void WriteLine(string? value) => Write(value + NewLine);

    // The base class writes the value and the new line separately for each of these.
    public override void WriteLine(bool value) => WriteLine(value ? bool.TrueString : bool.FalseString);

    public override void WriteLine(char value) => WriteLine(value.ToString());

    public override void WriteLine(int value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(uint value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(long value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(ulong value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(float value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(double value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(decimal value) => WriteLine(value.ToString(FormatProvider));

    public override void WriteLine(char[]? buffer) => WriteLine(new string(buffer));

    public override void WriteLine(char[] buffer, int index, int count) => WriteLine(new string(buffer, index, count));

#if NET
    public override void WriteLine(ReadOnlySpan<char> buffer) => WriteLine(new string(buffer));

    // The base class writes a StringBuilder one chunk at a time.
    public override void Write(StringBuilder? value) => Write(value?.ToString());

    public override void WriteLine(StringBuilder? value) => WriteLine(value?.ToString());

    public override Task WriteAsync(StringBuilder? value, CancellationToken cancellationToken = default)
        => cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : WriteAsync(value?.ToString());

    public override Task WriteLineAsync(StringBuilder? value, CancellationToken cancellationToken = default)
        => cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : WriteLineAsync(value?.ToString());
#endif
}
