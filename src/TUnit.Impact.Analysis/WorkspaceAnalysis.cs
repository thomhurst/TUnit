using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using System.Security.Cryptography;
using System.Text;

namespace TUnit.ImpactAnalysis;

internal sealed class WorkspaceAnalysis
{
    internal int CacheHits { get; private set; }
    internal int CacheMisses { get; private set; }

    public async Task<SourceImpact> LoadAsync(SourceImpact source, ProjectInfo[] projects,
        string configuration, string? runtime, string cache, CancellationToken token, bool benchmark = false)
    {
        if (!benchmark && !source.Precise)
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

            // Load in-repository references as source even when a previous build left
            // metadata on disk. SDK and external project references can use metadata.
            foreach (var project in projects.Where(p => p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(p => p.IsTest))
            {
                var path = Path.GetFullPath(project.Path);
                if (!workspace.CurrentSolution.Projects.Any(p => Repository.PathsComparer.Equals(path, p.FilePath)))
                {
                    await workspace.OpenProjectAsync(path, cancellationToken: token);
                }
            }

            var solution = workspace.CurrentSolution;
            var graph = solution.GetProjectDependencyGraph();
            var stamps = new Dictionary<ProjectId, string>();
            foreach (var id in graph.GetTopologicallySortedProjects(token))
            {
                var project = solution.GetProject(id)!;
                if (project.FilePath is { } location && Path.GetRelativePath(Environment.CurrentDirectory, location)
                    .StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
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
                    var diagnostic = compilation.GetDiagnostics(token).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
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
