using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;
using System.Security.Cryptography;
using System.Text;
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
            var failed = false;
            using var registration = workspace.RegisterWorkspaceFailedHandler(e =>
            {
                if (e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
                {
                    failed = true;
                    Console.Error.WriteLine(e.Diagnostic.Message);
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
            if (failed || projects.Any(p => !loaded.Contains(Path.GetFullPath(p.Path))))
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
                foreach (var reference in project.ProjectReferences)
                {
                    Add(stamps[reference.ProjectId]);
                    Add(string.Join(",", reference.Aliases));
                    Add(reference.EmbedInteropTypes.ToString());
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

                foreach (var tree in compilation.SyntaxTrees)
                {
                    Add(tree.FilePath);
                    Add(((CSharpParseOptions)tree.Options).LanguageVersion.ToString());
                    hash.AppendData(tree.GetText(token).GetChecksum().AsSpan());
                    Add(string.Join(",", tree.Options.PreprocessorSymbolNames));
                }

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

            return failed ? new SourceImpact() : source;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Semantic analysis unavailable. Keeping project-level selection. {error.Message}");
            return new SourceImpact();
        }
    }
}
