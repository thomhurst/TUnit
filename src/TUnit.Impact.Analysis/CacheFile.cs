using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace TUnit.ImpactAnalysis;

// Only for trusted local cache entries. The digest detects truncation and bit rot,
// not a malicious writer. CI imports are positive evidence only.
internal static class CacheFile
{
    internal static string? ConfiguredDirectory(string root, string? location) =>
        string.IsNullOrEmpty(location) ? null : Path.GetFullPath(Path.Combine(location, Digest(root)), root);

    private static ReadOnlySpan<byte> Header => "TUnitImpact02"u8;

    internal static async Task<T?> ReadAsync<T>(string path, CancellationToken token = default) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var data = new byte[checked((int)file.Length)];
            await file.ReadExactlyAsync(data, token);
            var offset = Header.Length + SHA256.HashSizeInBytes;
            if (data.Length <= offset || !data.AsSpan().StartsWith(Header) ||
                !SHA256.HashData(data.AsSpan(offset)).AsSpan().SequenceEqual(data.AsSpan(Header.Length, SHA256.HashSizeInBytes)))
            {
                throw new InvalidDataException("Invalid version or checksum");
            }

            using var input = new MemoryStream(data, offset, data.Length - offset);
            using var stream = new BrotliStream(input, CompressionMode.Decompress);
            return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Ignoring unusable cache entry {Path.GetFileName(path)}. {error.Message}");
            return null;
        }
    }

    internal static async Task WriteAsync<T>(string path, T value, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using var output = new MemoryStream();
            output.Write(Header);
            output.Write(new byte[SHA256.HashSizeInBytes]);
            await using (var stream = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                await JsonSerializer.SerializeAsync(stream, value, cancellationToken: token);
            }

            var data = output.ToArray();
            SHA256.HashData(data.AsSpan(Header.Length + SHA256.HashSizeInBytes), data.AsSpan(Header.Length, SHA256.HashSizeInBytes));
            await File.WriteAllBytesAsync(temp, data, token);
            await PublishAsync(temp, path, token);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static readonly SemaphoreSlim Publication = new(1, 1);

    internal static async Task PublishAsync(string temp, string path, CancellationToken token)
    {
        // Windows can transiently deny replacement during a concurrent rename,
        // including from another Impact worker. Keep serialization outside the gate.
        await Publication.WaitAsync(token);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temp, path, true);
                    return;
                }
                catch (Exception error) when (OperatingSystem.IsWindows() && attempt < 7 &&
                    (error is UnauthorizedAccessException || error is IOException && (error.HResult & 0xffff) is 32 or 33))
                {
                    await Task.Delay(10 << attempt, token);
                }
            }
        }
        finally
        {
            Publication.Release();
        }
    }

    public static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
