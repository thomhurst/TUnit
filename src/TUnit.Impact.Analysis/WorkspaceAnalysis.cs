using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using TUnit.Engine.ImpactData;

namespace TUnit.ImpactAnalysis;

internal sealed class WorkspaceAnalysis
{
    internal int CacheHits { get; private set; }
    internal int CacheMisses { get; private set; }
    internal int WorkspaceLoads { get; private set; }

    internal static ProjectInfo[] ProjectsInScope(ProjectInfo[] projects, ProjectInfo[] scope, Selection[] build, string[] changes)
    {
        var roots = scope.Where(p => p.IsTest);
        // For edits confined to test sources, only their owners and dependents can call
        // the edited helpers. Keep all roots for application edits: semantic analysis
        // can add tests outside the build plan. Links and recordings run independently.
        if (changes.Length > 0 && changes.All(file => projects.Any(p => p.IsTest && p.Inputs.Contains(file))) &&
            !projects.Any(p => !p.IsTest && changes.Any(p.Inputs.Contains)))
        {
            var affected = build.Select(s => s.Project).ToHashSet(Repository.PathsComparer);
            roots = roots.Where(p => affected.Contains(p.Path));
        }

        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        var closure = roots.Select(p => p.Path).ToHashSet(Repository.PathsComparer);
        var pending = new Queue<string>(closure);
        while (pending.TryDequeue(out var path))
        {
            if (byPath.TryGetValue(path, out var dependency))
            {
                foreach (var reference in dependency.References.Where(closure.Add))
                {
                    pending.Enqueue(reference);
                }
            }
        }

        return projects.Where(p => closure.Contains(p.Path) && p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    internal static bool IsExternalProject(string root, string location)
    {
        var relative = Path.GetRelativePath(root, location);
        // On Windows a path on another drive or share stays absolute.
        return Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // Roslyn appends generated trees in an order that changes between processes. Hash them by
    // path, or unchanged projects and all their dependents randomly miss the cache.
    internal static void AppendTrees(IncrementalHash hash, IEnumerable<SyntaxTree> trees, CancellationToken token)
    {
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
        foreach (var tree in trees.OrderBy(tree => tree.FilePath, StringComparer.Ordinal))
        {
            Add(tree.FilePath);
            Add(((CSharpParseOptions)tree.Options).LanguageVersion.ToString());
            hash.AppendData(tree.GetText(token).GetChecksum().AsSpan());
            Add(string.Join(",", tree.Options.PreprocessorSymbolNames));
        }
    }

    /// <summary>
    /// Whether a workspace failure repeats a NuGet message that restore recorded as a warning.
    /// The workspace reports both warnings and errors as failures, without the code or severity.
    /// </summary>
    internal static bool IsRestoreWarning(string message, string projectPath, string assets)
    {
        if (!message.Contains(projectPath, Repository.PathComparison))
        {
            return false;
        }

        using var document = JsonDocument.Parse(assets);
        var root = document.RootElement;
        // Projects can share a restore directory. The last one restored owns the file.
        if (!root.TryGetProperty("project", out var project) || !project.TryGetProperty("restore", out var restore) ||
            !restore.TryGetProperty("projectPath", out var owner) ||
            !string.Equals(owner.GetString(), projectPath, Repository.PathComparison) ||
            !root.TryGetProperty("logs", out var logs))
        {
            return false;
        }

        // An error with the same text must stay fatal.
        var levels = logs.EnumerateArray()
            .Where(log => log.TryGetProperty("message", out var text) && text.GetString() is { Length: > 0 } value &&
                message.EndsWith(": " + value, StringComparison.Ordinal))
            .Select(log => log.TryGetProperty("level", out var level) ? level.GetString() : null).ToArray();
        return levels.Length > 0 && levels.All(level => level == "Warning");
    }

    internal static bool IsRestoreWarning(string message, IEnumerable<(string Path, IEnumerable<string> Assets)> projects, DateTime loadStarted)
    {
        // Assets files can be large. Read only those of the project that the message names.
        foreach (var (path, candidates) in projects.Where(project => message.Contains(project.Path, Repository.PathComparison)))
        {
            foreach (var assets in candidates.Where(File.Exists))
            {
                try
                {
                    // A restore that ran after the load began may not describe the reported failure.
                    // Take the text and then the time from one handle, so both describe the same file
                    // even if a concurrent restore or clean replaces or deletes it.
                    using var stream = new FileStream(assets, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    if (IsRestoreWarning(message, path, reader.ReadToEnd()) && File.GetLastWriteTimeUtc(stream.SafeFileHandle) < loadStarted)
                    {
                        return true;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                {
                    // Severity is unknown, so keep the failure.
                }
            }
        }

        return false;
    }

    // The workspace can return the same references in a different order in each process.
    internal static IEnumerable<string> ReferenceKeys(IEnumerable<(string Stamp, IEnumerable<string> Aliases, bool Embed)> references) =>
        references.Select(reference => $"{reference.Stamp}\0{string.Join(",", reference.Aliases)}\0{reference.Embed}")
            .Order(StringComparer.Ordinal);

    private static IEnumerable<(string Path, IEnumerable<string> Assets)> RestoreAssets(ProjectInfo[] projects, Solution solution)
    {
        var evaluated = projects.Select(project => (Path: Path.GetFullPath(project.Path), Assets: project.RestoreAssets.Select(Path.GetFullPath))).ToArray();
        var known = evaluated.Select(project => project.Path).ToHashSet(Repository.PathsComparer);
        // Impact does not evaluate referenced projects outside the repository. Look above their intermediate output.
        return evaluated.Concat(solution.Projects.Where(project => project.FilePath != null && !known.Contains(project.FilePath))
            .Select(project => (project.FilePath!, Above(project.CompilationOutputInfo.AssemblyPath))));
    }

    internal static IEnumerable<string> Above(string? assembly)
    {
        for (var directory = Path.GetDirectoryName(assembly); directory != null; directory = Path.GetDirectoryName(directory))
        {
            yield return Path.Combine(directory, "project.assets.json");
        }
    }

    private static async ValueTask<Diagnostic?> FirstErrorAsync(Project project, Compilation compilation, CancellationToken token)
    {
        static bool IsError(Diagnostic diagnostic) => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsSuppressed;

        var error = compilation.GetDiagnostics(token).FirstOrDefault(IsError);
        if (error is not { IsWarningAsError: true })
        {
            return error;
        }

        // Compilation.GetDiagnostics does not run SDK/package suppressors (e.g. EF Core's
        // initialized DbSet properties). Only promoted warnings need a second pass.
        var suppressors = project.AnalyzerReferences
            .SelectMany(reference => reference.GetAnalyzers(project.Language))
            .Where(analyzer => analyzer is DiagnosticSuppressor)
            .ToImmutableArray();
        if (suppressors.IsEmpty)
        {
            return error;
        }

        var diagnostics = await compilation.WithAnalyzers(suppressors, project.AnalyzerOptions).GetAllDiagnosticsAsync(token);
        return diagnostics.FirstOrDefault(IsError);
    }

    public async Task<SourceImpact> LoadAsync(SourceImpact source, ProjectInfo[] projects,
        string configuration, string? runtime, string cache, CancellationToken token, bool progress)
    {
        if (projects.Length == 0)
        {
            return source;
        }

        var properties = new Dictionary<string, string> { ["Configuration"] = configuration };
        if (runtime != null)
        {
            properties["RuntimeIdentifier"] = runtime;
        }

        try
        {
            using var workspace = MSBuildWorkspace.Create(properties);
            workspace.LoadMetadataForReferencedProjects = true;
            var failures = new ConcurrentQueue<string>();
            var loadStarted = DateTime.UtcNow;
            using var registration = workspace.RegisterWorkspaceFailedHandler(e =>
            {
                if (e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
                {
                    failures.Enqueue(e.Diagnostic.Message);
                }
            });

            // A single solution load shares Roslyn's build hosts across the closure.
            // List every in-repository dependency so stale binaries cannot replace its source.
            WorkspaceLoads++;
            if (projects.Length == 1)
            {
                await workspace.OpenProjectAsync(Path.GetFullPath(projects[0].Path), cancellationToken: token);
            }
            else
            {
                var temp = Directory.CreateTempSubdirectory("impact-semantic-");
                try
                {
                    var file = Path.Combine(temp.FullName, "Impact.slnx");
                    new XElement("Solution", projects.Select(p =>
                        new XElement("Project", new XAttribute("Path", Path.GetRelativePath(temp.FullName, Path.GetFullPath(p.Path)))))).Save(file);
                    await workspace.OpenSolutionAsync(file, cancellationToken: token);
                }
                finally
                {
                    temp.Delete(true);
                }
            }

            var solution = workspace.CurrentSolution;
            var loaded = solution.Projects.Select(p => p.FilePath).ToHashSet(Repository.PathsComparer);
            if (Failed() || projects.Any(p => !loaded.Contains(Path.GetFullPath(p.Path))))
            {
                Console.Error.WriteLine("Incomplete semantic workspace. Keeping project-level selection.");
                return new SourceImpact();
            }

            if (progress)
            {
                Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} workspace loaded ({solution.ProjectIds.Count} projects including external references and target frameworks).");
            }

            var graph = solution.GetProjectDependencyGraph();
            var stamps = new Dictionary<ProjectId, string>();
            foreach (var id in graph.GetTopologicallySortedProjects(token))
            {
                var project = solution.GetProject(id)!;
                if (project.FilePath is { } location && IsExternalProject(Environment.CurrentDirectory, location))
                {
                    stamps[id] = project.Version.ToString();
                    continue;
                }

                if (project.Language != LanguageNames.CSharp)
                {
                    return new SourceImpact();
                }

                var compilation = await project.GetCompilationAsync(token);
                if (compilation is not CSharpCompilation cs)
                {
                    Console.Error.WriteLine($"Cannot resolve {project.Name}. Keeping project-level selection.");
                    return new SourceImpact();
                }

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
                Add(typeof(WorkspaceAnalysis).Assembly.ManifestModule.ModuleVersionId.ToString());
                Add(typeof(SourceImpact).Assembly.ManifestModule.ModuleVersionId.ToString());
                Add(project.FilePath!);
                Add(cs.AssemblyName ?? "");
                Add(cs.Options.OutputKind.ToString());
                Add(cs.Options.OptimizationLevel.ToString());
                Add(cs.Options.WarningLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Add(cs.Options.NullableContextOptions.ToString());
                Add(cs.Options.AllowUnsafe.ToString());
                Add(cs.Options.CheckOverflow.ToString());
                Add(cs.Options.Platform.ToString());
                Add(cs.Options.GeneralDiagnosticOption.ToString());
                foreach (var option in cs.Options.SpecificDiagnosticOptions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    Add(option.Key);
                    Add(option.Value.ToString());
                }
                Add(configuration);
                Add(runtime ?? "");
                Add(project.OutputFilePath ?? "");
                foreach (var reference in ReferenceKeys(project.ProjectReferences.Select(reference =>
                    (stamps[reference.ProjectId], reference.Aliases.AsEnumerable(), reference.EmbedInteropTypes))))
                {
                    Add(reference);
                }

                foreach (var reference in compilation.References.OfType<PortableExecutableReference>())
                {
                    Add(string.Join(",", reference.Properties.Aliases));
                    Add(reference.Properties.EmbedInteropTypes.ToString());
                    if (reference.FilePath is { } path)
                    {
                        Add(path);
                        Add(File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }

                // Suppressors can change whether a compilation is safe to cache.
                foreach (var analyzer in project.AnalyzerReferences)
                {
                    if (analyzer.FullPath is { } path)
                    {
                        Add(path);
                        Add(File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }

                foreach (var document in project.AnalyzerConfigDocuments.Concat<TextDocument>(project.AdditionalDocuments))
                {
                    Add(document.FilePath ?? document.Name);
                    hash.AppendData((await document.GetTextAsync(token)).GetChecksum().AsSpan());
                }

                AppendTrees(hash, compilation.SyntaxTrees, token);

                var key = stamps[id] = Convert.ToHexString(hash.GetHashAndReset());
                var file = Path.Combine(cache, $"symbols-{key}.bin");
                var index = await CacheFile.ReadAsync<SourceImpact.CallIndex>(file, token);
                if (index == null)
                {
                    CacheMisses++;
                    // Binding every method body for diagnostics dwarfs reading a warm call index.
                    // Only successful compilations can publish one, including generated trees.
                    var diagnostic = await FirstErrorAsync(project, compilation, token);
                    if (diagnostic != null)
                    {
                        Console.Error.WriteLine($"Cannot resolve {project.Name}. {diagnostic} Keeping project-level selection.");
                        return new SourceImpact();
                    }

                    var part = new SourceImpact();
                    foreach (var tree in compilation.SyntaxTrees)
                    {
                        part.Index(compilation.GetSemanticModel(tree), token);
                    }

                    index = part.Snapshot();
                    await CacheFile.WriteAsync(file, index, token);
                }
                else
                {
                    CacheHits++;
                }

                source.Merge(index);
            }

            return Failed() ? new SourceImpact() : source;

            // Restore warnings do not affect the compilation. FirstErrorAsync still checks that it binds.
            bool Failed()
            {
                var failed = false;
                while (failures.TryDequeue(out var message))
                {
                    if (!IsRestoreWarning(message, RestoreAssets(projects, workspace.CurrentSolution), loadStarted))
                    {
                        failed = true;
                        Console.Error.WriteLine(message);
                    }
                }

                return failed;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Semantic analysis unavailable. Keeping project-level selection. {error.Message}");
            return new SourceImpact();
        }
    }
}
