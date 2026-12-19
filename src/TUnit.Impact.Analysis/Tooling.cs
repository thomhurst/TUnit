using System.IO.Compression;
using System.Text.Json;
using System.Threading.Channels;
using TUnit.Engine.ImpactData;

namespace TUnit.ImpactAnalysis;

internal static class Tooling
{
    internal static Func<FileSystemEventArgs, bool> WatchFilter(string root, string? cacheLocation)
    {
        var cache = CacheFile.ConfiguredDirectory(root, cacheLocation);
        var parent = cache == null ? null : Path.GetDirectoryName(cache);
        var prefix = cache + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        bool IsInput(string fullPath)
        {
            // Creating the cache can also raise an event for its parent. Only exclude descendants
            // of this checkout's cache, since the configured location could be the repository itself.
            if (cache != null && (Repository.PathsComparer.Equals(fullPath, parent) ||
                Repository.PathsComparer.Equals(fullPath, cache) ||
                fullPath.StartsWith(prefix, comparison)))
            {
                return false;
            }

            var path = Path.GetRelativePath(root, fullPath);
            return !path.Split(Path.DirectorySeparatorChar).Any(part => part is ".git" or "obj" or "bin" or "TestResults");
        }

        return change => IsInput(change.FullPath) ||
            change is RenamedEventArgs { OldName: not null } rename && IsInput(rename.OldFullPath);
    }

