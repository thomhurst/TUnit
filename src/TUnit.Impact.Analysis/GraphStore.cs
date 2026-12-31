using System.IO.Compression;
using System.Security.Cryptography;

namespace TUnit.ImpactAnalysis;

internal sealed class GraphStore(string root, Repository repository, string configuration, string? runtime, string[] inputItems)
{
    internal bool BaselineUnavailable { get; private set; }

    // Environment is the digest of the variables that the imported build files reference.
    // Naming holds the digests of source files whose contents decide an evaluated value (ProjectInfo.NamingInputs). They are kept
    // apart from Imports, which are build files that the environment digest scans for variable references.
    internal sealed record Snapshot(string Key, ProjectInfo[] Projects, Dictionary<string, string> Imports, string Environment = "",
        Dictionary<string, string>? Naming = null);

    private readonly string _variant = CacheFile.Digest(string.Join("\n", repository.Root, configuration, runtime, string.Join("\0", inputItems),
        Environment.OSVersion, Environment.Version, typeof(GraphStore).Assembly.ManifestModule.ModuleVersionId,
        typeof(ProjectInfo).Assembly.ManifestModule.ModuleVersionId));

    private static string HashFile(string file)
    {
        if (!File.Exists(file))
        {
            return "-";
        }

        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // A saved evaluation still describes the project unless the project file, an input or a file that decides a name changed.
    internal static bool CanReuse(ProjectInfo saved, string path, HashSet<string> changed) =>
        !changed.Contains(path) && !saved.Inputs.Overlaps(changed) && !saved.NamingInputs.Overlaps(changed);

    internal static async Task<IDisposable?> TryLockAsync(string lockPath, CancellationToken token)
    {
        try
        {
            return await CacheFile.AcquireLockAsync(lockPath, token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            Console.Error.WriteLine($"Cannot lock the project graph cache. Evaluating without caching. {error.Message}");
            return null;
        }
    }

    internal static void CollectChanged(Snapshot snapshot, HashSet<string> changed, CancellationToken token)
    {
        foreach (var (file, digest) in snapshot.Imports)
        {
            token.ThrowIfCancellationRequested();
            if (HashFile(file) != digest)
            {
                changed.Add(file);
            }
        }

        foreach (var (file, digest) in snapshot.Naming ?? [])
        {
            token.ThrowIfCancellationRequested();
            // Evaluation tolerates an unreadable naming input (it names the resource by path), so an empty digest or a read error
            // means the file must be evaluated again, not that the graph cannot be read.
            if (digest.Length == 0 || TryHashFile(file) is not { } current || current != digest)
            {
                changed.Add(file);
            }
        }
    }

    private static string? TryHashFile(string file)
    {
        try
        {
            return HashFile(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static Snapshot CreateSnapshot(string key, ProjectInfo[] projects)
    {
        var imports = projects.SelectMany(p => p.Imports.Append(p.Path)).Distinct(Repository.PathsComparer)
            .ToDictionary(f => f, HashFile, Repository.PathsComparer);
        // A naming input keeps the digest of the bytes that evaluation read: hashing it again here could pair a later edit with the
        // name read before it. Projects that read one file at different contents, or a file without a recorded digest, store a digest
        // that no file has, so the next run re-evaluates them.
        var naming = new Dictionary<string, string>(Repository.PathsComparer);
        foreach (var project in projects)
        {
            foreach (var file in project.NamingInputs)
            {
                var digest = project.NamingDigests.GetValueOrDefault(file) ?? "";
                naming[file] = naming.TryGetValue(file, out var seen) && seen != digest ? "" : digest;
            }
        }

        return new Snapshot(key, projects, imports, EnvironmentDigest.Compute(imports.Keys), naming);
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
        // MSBuild imports environment variables as initial properties.
        var reusable = snapshot?.Key == key && snapshot.Environment == EnvironmentDigest.Compute(snapshot.Imports.Keys);
        var changed = new HashSet<string>(Repository.PathsComparer);
        if (reusable)
        {
            CollectChanged(snapshot!, changed, token);
        }

        var previous = reusable ? snapshot!.Projects.ToDictionary(p => p.Path, Repository.PathsComparer) : [];
        var result = new ProjectInfo[repository.Projects.Length];
        var pending = new List<int>();
        for (var i = 0; i < result.Length; i++)
        {
            var path = repository.Projects[i];
            if (previous.TryGetValue(path, out var saved) && CanReuse(saved, path, changed))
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
            // An unusable lock only stops publication: evaluate the current graph without caching it.
            using var graphLock = await TryLockAsync(graph + ".lock", token);
            if (graphLock == null)
            {
                ProjectReader.Evaluate(repository, result, pending, configuration, runtime, workers, inputItems, token);
                snapshot = CreateSnapshot(key, result);
            }
            else
            {
                // Re-check after acquiring the lock in case a concurrent run already evaluated the graph.
                snapshot = await CacheFile.ReadAsync<Snapshot>(graph, token);
                reusable = snapshot?.Key == key && snapshot.Environment == EnvironmentDigest.Compute(snapshot.Imports.Keys);
                changed.Clear();
                if (reusable)
                {
                    CollectChanged(snapshot!, changed, token);
                }

                previous = reusable ? snapshot!.Projects.ToDictionary(p => p.Path, Repository.PathsComparer) : [];
                pending.Clear();
                for (var i = 0; i < result.Length; i++)
                {
                    var path = repository.Projects[i];
                    if (previous.TryGetValue(path, out var saved) && CanReuse(saved, path, changed))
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
                    ProjectReader.Evaluate(repository, result, pending, configuration, runtime, workers, inputItems, token);
                    snapshot = CreateSnapshot(key, result);
                    await CacheFile.WriteAsync(graph, snapshot, token);
                }
            }
        }

        // The merge base imports the same SDK, so key it by the current environment digest.
        var baselinePath = BaselinePath(snapshot?.Environment ?? "");
        if (repository.Changes.Length == 0)
        {
            // A clean checkout can serve as the previous graph for the next branch.
            await CacheFile.WriteAsync(baselinePath, snapshot, token);
        }
        else if (compare)
        {
            var baseline = await CacheFile.ReadAsync<Snapshot>(baselinePath, token);
            if (baseline == null)
            {
                try
                {
                    // The lock is inside the fallback: an unusable lock file selects all projects instead of failing.
                    using var _ = await CacheFile.AcquireLockAsync(baselinePath + ".lock", token);
                    baseline = await CacheFile.ReadAsync<Snapshot>(baselinePath, token);
                    if (baseline == null)
                    {
                        baseline = await EvaluateBaselineAsync(workers, token);
                        await CacheFile.WriteAsync(baselinePath, baseline, token);
                    }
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
                Enumerable.Range(0, paths.Length).ToList(), configuration, runtime, workers, inputItems, token);
            return new Snapshot(repository.MergeBase, previous, []);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private string BaselinePath(string environment) =>
        Path.Combine(root, $"baseline-{_variant}-{environment[..Math.Min(16, environment.Length)]}-{repository.MergeBase}.bin");

    internal static void MergeBaseline(ProjectInfo[] projects, ProjectInfo[] previous)
    {
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        foreach (var old in previous)
        {
            if (byPath.TryGetValue(old.Path, out var project))
            {
                project.IsTest |= old.IsTest;
                project.TransitivePinning |= old.TransitivePinning;
                project.BaselineInputs.UnionWith(old.Inputs.Where(f => !f.StartsWith("../", StringComparison.Ordinal) && !project.Inputs.Contains(f)));
                project.BaselineReferences.UnionWith(old.References.Where(reference => !project.References.Contains(reference)));
                project.BaselineSources.UnionWith(old.Sources.Where(f => !f.StartsWith("../", StringComparison.Ordinal) && !project.Sources.Contains(f)));
                project.Inputs.UnionWith(project.BaselineInputs);
                project.References.UnionWith(project.BaselineReferences);
                project.Packages.UnionWith(old.Packages);
                project.AnalyzerInputs.UnionWith(old.AnalyzerInputs.Where(f => !f.StartsWith("../", StringComparison.Ordinal)));
                project.AnalyzerConfigs.UnionWith(old.AnalyzerConfigs.Where(f => !f.StartsWith("../", StringComparison.Ordinal)));
                project.AdditionalFiles.UnionWith(old.AdditionalFiles.Where(f => !f.StartsWith("../", StringComparison.Ordinal)));
                project.RuntimeInputs.UnionWith(old.RuntimeInputs.Where(f => !f.StartsWith("../", StringComparison.Ordinal)));
                foreach (var (resxPath, baseNames) in old.EmbeddedResources)
                {
                    if (!resxPath.StartsWith("../", StringComparison.Ordinal))
                    {
                        if (!project.EmbeddedResources.TryGetValue(resxPath, out var names))
                        {
                            project.EmbeddedResources.Add(resxPath, names = new(StringComparer.OrdinalIgnoreCase));
                        }

                        names.UnionWith(baseNames);
                    }
                }

                project.NonEmbeddedResx.UnionWith(old.NonEmbeddedResx.Where(f => !f.StartsWith("../", StringComparison.Ordinal)));
            }
        }
    }
}
