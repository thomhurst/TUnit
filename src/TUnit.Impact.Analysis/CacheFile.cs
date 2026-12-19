using System.Collections.Concurrent;
using System.Diagnostics;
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

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InProcessLocks = new(Repository.PathsComparer);

    /// <summary>
    /// Acquires an exclusive single-flight lock for <paramref name="lockPath"/> across both threads in this
    /// process and concurrent processes sharing the same cache directory (#8197).
    /// Because the OS releases file locks automatically on process exit or crash, a crashed writer cannot deadlock readers.
    /// </summary>
    internal static async Task<IDisposable> AcquireLockAsync(string lockPath, CancellationToken token = default)
    {
        var fullPath = Path.GetFullPath(lockPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var gate = InProcessLocks.GetOrAdd(fullPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            var delayMs = 25;
            long? unrecognizedSince = null;
            for (; ; )
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var stream = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None, 64, FileOptions.None);
                    try
                    {
                        stream.SetLength(0);
                        var stamp = System.Text.Encoding.UTF8.GetBytes($"{Environment.ProcessId}:{DateTime.UtcNow:O}\n");
                        stream.Write(stamp);
                        stream.Flush();
                    }
                    catch (IOException)
                    {
                        // Diagnostic stamp is best-effort; holding the exclusive FileStream is the lock.
                    }

                    return new LockHandle(gate, stream);
                }
                catch (IOException error) when (IsContention(error, fullPath))
                {
                    // Another process holds the lock: wait for it, however long its work takes.
                    unrecognizedSince = null;
                    await Task.Delay(delayMs, token);
                    delayMs = Math.Min(delayMs * 2, 250);
                }
                catch (IOException error) when (!IsPermanent(error, fullPath))
                {
                    // An error that is neither known contention nor known permanent: retry for a bounded time,
                    // then surface it so the caller's fallback runs instead of hanging.
                    unrecognizedSince ??= Stopwatch.GetTimestamp();
                    if (Stopwatch.GetElapsedTime(unrecognizedSince.Value) >= UnrecognizedErrorRetryWindow)
                    {
                        throw;
                    }

                    await Task.Delay(delayMs, token);
                    delayMs = Math.Min(delayMs * 2, 250);
                }
            }
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    // Bounds the wait on an I/O error that is not recognizably lock contention.
    internal static TimeSpan UnrecognizedErrorRetryWindow { get; set; } = TimeSpan.FromSeconds(30);

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION on Windows; EAGAIN/EWOULDBLOCK from flock on Linux and macOS.
    internal static bool IsContention(IOException error, string path)
    {
        if (IsPermanent(error, path))
        {
            return false;
        }

        var code = error.HResult;
        if (OperatingSystem.IsWindows())
        {
            code &= 0xFFFF;
            return code is 32 or 33;
        }

        return code is 11 or 35;
    }

    // A missing parent, an over-long path, or a directory where the lock file belongs never clears by waiting.
    // UnauthorizedAccessException is not caught at all, so an unwritable lock file fails at once.
    private static bool IsPermanent(IOException error, string path) =>
        error is DirectoryNotFoundException or PathTooLongException or FileNotFoundException or DriveNotFoundException ||
        Directory.Exists(path);

    private sealed class LockHandle(SemaphoreSlim gate, FileStream stream) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                stream.Dispose();
            }
            finally
            {
                gate.Release();
            }
        }
    }

    internal static bool IsValidEnvelope(ReadOnlySpan<byte> data)
    {
        var offset = Header.Length + SHA256.HashSizeInBytes;
        return data.Length > offset &&
            data.StartsWith(Header) &&
            SHA256.HashData(data[offset..]).AsSpan().SequenceEqual(data.Slice(Header.Length, SHA256.HashSizeInBytes));
    }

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

    internal static async Task PublishAsync(string temp, string path, CancellationToken token) =>
        await PublishAsync(temp, path, overwrite: true, token);

    /// <summary>
    /// Moves <paramref name="temp"/> to <paramref name="path"/> in one step. Without <paramref name="overwrite"/> an existing
    /// destination, including one another process publishes concurrently, is kept and the result is <c>false</c>.
    /// </summary>
    internal static async Task<bool> PublishAsync(string temp, string path, bool overwrite, CancellationToken token)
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
                    File.Move(temp, path, overwrite);
                    return true;
                }
                catch (IOException) when (!overwrite && File.Exists(path))
                {
                    return false;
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

    /// <summary>Publishes a validated cache envelope. Returns <c>false</c> when <paramref name="overwrite"/> is off and the entry exists.</summary>
    internal static async Task<bool> WriteRawAsync(string path, byte[] data, CancellationToken token = default, bool overwrite = true)
    {
        if (!IsValidEnvelope(data))
        {
            throw new InvalidDataException($"Invalid cache envelope for {Path.GetFileName(path)}.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temp, data, token);
            return await PublishAsync(temp, path, overwrite, token);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
