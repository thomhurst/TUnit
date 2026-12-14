using System.IO.Compression;
using System.Security.Cryptography;

namespace TUnit.Cli;

internal sealed class GraphStore(string root, Repository repository, string configuration, string? runtime)
{
    internal bool BaselineUnavailable { get; private set; }

    private sealed record Snapshot(string Key, ProjectInfo[] Projects, Dictionary<string, string> Imports);

    private readonly string _variant = CacheFile.Digest(string.Join("\n", repository.Root, configuration, runtime,
        Environment.OSVersion, Environment.Version, typeof(GraphStore).Assembly.ManifestModule.ModuleVersionId,
        typeof(ProjectInfo).Assembly.ManifestModule.ModuleVersionId, EnvironmentFingerprint));

    // MSBuild imports environment variables as initial properties. Only the
    // digest may reach disk, since the environment can contain credentials.
    internal static string EnvironmentFingerprint { get; } = CacheFile.Digest(
        System.Text.Json.JsonSerializer.Serialize(Environment.GetEnvironmentVariables()
            .Cast<System.Collections.DictionaryEntry>().OrderBy(e => (string)e.Key, StringComparer.Ordinal)
            .Select(e => new[] { (string)e.Key, (string?)e.Value })));

    private static string HashFile(string file)
    {
        if (!File.Exists(file))
        {
            return "-";
        }

        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public async Task<ProjectInfo[]> ReadAsync(int workers, CancellationToken token, bool compare = true)
    {
        var graph = Path.Combine(root, $"graph-{_variant}.bin");
        var snapshot = await CacheFile.ReadAsync<Snapshot>(graph, token);
        // A wildcard can pick up newly added files. Content-only source changes
        // leave project evaluation intact. Track imported build files separately.
        var key = CacheFile.Digest(string.Join("\0", repository.Files) + "\0" +
            string.Join("\0", repository.Projects.Select(p => File.Exists(Path.Combine(
                Path.GetDirectoryName(p)!, "obj", "project.assets.json")))));
        var reusable = snapshot?.Key == key;
        var changed = new HashSet<string>(Repository.PathsComparer);
        if (reusable)
        {
            foreach (var (file, digest) in snapshot!.Imports)
            {
                token.ThrowIfCancellationRequested();
                if (HashFile(file) != digest)
                {
                    changed.Add(file);
                }
            }
        }

        var previous = reusable ? snapshot!.Projects.ToDictionary(p => p.Path, Repository.PathsComparer) : [];
        var result = new ProjectInfo[repository.Projects.Length];
        var pending = new List<int>();
        for (var i = 0; i < result.Length; i++)
        {
            var path = repository.Projects[i];
            if (previous.TryGetValue(path, out var saved) && !changed.Contains(path) && !saved.Inputs.Overlaps(changed))
            {
                result[i] = saved;
            }
            else
            {
                pending.Add(i);
            }
        }

        if (pending.Count > 0)
        {
            ProjectReader.Evaluate(repository, result, pending, configuration, runtime, workers, token);
            var imports = result.SelectMany(p => p.Imports.Append(p.Path)).Distinct(Repository.PathsComparer)
                .ToDictionary(f => f, HashFile, Repository.PathsComparer);
            snapshot = new Snapshot(key, result, imports);
            await CacheFile.WriteAsync(graph, snapshot, token);
        }

        if (repository.Changes.Length == 0)
        {
            // A clean checkout can serve as the previous graph for the next branch.
            await CacheFile.WriteAsync(BaselinePath(), snapshot, token);
        }
        else if (compare)
        {
            var baseline = await CacheFile.ReadAsync<Snapshot>(BaselinePath(), token);
            if (baseline == null)
            {
                try
                {
                    baseline = await EvaluateBaselineAsync(workers, token);
                    await CacheFile.WriteAsync(BaselinePath(), baseline, token);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    Console.Error.WriteLine($"Cannot evaluate merge base. Selecting all projects. {error.Message}");
                    BaselineUnavailable = true;
                    return result;
                }
            }

            MergeBaseline(result, baseline.Projects);
        }

        return result;
    }

    private async Task<Snapshot> EvaluateBaselineAsync(int workers, CancellationToken token)
    {
        // Materialize committed files only. Do not move HEAD, reuse obj, or run build targets.
        var temp = Directory.CreateTempSubdirectory("impact-base-");
        try
        {
            var archive = Path.Combine(temp.FullName, "source.zip");
            var folder = Path.Combine(temp.FullName, "source");
            await Repository.GitAsync(repository.Root, "archive", "--format=zip", "--output", archive, repository.MergeBase);
            await ZipFile.ExtractToDirectoryAsync(archive, folder, token);
            var files = (await Repository.GitAsync(repository.Root, "ls-tree", "-r", "-z", "--name-only", repository.MergeBase))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var paths = files.Where(Repository.IsProject).ToArray();
            var previous = new ProjectInfo[paths.Length];
            ProjectReader.Evaluate(new Repository(folder, paths, []), previous,
                Enumerable.Range(0, paths.Length).ToList(), configuration, runtime, workers, token);
            return new Snapshot(repository.MergeBase, previous, []);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private string BaselinePath() => Path.Combine(root, $"baseline-{_variant}-{repository.MergeBase}.bin");

    internal static void MergeBaseline(ProjectInfo[] projects, ProjectInfo[] previous)
    {
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        foreach (var old in previous)
        {
            if (byPath.TryGetValue(old.Path, out var project))
            {
                project.IsTest |= old.IsTest;
                project.TransitivePinning |= old.TransitivePinning;
                project.Inputs.UnionWith(old.Inputs.Where(f => !f.StartsWith("../", StringComparison.Ordinal)));
                project.References.UnionWith(old.References);
                project.Packages.UnionWith(old.Packages);
            }
        }
    }
}
