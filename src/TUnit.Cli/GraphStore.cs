using System.Security.Cryptography;

namespace TUnit.Cli;

internal sealed class GraphStore(string root, Repository repository, string configuration, string? runtime)
{
    private sealed record Snapshot(string Key, ProjectInfo[] Projects, Dictionary<string, string> Imports);

    private readonly string _variant = CacheFile.Digest(string.Join("\n", repository.Root, configuration, runtime,
        Environment.OSVersion, Environment.Version, typeof(GraphStore).Assembly.ManifestModule.ModuleVersionId));

    private static string HashFile(string file)
    {
        if (!File.Exists(file))
        {
            return "-";
        }

        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public async Task<ProjectInfo[]> ReadAsync(int workers, CancellationToken token)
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
        else
        {
            var baseline = await CacheFile.ReadAsync<Snapshot>(BaselinePath(), token);
            if (baseline != null)
            {
                MergeBaseline(result, baseline.Projects);
            }
        }

        return result;
    }

    private string BaselinePath() => Path.Combine(root, $"baseline-{_variant}-{repository.MergeBase}.bin");

    internal static void MergeBaseline(ProjectInfo[] projects, ProjectInfo[] previous)
    {
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        foreach (var old in previous)
        {
            if (byPath.TryGetValue(old.Path, out var project))
            {
                project.Inputs.UnionWith(old.Inputs);
                project.References.UnionWith(old.References);
                project.Packages.UnionWith(old.Packages);
            }
        }
    }
}
