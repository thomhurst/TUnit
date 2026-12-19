using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TUnit.Engine.ImpactData;
using Microsoft.Extensions.FileSystemGlobbing;

namespace TUnit.ImpactAnalysis;

internal sealed class TestIndex(string root, ProjectInfo[] graph)
{
    private readonly Dictionary<string, ProjectInfo> _projects = graph.ToDictionary(p => p.Path, Repository.PathsComparer);
    private readonly Dictionary<string, string> _fingerprints = new(Repository.PathsComparer);

    private readonly HashSet<string> _withoutTests = new(Repository.PathsComparer);
    private readonly HashSet<string> _unreadable = new(Repository.PathsComparer);

    // Test projects whose discovery wrote no Impact manifest at all, such as xUnit or MSTest projects.
    internal HashSet<string> WithoutMetadata { get; } = new(Repository.PathsComparer);

    // Attribute arguments can come from constants in any referenced project.
    // Keep coverage's test-only fingerprint separate so edits to application
    // code do not invalidate the very observations used to select its tests.
    internal string ManifestFingerprint(ProjectInfo project)
    {
        var closure = new HashSet<string>(Repository.PathsComparer) { project.Path };
        var pending = new Queue<ProjectInfo>();
        pending.Enqueue(project);
        while (pending.TryDequeue(out var current))
        {
            if (!_fingerprints.ContainsKey(current.Path))
            {
                _fingerprints.Add(current.Path, Fingerprint(current));
            }

            // The index command does not compare with the merge base, so neither can the fingerprint.
            foreach (var reference in current.References.Where(reference => !current.BaselineReferences.Contains(reference)))
            {
                if (_projects.TryGetValue(reference, out var dependency) && closure.Add(reference))
                {
                    pending.Enqueue(dependency);
                }
            }
        }

        return CacheFile.Digest(string.Join("\n", closure.Order(StringComparer.Ordinal).Select(path => _fingerprints[path])));
    }

    internal static CancellationToken Token { get; set; }
    internal static bool NoBuild { get; set; }
    internal static string Configuration { get; set; } = "Debug";
    internal static string? Runtime { get; set; }

