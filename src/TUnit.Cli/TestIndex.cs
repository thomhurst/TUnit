using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TUnit.Engine.ImpactData;
using Microsoft.Extensions.FileSystemGlobbing;

namespace TUnit.Cli;

internal sealed class TestIndex(string root)
{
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
        var imports = project.Inputs.Where(path => !path.StartsWith("../", StringComparison.Ordinal) &&
            !path.Contains("/obj/", StringComparison.Ordinal) && !path.StartsWith("obj/", StringComparison.Ordinal) &&
            (path.EndsWith(".props", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)));
        foreach (var file in project.Sources.Concat(imports).Append(project.Path).Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file));
            if (File.Exists(file))
            {
                using var stream = File.OpenRead(file);
                hash.AppendData(SHA256.HashData(stream));
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public async Task<HashSet<string>> FindDeclaredFilesAsync(ProjectInfo[] projects, string[] changes,
        bool discover, string? manifest)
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
            Collect(Read(manifest).Tests);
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

    public async Task<ImpactTest[]?> LoadAsync(ProjectInfo project, bool discover, bool refresh)
    {
        var directory = DirectoryFor(project);
        var file = Path.Combine(directory, "manifest.json");
        if (!discover && !File.Exists(file))
        {
            return null;
        }

        var fingerprint = Fingerprint(project);
        if (!refresh && File.Exists(file))
        {
            try
            {
                var cache = JsonSerializer.Deserialize<Cache>(await File.ReadAllTextAsync(file));
                if (cache?.Fingerprint == fingerprint)
                {
                    return cache.Tests;
                }
            }
            catch (JsonException)
            {
                Console.Error.WriteLine($"Ignoring unreadable Impact index for {project.Path}.");
            }
        }

        if (!discover)
        {
            return null;
        }

        var temp = Directory.CreateTempSubdirectory("impact-index-");
        try
        {
            var start = Dotnet("test", "--project", Path.GetFullPath(project.Path), "--list-tests");
            start.Environment["TUNIT_IMPACT_MANIFEST"] = temp.FullName;
            await ExecuteAsync(start, capture: true);
            var manifests = temp.GetFiles("*.json").Select(f => Read(f.FullName)).ToArray();
            if (manifests.Length == 0)
            {
                Console.Error.WriteLine($"No Impact metadata from {project.Path}. Falling back to project selection.");
                return null;
            }

            var tests = manifests.SelectMany(m => m.Tests).ToArray();
            await SaveAsync(file, JsonSerializer.Serialize(new Cache(fingerprint, tests)));
            return tests;
        }
        finally
        {
            temp.Delete(true);
        }
    }

    public static ImpactManifest Read(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), ImpactJson.Default.ImpactManifest)
        ?? throw new InvalidDataException($"Missing manifest in {path}.");

    public static async Task SaveAsync(string path, string content)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, content);
            File.Move(temp, path, true);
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

        return start;
    }

    internal static async Task<int> ExecuteAsync(ProcessStartInfo start, bool capture = false, bool allowFailure = false)
    {
        start.RedirectStandardOutput = capture;
        using var process = Process.Start(start)!;
        var output = capture ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 && !allowFailure)
        {
            throw new InvalidOperationException($"dotnet {string.Join(" ", start.ArgumentList)} exited {process.ExitCode}. {await output}");
        }

        await output;
        return process.ExitCode;
    }

    private sealed record Cache(string Fingerprint, ImpactTest[] Tests);
}
