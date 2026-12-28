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
}