    public string DirectoryFor(ProjectInfo project)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(project.Path)));
        return Directory.CreateDirectory(Path.Combine(root, key)).FullName;
    }

    internal static string Fingerprint(ProjectInfo project)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Restore rewrites generated NuGet imports under obj. Hash the repository
        // inputs that control them instead of volatile SDK and intermediate files.
        hash.AppendData(typeof(TestIndex).Assembly.ManifestModule.ModuleVersionId.ToByteArray());
        // Environment properties can change DefineConstants without changing any input files.
        hash.AppendData(Encoding.UTF8.GetBytes(EnvironmentDigest.Compute(project.Imports.Append(project.Path))));
        // Builds rewrite generated sources under obj, such as assembly info, and analyzer
        // assemblies under bin after this runs for discovery. They derive from the hashed
        // project inputs, so leave them out.
        var imports = project.Inputs.Where(path => Owned(path) && !project.Sources.Contains(path) && !project.BaselineInputs.Contains(path));
        foreach (var file in project.Sources.Where(Owned).Concat(imports).Append(project.Path).Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file));
            if (File.Exists(file))
            {
                using var stream = File.OpenRead(file);
                hash.AppendData(SHA256.HashData(stream));
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());

        static bool Owned(string path) => !path.StartsWith("../", StringComparison.Ordinal) &&
            !path.Contains("/obj/", StringComparison.Ordinal) && !path.StartsWith("obj/", StringComparison.Ordinal) &&
            !path.Contains("/bin/", StringComparison.Ordinal) && !path.StartsWith("bin/", StringComparison.Ordinal);
    }

    public async Task<HashSet<string>> FindDeclaredFilesAsync(ProjectInfo[] projects, string[] changes,
        bool discover, ImpactManifest? manifest)
    {
        var unowned = changes.Where(c => !projects.Any(p => p.Inputs.Contains(c))).ToArray();
        var declared = new HashSet<string>(Repository.PathsComparer);
        if (unowned.Length == 0)
        {
            return declared;
        }

        var patterns = new HashSet<string>();
        if (manifest != null)
        {
            Collect(manifest.Tests);
        }

        foreach (var project in projects.Where(p => p.IsTest))
        {
            var candidate = discover && project.Sources.Where(File.Exists)
                .Any(f => File.ReadLines(f).Any(line => line.Contains("CoversFiles", StringComparison.Ordinal)));
            var tests = await LoadAsync(project, candidate, false);
            if (tests != null)
            {
                Collect(tests);
            }
        }

        var matcher = new Matcher(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        foreach (var pattern in patterns)
        {
            matcher.AddInclude(pattern);
        }

        declared.UnionWith(unowned.Where(f => matcher.Match(f).HasMatches));
        return declared;

        void Collect(ImpactTest[] tests)
        {
            foreach (var test in tests)
            {
                if (test.Links.TryGetValue("Files", out var files))
                {
                    patterns.UnionWith(files);
                }
            }
        }
    }

    /// <summary>Why <see cref="LoadAsync"/> has no tests for the project.</summary>
    internal string MissingReason(ProjectInfo project) => _withoutTests.Contains(project.Path) ? "its index has no tests" :
        _unreadable.Contains(project.Path) ? "its index cannot be read" : File.Exists(Path.Combine(DirectoryFor(project), "manifest.bin"))
        ? "its sources, project files or environment changed after the last index" : "it has no index";

    public async Task<ImpactTest[]?> LoadAsync(ProjectInfo project, bool discover, bool refresh)
    {
        var loaded = await LoadEntryAsync(project, discover, refresh, requireManifests: false);
        return loaded?.Tests;
    }

    public async Task<ImpactManifest[]?> LoadManifestsAsync(ProjectInfo project, bool discover, bool refresh)
    {
        var loaded = await LoadEntryAsync(project, discover, refresh, requireManifests: true);
        if (loaded == null)
        {
            return null;
        }

        if (loaded.Manifests is { Length: > 0 } manifests)
        {
            return manifests;
        }

        // Single-target cache written by an older version without per-target Manifests: reconstruct if unambiguous.
        if (project.Outputs.Count == 1 && project.Assemblies.Count == 1)
        {
            var output = project.Outputs.First();
            return [new ImpactManifest(project.Assemblies.First(), loaded.Tests, 1, project.OutputFrameworks.GetValueOrDefault(output))];
        }

        return null;
    }

    private async Task<Cache?> LoadEntryAsync(ProjectInfo project, bool discover, bool refresh, bool requireManifests)
    {
        var directory = DirectoryFor(project);
        var file = Path.Combine(directory, "manifest.bin");
        if (!discover && !File.Exists(file))
        {
            return null;
        }

        var fingerprint = ManifestFingerprint(project);
        if (!refresh && File.Exists(file))
        {
            var cache = await CacheFile.ReadAsync<Cache>(file, Token);
            if (cache == null)
            {
                _unreadable.Add(project.Path);
            }
            else if (cache.Fingerprint == fingerprint && (!requireManifests || cache.Manifests is { Length: > 0 } || project.Outputs.Count <= 1))
            {
                if (cache.Tests.Length == 0)
                {
                    _withoutTests.Add(project.Path);
                }

                return cache;
            }
        }

        if (!discover)
        {
            return null;
        }

        // This process already discovered the host and it produced no Impact metadata (xUnit, MSTest). Listing it
        // again repeats the build and discovery only to reach the same project-level fallback.
        if (!refresh && WithoutMetadata.Contains(project.Path))
        {
            return null;
        }

        using var _ = await CacheFile.AcquireLockAsync(file + ".lock", Token);
        if (!refresh && File.Exists(file))
        {
            var cache = await CacheFile.ReadAsync<Cache>(file, Token);
            if (cache != null && cache.Fingerprint == fingerprint && (!requireManifests || cache.Manifests is { Length: > 0 } || project.Outputs.Count <= 1))
            {
                if (cache.Tests.Length == 0)
                {
                    _withoutTests.Add(project.Path);
                }

                return cache;
            }
        }

        // An interrupted or unsupported refresh must never revive the old manifest.
        File.Delete(file);
        var temp = Directory.CreateTempSubdirectory("impact-index-");
        try
        {
            var start = Dotnet("test", "--project", Path.GetFullPath(project.Path), "--list-tests");
            start.Environment["TUNIT_IMPACT_MANIFEST"] = temp.FullName;
            await ExecuteAsync(start, capture: true);
            var manifests = temp.GetFiles("*.json").Select(f => Read(f.FullName)).ToArray();
            if (manifests.Length == 0)
            {
                WithoutMetadata.Add(project.Path);
            }

            if (manifests.Length < Math.Max(1, project.Outputs.Count) || manifests.Any(m => !project.Assemblies.Contains(m.Assembly)))
            {
                Console.Error.WriteLine($"No Impact metadata from {project.Path}. Falling back to project selection.");
                return null;
            }

            var tests = manifests.SelectMany(m => m.Tests).ToArray();
            var entry = new Cache(fingerprint, tests, manifests);
            await CacheFile.WriteAsync(file, entry, Token);
            return entry;
        }
        finally
        {
            temp.Delete(true);
        }
    }

    public static ImpactManifest Read(string path)
    {
        var data = JsonSerializer.Deserialize(File.ReadAllText(path), ImpactJson.Default.ImpactManifest);
        return data is { Version: 1 } ? data : throw new InvalidDataException($"Unsupported test manifest in {path}. Update the engine and TUnit.Impact package together.");
    }

    public static async Task SaveAsync(string path, string content)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, content);
            await CacheFile.PublishAsync(temp, path, Token);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal static ProcessStartInfo Dotnet(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        if (args[0] == "test" && NoBuild)
        {
            start.ArgumentList.Add("--no-build");
        }

        if (args[0] is "test" or "build")
        {
            start.ArgumentList.Add("--configuration");
            start.ArgumentList.Add(Configuration);
            if (Runtime != null)
            {
                start.ArgumentList.Add("--runtime");
                start.ArgumentList.Add(Runtime);
            }
        }

        return start;
    }

    internal static async Task<int> ExecuteAsync(ProcessStartInfo start, bool capture = false, bool allowFailure = false, Action<int>? started = null)
    {
        start.RedirectStandardOutput = capture;
        using var process = Process.Start(start)!;
        started?.Invoke(process.Id);
        var output = capture ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        await Repository.WaitAsync(process, Token);
        if (process.ExitCode != 0 && !allowFailure)
        {
            throw new InvalidOperationException($"dotnet {string.Join(" ", start.ArgumentList)} exited {process.ExitCode}. {await output}");
        }

        await output;
        return process.ExitCode;
    }

    private sealed record Cache(string Fingerprint, ImpactTest[] Tests, ImpactManifest[]? Manifests = null);
}