    internal static async Task<int> WatchAsync(ImpactRequest request, CancellationToken token)
    {
        var root = (await Repository.GitAsync(".", "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n');
        var signal = Channel.CreateBounded<bool>(1);
        using var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true };
        var shouldRefresh = WatchFilter(root, Environment.GetEnvironmentVariable("TUNIT_IMPACT_CACHE"));
        void Change(object sender, FileSystemEventArgs change)
        {
            if (shouldRefresh(change))
            {
                signal.Writer.TryWrite(true);
            }
        }

        watcher.Created += Change;
        watcher.Deleted += Change;
        watcher.Changed += Change;
        watcher.Renamed += Change;
        watcher.Error += (_, _) => signal.Writer.TryWrite(true);
        watcher.EnableRaisingEvents = true;
        var git = (await Repository.GitAsync(root, "rev-parse", "--absolute-git-dir")).TrimEnd('\r', '\n');
        var common = (await Repository.GitAsync(root, "rev-parse", "--path-format=absolute", "--git-common-dir")).TrimEnd('\r', '\n');
        using var head = Observe(git, "HEAD");
        using var packed = Observe(common, "packed-refs");
        using var refs = Observe(Path.Combine(common, "refs"), "*", true);

        FileSystemWatcher Observe(string directory, string filter, bool recursive = false)
        {
            var changes = new FileSystemWatcher(directory, filter) { IncludeSubdirectories = recursive };
            void Refresh(object sender, FileSystemEventArgs change) => signal.Writer.TryWrite(true);
            changes.Changed += Refresh;
            changes.Created += Refresh;
            changes.Deleted += Refresh;
            changes.Renamed += Refresh;
            changes.Error += (_, _) => signal.Writer.TryWrite(true);
            changes.EnableRaisingEvents = true;
            return changes;
        }

        signal.Writer.TryWrite(true);
        await foreach (var _ in signal.Reader.ReadAllAsync(token))
        {
            var exit = await (request with { Action = "explain" }).RunAsync(token, worker: typeof(Tooling).Assembly.Location);
            if (exit != 0)
            {
                Console.Error.WriteLine($"Impact refresh exited {exit}.");
            }
        }

        return 0;
    }

    internal static async Task InitAsync()
    {
        var ignore = InitialIgnore(Directory.GetCurrentDirectory());
        await using var file = new FileStream(ImpactConfig.FileName, FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(file, new { version = 1, minimumVerifiedRuns = 0, retentionDays = 30,
            ignore, components = new Dictionary<string, Component>(), deployments = new Dictionary<string, string[]>() },
            new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"Created {ImpactConfig.FileName}.");
        // Without these, every documentation or agent-instruction edit selects the whole repository.
        Console.WriteLine($"Ignoring {string.Join(", ", ignore)}. Remove any path that tests read at run time, or declare it with [CoversFiles].");
    }

    // Folders that hold documentation, a website or editor and agent settings. An ignore glob only drops
    // files that no project input, component glob or test declaration claims, so a packed README still
    // selects its project. CI configuration is left out: a workflow change usually needs the full suite.
    private static readonly string[] IgnoreCandidates = ["docs", "website", ".agents", ".claude", ".codex", ".cursor", ".idea", ".vscode"];

    internal static string[] InitialIgnore(string root) =>
        IgnoreCandidates.Where(name => Directory.Exists(Path.Combine(root, name))).Select(name => name + "/**")
            .Append("**/*.md").ToArray();

    internal static void Expire(string dataRoot, int days)
    {
        var threshold = DateTime.UtcNow.AddDays(-days);
        foreach (var file in Entries(dataRoot).Where(f => f.LastWriteTimeUtc < threshold))
        {
            file.Delete();
        }
    }

    private static IEnumerable<FileInfo> Entries(string path) =>
        Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*.bin", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }) : [];

    internal static async Task CacheAsync(string command, string? file, TestIndex index, string root,
        ProjectInfo[] projects, CancellationToken token)
    {
        var entries = Entries(root).ToList();
        switch (command)
        {
            case "stats":
                Console.WriteLine($"{entries.Count} entries, {entries.Sum(f => f.Length)} bytes in {root}");
                break;
            case "clear":
                foreach (var entry in entries)
                {
                    entry.Delete();
                }

                Console.WriteLine($"Cleared {entries.Count} cache entries. Validation history retained.");
                break;
            case "export" when file != null:
                var records = new Dictionary<string, Dictionary<string, string[]>>();
                foreach (var p in projects.Where(p => p.IsTest))
                {
                    var recording = await CacheFile.ReadAsync<Recorder.Recording>(
                        Path.Combine(index.DirectoryFor(p), "observations.bin"), token);
                    if (recording != null)
                    {
                        records[p.Path] = recording.Hits;
                    }
                }

                // Export portable semantic call indexes (symbols-*.bin) alongside recordings (#8200).
                var semanticIndexes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                if (Directory.Exists(root))
                {
                    foreach (var symbolFile in Directory.EnumerateFiles(root, "symbols-*.bin", SearchOption.TopDirectoryOnly))
                    {
                        byte[] bytes;
                        try
                        {
                            bytes = await File.ReadAllBytesAsync(symbolFile, token);
                        }
                        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                        {
                            // A concurrent clear or expiry removed the entry after enumeration. Export the rest.
                            continue;
                        }

                        if (CacheFile.IsValidEnvelope(bytes))
                        {
                            semanticIndexes[Path.GetFileName(symbolFile)] = bytes;
                        }
                    }
                }

                var temp = file + "." + Guid.NewGuid().ToString("N");
                try
                {
                    await using (var stream = File.Create(temp))
                    await using (var compressed = new BrotliStream(stream, CompressionLevel.Fastest))
                    {
                        await JsonSerializer.SerializeAsync(compressed, new Exchange(1, records, semanticIndexes.Count > 0 ? semanticIndexes : null), cancellationToken: token);
                    }

                    await CacheFile.PublishAsync(temp, file, token);
                }
                finally
                {
                    File.Delete(temp);
                }

                break;
            case "import" when file != null:
                await using (var stream = File.OpenRead(file))
                await using (var compressed = new BrotliStream(stream, CompressionMode.Decompress))
                {
                    var data = await JsonSerializer.DeserializeAsync<Exchange>(compressed, cancellationToken: token);
                    if (data is not { Version: 1 })
                    {
                        throw new InvalidDataException("Unsupported recording exchange version.");
                    }

                    foreach (var p in projects.Where(p => p.IsTest && data.Projects.ContainsKey(p.Path)))
                    {
                        var path = Path.Combine(index.DirectoryFor(p), "observations.bin");
                        var prior = await CacheFile.ReadAsync<Recorder.Recording>(path, token);
                        var hits = prior?.Hits ?? [];
                        foreach (var (id, values) in data.Projects[p.Path])
                        {
                            hits[id] = (hits.GetValueOrDefault(id) ?? []).Union(values).ToArray();
                        }

                        // A shared cache is never trusted to exclude a test.
                        await CacheFile.WriteAsync(path, new Recorder.Recording("", null, hits, false, []), token);
                    }

                    if (data.SemanticIndexes is { Count: > 0 })
                    {
                        Directory.CreateDirectory(root);
                        foreach (var (name, bytes) in data.SemanticIndexes)
                        {
                            if (!IsPortableSymbolFileName(name) || !CacheFile.IsValidEnvelope(bytes))
                            {
                                continue;
                            }

                            var target = Path.Combine(root, name);
                            if (!File.Exists(target))
                            {
                                await CacheFile.WriteRawAsync(target, bytes, token);
                            }
                        }
                    }
                }

                break;
            default:
                throw new ArgumentException("Use --cache stats|clear or --cache import|export --archive <file>.");
        }
    }

    private static bool IsPortableSymbolFileName(string name) =>
        name.StartsWith("symbols-", StringComparison.Ordinal) &&
        name.EndsWith(".bin", StringComparison.Ordinal) &&
        name.Length > "symbols-.bin".Length &&
        name.AsSpan("symbols-".Length, name.Length - "symbols-.bin".Length).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0;

    private sealed record Exchange(int Version, Dictionary<string, Dictionary<string, string[]>> Projects,
        Dictionary<string, byte[]>? SemanticIndexes = null);
}
