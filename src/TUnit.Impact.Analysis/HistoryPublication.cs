using System.Buffers.Binary;

namespace TUnit.ImpactAnalysis;

// Project and repository validations compare timestamps across scopes. Keep one
// clock for both and hold its exclusive handle until the snapshot is published.
internal sealed class HistoryPublication : IDisposable
{
    private readonly FileStream _clock;
    internal DateTimeOffset Timestamp { get; }

    private HistoryPublication(FileStream clock, DateTimeOffset timestamp)
    {
        _clock = clock;
        Timestamp = timestamp;
    }

    public void Dispose() => _clock.Dispose();

    internal static async Task<HistoryPublication> AcquireAsync(string root, TimeProvider time, CancellationToken token)
    {
        // Keep the file in place. Unlinking it could let two writers lock different files.
        var path = Path.Combine(root, "history", "publication.clock");
        FileStream clock;
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                clock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException) when (attempt < 600 && File.Exists(path))
            {
                await Task.Delay(100, token);
            }
        }

        try
        {
            // Reserve a strictly increasing timestamp even on coarse or adjusted clocks.
            var ticks = new byte[sizeof(long)];
            if (clock.Length != 0)
            {
                await clock.ReadExactlyAsync(ticks, token);
                clock.Position = 0;
            }

            var next = Math.Max(time.GetUtcNow().UtcTicks, BinaryPrimitives.ReadInt64LittleEndian(ticks) + 1);
            BinaryPrimitives.WriteInt64LittleEndian(ticks, next);
            await clock.WriteAsync(ticks, token);
            await clock.FlushAsync(token);
            return new HistoryPublication(clock, new DateTimeOffset(next, TimeSpan.Zero));
        }
        catch
        {
            clock.Dispose();
            throw;
        }
    }
}
