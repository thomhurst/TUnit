using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using TUnit.Engine.ImpactData;

namespace TUnit.ImpactAnalysis;

internal sealed class WorkspaceAnalysis(bool reachable = false)
{
    internal int CacheHits { get; private set; }
    internal int CacheMisses { get; private set; }
    internal int FilesIndexed { get; private set; }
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

    // Call indexes of one project, per file. Hash covers the whole file.
    internal sealed record FileIndex(string Hash, SourceImpact.CallIndex Index, Reachability.Part[]? Reach = null);
    internal sealed record ProjectIndex(Dictionary<string, FileIndex> Files);

    /// <summary>
    /// Hashes what other files can observe: everything except the statements of methods, constructors
    /// and operators. While this hash is unchanged, an edit can only change how its own file binds.
    /// </summary>
    internal static void AppendSurface(IncrementalHash hash, IEnumerable<SyntaxTree> trees, CancellationToken token)
    {
        // Roslyn appends generated trees in an order that changes between processes. Hash them by
        // path, or unchanged projects and all their dependents randomly miss the cache.
        var ordered = trees.OrderBy(tree => tree.FilePath, StringComparer.Ordinal).ToArray();
        var surfaces = new byte[ordered.Length][];
        Parallel.For(0, ordered.Length, new ParallelOptions { CancellationToken = token }, i => surfaces[i] = Digest(ordered[i], false, token));
        for (var i = 0; i < ordered.Length; i++)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(ordered[i].FilePath + "\0" + ((CSharpParseOptions)ordered[i].Options).LanguageVersion +
                "\0" + string.Join(",", ordered[i].Options.PreprocessorSymbolNames) + "\0"));
            hash.AppendData(surfaces[i]);
        }
    }

    // Hashes the tokens and directives of a file. Some generators, such as LoggerMessage, emit the same
    // top-level declarations in a different order on each run. That order cannot change how code binds.
    private static byte[] Digest(SyntaxTree tree, bool bodies, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
        void AddTokens(SyntaxNode parent)
        {
            foreach (var item in parent.DescendantNodesAndTokensAndSelf(node => !IsVersion(node) && (bodies || !IsBody(node))))
            {
                if (item.IsToken)
                {
                    Add(item.AsToken().Text);
                }
                else if (!bodies && IsBody(item.AsNode()!))
                {
                    Add("{}");
                }
            }
        }

        var root = tree.GetRoot(token);
        if (root.ContainsDiagnostics)
        {
            // Skipped text is trivia, so tokens alone can make a broken file look valid.
            Add(tree.GetText(token).ToString());
        }

        // A directive inside a body still applies to the declarations after it.
        var directives = root.ContainsDirectives ? root.DescendantTrivia().Where(trivia => trivia.IsDirective).ToArray() : [];
        foreach (var directive in directives)
        {
            Add(directive.ToString());
        }

        if (root is CompilationUnitSyntax { Members: [var first, _, ..] members } unit &&
            members.All(member => member is BaseNamespaceDeclarationSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) &&
            directives.All(directive => directive.SpanStart < first.SpanStart))
        {
            foreach (var node in unit.ChildNodes().Where(node => node is not MemberDeclarationSyntax))
            {
                AddTokens(node);
            }

            var parts = new List<string>();
            var header = hash.GetHashAndReset();
            foreach (var member in members)
            {
                AddTokens(member);
                parts.Add(Convert.ToHexString(hash.GetHashAndReset()));
            }

            hash.AppendData(header);
            parts.Sort(StringComparer.Ordinal);
            parts.ForEach(Add);
        }
        else
        {
            AddTokens(root);
        }

        return hash.GetHashAndReset();

        // The SDK writes the commit into the informational version, so every commit changes this file in every project.
        static bool IsVersion(SyntaxNode node) => node is AttributeListSyntax { Target.Identifier.RawKind: (int)SyntaxKind.AssemblyKeyword } list &&
            list.Attributes.All(attribute => attribute.Name.DescendantTokens().Last().ValueText is "AssemblyInformationalVersionAttribute" or
                    "AssemblyInformationalVersion" or "AssemblyFileVersionAttribute" or "AssemblyFileVersion" or "AssemblyVersionAttribute" or "AssemblyVersion" &&
                attribute.ArgumentList?.Arguments.All(argument => argument.Expression.IsKind(SyntaxKind.StringLiteralExpression)) == true);

        static bool IsBody(SyntaxNode node) => node is BlockSyntax or ArrowExpressionClauseSyntax && node.Parent is BaseMethodDeclarationSyntax;
    }

    // The workspace can return the same references in a different order in each process.
    internal static IEnumerable<string> ReferenceKeys(IEnumerable<(string Stamp, IEnumerable<string> Aliases, bool Embed)> references) =>
        references.Select(reference => $"{reference.Stamp}\0{string.Join(",", reference.Aliases)}\0{reference.Embed}")
            .Order(StringComparer.Ordinal);

    // Hash every file once. Both the error check and the index compare these with the cache.
    internal static ConcurrentDictionary<string, string> HashFiles(Compilation compilation, CancellationToken token)
    {
        var hashes = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        Parallel.ForEach(Files(compilation), new ParallelOptions { CancellationToken = token }, file =>
            hashes[file.Key] = string.Join(",", file.Select(tree => Convert.ToHexString(Digest(tree, true, token))).Order(StringComparer.Ordinal)));
        return hashes;
    }

    /// <summary>Reuses the index of every unchanged file and binds the others.</summary>
    internal static (ProjectIndex Index, int Bound) Refresh(Compilation compilation, ProjectIndex? cached,
        IReadOnlyDictionary<string, string> hashes, CancellationToken token, bool reachable = false, IReadOnlySet<string>? generated = null,
        IReadOnlySet<string>? external = null)
    {
        var files = new ConcurrentDictionary<string, FileIndex>(StringComparer.Ordinal);
        var bound = 0;
        // Binding is independent per file, and far slower than everything else on a cold cache.
        Parallel.ForEach(Files(compilation), new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Workers }, file =>
        {
            var hash = hashes[file.Key];
            if (cached?.Files.GetValueOrDefault(file.Key) is { } previous && previous.Hash == hash)
            {
                files[file.Key] = previous;
                return;
            }

            Interlocked.Increment(ref bound);
            var part = new SourceImpact();
            foreach (var tree in file)
            {
                part.Index(compilation.GetSemanticModel(tree), token);
            }

            files[file.Key] = new FileIndex(hash, part.Snapshot(),
                reachable ? file.Select(tree => Reachability.Index(compilation.GetSemanticModel(tree), token, generated, external)).ToArray() : null);
        });
        return (new ProjectIndex(new(files, StringComparer.Ordinal)), bound);
    }

    /// <summary>
    /// Some changes need the compilation: a using directive affects names, a global alias can rename an attribute or a base
    /// type, and a generator can use a type without naming it.
    /// </summary>
    /// <param name="generated">The generated files whose output may differ from that of the merge base.</param>
    /// <param name="project">The project of the compilation, or null to check the aliases against every changed file.</param>
    internal static void ResolveChanges(SourceImpact source, Compilation compilation, IReadOnlySet<string> generated, CancellationToken token,
        ProjectInfo? project = null)
    {
        source.ResolveAliases(compilation, project, token);
        source.ResolveBases(compilation, project, token);
        var imports = source.ImportFiles.ToDictionary(Path.GetFullPath, file => file, Repository.PathsComparer);
        var moved = source.MovedFiles.ToDictionary(Path.GetFullPath, file => file, Repository.PathsComparer);
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (imports.TryGetValue(tree.FilePath, out var file))
            {
                source.ResolveImports(file, compilation.GetSemanticModel(tree), token);
            }

            if (moved.TryGetValue(tree.FilePath, out file))
            {
                source.ResolveCallerLines(file, compilation.GetSemanticModel(tree), token);
            }
        }

        if (!source.ComparesGenerated)
        {
            return;
        }

        foreach (var tree in compilation.SyntaxTrees.Where(tree => generated.Contains(tree.FilePath) && !Reachability.NamesItsInputs(tree.FilePath)))
        {
            // Without a changed type, nothing else made the change type-level, and the members below count only at that level.
            source.GeneratedChanged();
            var model = compilation.GetSemanticModel(tree);
            // Only the declarations that differ, such as the factory of MessagePack when an added message type only adds a branch
            // to one method. A call that passes the line it is on can pass another one now, which the comparison does not see.
            if (source.TakeGeneratedChanges(tree.FilePath) is { } changes && !Reachability.PassesCallerInfo(model, token))
            {
                source.Touched.Members.UnionWith(Reachability.DeclaredMembers(model, token).Where(key =>
                    changes.Members.Contains(key) || changes.Types.Contains(key[..key.IndexOf("::", StringComparison.Ordinal)])));
                source.Touched.Types.UnionWith(changes.Types);
                continue;
            }

            source.Touched.Members.UnionWith(Reachability.DeclaredMembers(model, token));
            source.Touched.Types.UnionWith(Reachability.DeclaredTypes(tree.GetRoot(token)));
        }
    }

    /// <summary>
    /// The solution with the changed files of the merge base. Null when a deleted file has no project to go back to.
    /// A file of a project outside the solution, such as another test project, is left out: it is not an input of
    /// any project the solution loads, so it cannot change what they compile or generate.
    /// </summary>
    /// <param name="originals">The merge base version of each changed file, or null for an added file.</param>
    internal static Solution? Before(Solution solution, IReadOnlyDictionary<string, string?> originals, IReadOnlyCollection<ProjectInfo> repository)
    {
        foreach (var (file, original) in originals)
        {
            var path = Path.GetFullPath(file);
            var documents = solution.GetDocumentIdsWithFilePath(path);
            if (documents.Length > 0)
            {
                foreach (var document in documents)
                {
                    solution = original == null ? solution.RemoveDocument(document) : solution.WithDocumentText(document, SourceText.From(original, Encoding.UTF8));
                }

                continue;
            }

            if (original == null)
            {
                continue;
            }

            // A deleted file, or one of a project that the solution does not load. Projects list the files of the merge base among
            // their inputs.
            var owners = repository.Where(project => project.Inputs.Contains(file)).Select(project => Path.GetFullPath(project.Path)).ToHashSet(Repository.PathsComparer);
            if (owners.Count == 0)
            {
                return null;
            }

            foreach (var project in solution.Projects.Where(project => project.FilePath != null && owners.Contains(project.FilePath)))
            {
                solution = solution.AddDocument(DocumentId.CreateNewId(project.Id), Path.GetFileName(path), SourceText.From(original, Encoding.UTF8), filePath: path);
            }
        }

        return solution;
    }

    /// <summary>
    /// Runs the generators of the project on the merge base, and returns the generated files that differ, of those it is asked
    /// about. What only the merge base generated counts as changed at once. Returns all of them when that cannot be run.
    /// </summary>
    internal static async Task<IReadOnlySet<string>> ChangedGeneratedAsync(SourceImpact source, Project project, Solution? before,
        IReadOnlySet<string> candidates, CancellationToken token)
    {
        // Run even without candidates: a generator can stop writing a file, which only the merge base then has.
        if (before?.GetProject(project.Id) is not { } old)
        {
            // Nothing to compare with: an initializer of the output may have dropped a registration.
            source.Touched.MayHaveDropped |= candidates.Count > 0;
            return candidates;
        }

        try
        {
            var previous = new Dictionary<string, SyntaxTree>(StringComparer.Ordinal);
            foreach (var document in await old.GetSourceGeneratedDocumentsAsync(token))
            {
                if (await document.GetSyntaxTreeAsync(token) is { } tree)
                {
                    previous[tree.FilePath] = tree;
                }
            }

            var changed = new HashSet<string>(StringComparer.Ordinal);
            var current = new HashSet<string>(StringComparer.Ordinal);
            foreach (var document in await project.GetSourceGeneratedDocumentsAsync(token))
            {
                if (await document.GetSyntaxTreeAsync(token) is not { } tree)
                {
                    continue;
                }

                current.Add(tree.FilePath);
                // The whole text: version attributes, the line that CallerLineNumber passes on and the text that
                // CallerArgumentExpression passes on all count.
                if (candidates.Contains(tree.FilePath) && (!previous.TryGetValue(tree.FilePath, out var earlier) ||
                        !earlier.GetText(token).ContentEquals(tree.GetText(token))))
                {
                    changed.Add(tree.FilePath);
                    source.RecordDropped(earlier?.GetRoot(token) ?? CSharpSyntaxTree.ParseText("").GetRoot(token), tree.GetRoot(token));

                    // New output can declare a constructor of a partial type that existed already.
                    source.RecordInitialization(earlier?.GetRoot(token) ?? CSharpSyntaxTree.ParseText("").GetRoot(token), tree.GetRoot(token));
                    source.CompareGenerated(tree.FilePath, earlier, tree, token);
                }
            }

            var removed = previous.Where(pair => !current.Contains(pair.Key) && !Reachability.NamesItsInputs(pair.Key)).ToArray();
            // A removed file may have registered types that no current initializer registers, or have declared a constructor of a
            // partial type that lives on.
            source.Touched.MayHaveDropped |= removed.Length > 0;
            if (removed.Length > 0)
            {
                // Output that is gone differs from the merge base too, which the comparison of the sources did not see.
                source.GeneratedChanged();
            }

            foreach (var (_, tree) in removed)
            {
                source.RecordInitialization(tree.GetRoot(token), CSharpSyntaxTree.ParseText("").GetRoot(token));
            }

            if (removed.Length > 0 && await old.GetCompilationAsync(token) is { } compilation)
            {
                foreach (var (_, tree) in removed)
                {
                    source.Touched.Members.UnionWith(Reachability.DeclaredMembers(compilation.GetSemanticModel(tree), token));
                    source.Touched.Types.UnionWith(Reachability.DeclaredTypes(tree.GetRoot(token)));
                }
            }

            return changed;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Cannot run the source generators of {project.Name} on the merge base. Counting their output as changed. {error.Message}");
            source.Touched.MayHaveDropped |= candidates.Count > 0;
            return candidates;
        }
    }

    /// <summary>
    /// The names that the merge base output of the project's generators referenced, for each of the given generated files: empty
    /// for a file that the merge base did not generate, and left out when they cannot be read. Null when that output cannot be
    /// produced.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, HashSet<string>>?> GeneratedReferencesAsync(Project project, Solution? before,
        IReadOnlyCollection<string> paths, CancellationToken token)
    {
        if (before?.GetProject(project.Id) is not { } old)
        {
            return null;
        }

        try
        {
            var generated = new HashSet<string>(StringComparer.Ordinal);
            foreach (var document in await old.GetSourceGeneratedDocumentsAsync(token))
            {
                if (await document.GetSyntaxTreeAsync(token) is { } tree)
                {
                    generated.Add(tree.FilePath);
                }
            }

            var compilation = paths.Any(generated.Contains) ? await old.GetCompilationAsync(token) : null;
            var references = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                if (!generated.Contains(path))
                {
                    references[path] = [];
                }
                else if (compilation?.SyntaxTrees.FirstOrDefault(tree => tree.FilePath == path) is { } tree)
                {
                    var index = new SourceImpact();
                    index.Index(compilation.GetSemanticModel(tree), token);
                    references[path] = index.Snapshot().ReferencedNames;
                }
            }

            return references;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Cannot run the source generators of {project.Name} on the merge base. Rebinding the names of their output. {error.Message}");
            return null;
        }
    }

    // A source generator that is not known to name what its output depends on.
    private static bool CollectsTypes(AnalyzerReference reference) => reference.GetGenerators(LanguageNames.CSharp).Length > 0 &&
        !Reachability.NamesItsInputs(Path.Combine(reference.FullPath is { } path ? Path.GetFileNameWithoutExtension(path) : reference.Display, "Generator", "File.g.cs"));

    /// <summary>
    /// A key for what a project of the repository builds: the content of the inputs of the project, the assemblies it references by
    /// path, and its references inside the repository. Unlike the built file, it stays the same when a commit only changes the version
    /// that the build writes into it. Null when the build also uses a project that the repository does not evaluate, such as one
    /// outside it: what that one is built from is not known.
    /// </summary>
    internal static string? SourceStamp(ProjectInfo project, IReadOnlyDictionary<string, ProjectInfo> projects, string root)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var seen = new HashSet<string>(Repository.PathsComparer);
        var pending = new Stack<ProjectInfo>([project]);
        var inputs = new SortedSet<string>(StringComparer.Ordinal);
        var binaries = new HashSet<string>(Repository.PathsComparer);
        var packages = new SortedSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current.Path))
            {
                continue;
            }

            inputs.Add(current.Path);
            inputs.UnionWith(current.Inputs);
            inputs.UnionWith(current.BinaryReferences);
            binaries.UnionWith(current.BinaryReferences);
            packages.UnionWith(current.RestoreAssets);
            foreach (var reference in current.References)
            {
                if (!projects.TryGetValue(reference, out var dependency))
                {
                    return null;
                }

                pending.Push(dependency);
            }
        }

        foreach (var input in inputs)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(input + "\0"));
            var path = Path.GetFullPath(input, root);
            if (!File.Exists(path))
            {
                continue;
            }

            // Files outside the repository, such as those of the SDK, change with their path, unless the project references them as
            // assemblies, which a build elsewhere can replace.
            if (!IsExternalProject(root, path))
            {
                hash.AppendData(SHA256.HashData(File.ReadAllBytes(path)));
            }
            else if (binaries.Contains(input))
            {
                hash.AppendData(Encoding.UTF8.GetBytes(File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0"));
            }
        }

        // The packages that restore resolved, which a floating version can change without an edit. Not the rest of the file, which
        // can carry the version of the project.
        foreach (var assets in packages)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(assets + "\0"));
            var path = Path.GetFullPath(assets, root);
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(path));
                if (document.RootElement.TryGetProperty("libraries", out var libraries))
                {
                    // Projects of the repository are hashed by their inputs, and their version can change on every commit.
                    foreach (var library in libraries.EnumerateObject()
                                 .Where(library => library.Value.ValueKind != JsonValueKind.Object ||
                                     !library.Value.TryGetProperty("type", out var type) || type.GetString() != "project")
                                 .Select(library => library.Name).Order(StringComparer.Ordinal))
                    {
                        hash.AppendData(Encoding.UTF8.GetBytes(library + "\0"));
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0"));
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The project of the repository whose build writes this file, such as an analyzer.</summary>
    internal static ProjectInfo? Builder(string file, IEnumerable<ProjectInfo> projects, string root)
    {
        var path = Path.GetFullPath(file, root);
        return projects.FirstOrDefault(project => project.Outputs.Any(output => Repository.PathsComparer.Equals(Path.GetFullPath(output, root), path))) ??
            // The build can also reference it in the intermediate directory of the project, the innermost one that has such an output. A
            // file of that name elsewhere, such as a vendored copy, is not known to come from the project.
            projects.Where(project => project.Outputs.Any(output => string.Equals(Path.GetFileName(output), Path.GetFileName(path), Repository.PathComparison)) &&
                path.StartsWith(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(project.Path, root))!, "obj") + Path.DirectorySeparatorChar, Repository.PathComparison))
                .MaxBy(project => Path.GetFullPath(project.Path, root).Length);
    }

    // Each worker keeps bound code in memory. On 18 cores, more than four were no faster and used more memory.
    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount, 1, 4);

    // Generated files can lack a unique path.
    private static IEnumerable<IGrouping<string, SyntaxTree>> Files(Compilation compilation) =>
        compilation.SyntaxTrees.GroupBy(tree => tree.FilePath, StringComparer.Ordinal);

    // With an unchanged surface, an edited body can only introduce errors in its own file.
    private static async ValueTask<Diagnostic?> FirstErrorAsync(Project project, Compilation compilation, ProjectIndex cached,
        IReadOnlyDictionary<string, string> hashes, CancellationToken token)
    {
        foreach (var file in Files(compilation))
        {
            if (cached.Files.GetValueOrDefault(file.Key)?.Hash == hashes[file.Key])
            {
                continue;
            }

            foreach (var tree in file)
            {
                var error = compilation.GetSemanticModel(tree).GetDiagnostics(cancellationToken: token)
                    .FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsSuppressed);
                if (error != null)
                {
                    // Suppressors run on the whole compilation.
                    return error.IsWarningAsError ? await FirstErrorAsync(project, compilation, token) : error;
                }
            }
        }

        return null;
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

    public async Task<SourceImpact> LoadAsync(SourceImpact source, ProjectInfo[] projects, ProjectInfo[] repository,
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
                // Packages such as Verify compile the solution path into the project. Keep it stable for
                // the same scope, or those projects and their dependents miss the cache on every run.
                var scope = string.Join("\n", projects.Select(p => Path.GetFullPath(p.Path)).Order(StringComparer.Ordinal));
                var directory = Directory.CreateDirectory(Path.Combine(cache, "workspace", CacheFile.Digest(scope)[..16])).FullName;
                var file = Path.Combine(directory, "Impact.slnx");
                await TestIndex.SaveAsync(file, new XElement("Solution", projects.Select(p =>
                    new XElement("Project", new XAttribute("Path", Path.GetRelativePath(directory, Path.GetFullPath(p.Path)))))).ToString());
                await workspace.OpenSolutionAsync(file, cancellationToken: token);
            }

            var solution = workspace.CurrentSolution;
            var loaded = solution.Projects.Select(p => p.FilePath).ToHashSet(Repository.PathsComparer);
            if (Failed())
            {
                Console.Error.WriteLine("Incomplete semantic workspace. Keeping project-level selection.");
                return source.Fallback();
            }

            foreach (var missing in projects.Select(p => Path.GetFullPath(p.Path)).Where(path => !loaded.Contains(path)))
            {
                Unresolve(missing, $"Cannot load {missing}.");
            }

            if (progress)
            {
                Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} workspace loaded ({solution.ProjectIds.Count} projects including external references and target frameworks).");
            }

            var graph = solution.GetProjectDependencyGraph();
            var stamps = new Dictionary<ProjectId, string>();
            var root = Environment.CurrentDirectory;
            var byPath = repository.ToDictionary(p => p.Path, Repository.PathsComparer);
            var byFullPath = repository.GroupBy(p => Path.GetFullPath(p.Path, root), Repository.PathsComparer).ToDictionary(g => g.Key, g => g.First(), Repository.PathsComparer);
            var changes = new ChangeScope(repository, source.Files.ToArray(), source);
            var sourceStamps = new Dictionary<string, string?>(Repository.PathsComparer);
            Solution? before = null;
            var beforeLoaded = false;
            foreach (var id in graph.GetTopologicallySortedProjects(token))
            {
                var project = solution.GetProject(id)!;
                // Selection keeps every dependent of an unresolved project, so do not analyze them either.
                // Without a stamp, this also reaches dependents through a project outside the repository.
                if (source.Unresolved.Contains(project.FilePath!) || project.ProjectReferences.Any(r => !stamps.ContainsKey(r.ProjectId)))
                {
                    source.Unresolved.Add(project.FilePath!);
                    continue;
                }

                if (project.FilePath is { } location && IsExternalProject(Environment.CurrentDirectory, location))
                {
                    stamps[id] = project.Version.ToString();
                    continue;
                }

                if (project.Language != LanguageNames.CSharp || await project.GetCompilationAsync(token) is not CSharpCompilation compilation)
                {
                    Unresolve(project.FilePath!, $"Cannot resolve {project.Name}.");
                    continue;
                }

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
                Add(typeof(WorkspaceAnalysis).Assembly.ManifestModule.ModuleVersionId.ToString());
                Add(typeof(SourceImpact).Assembly.ManifestModule.ModuleVersionId.ToString());
                Add(project.FilePath!);
                Add(reachable.ToString());
                // Reachability treats the code of these projects as a library, because they are not indexed. One compilation cannot
                // reference two assemblies with the same simple name, but another project inside the repository can share the name.
                var external = graph.GetProjectsThatThisProjectTransitivelyDependsOn(id).Select(solution.GetProject)
                    .Where(reference => reference?.FilePath is { } path && IsExternalProject(Environment.CurrentDirectory, path))
                    .Select(reference => reference!.AssemblyName).ToHashSet(StringComparer.Ordinal);
                foreach (var name in external.Order(StringComparer.Ordinal))
                {
                    Add(name);
                }
                Add(compilation.AssemblyName ?? "");
                Add(compilation.Options.OutputKind.ToString());
                Add(compilation.Options.OptimizationLevel.ToString());
                Add(compilation.Options.WarningLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Add(compilation.Options.NullableContextOptions.ToString());
                Add(compilation.Options.AllowUnsafe.ToString());
                Add(compilation.Options.CheckOverflow.ToString());
                Add(compilation.Options.Platform.ToString());
                Add(compilation.Options.GeneralDiagnosticOption.ToString());
                foreach (var option in compilation.Options.SpecificDiagnosticOptions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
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

                // Suppressors can change whether a compilation is safe to cache. A commit rebuilds an analyzer of the repository with a new
                // version, so use what it is built from.
                foreach (var analyzer in project.AnalyzerReferences)
                {
                    if (analyzer.FullPath is { } path)
                    {
                        Add(path);
                        if (Builder(path, repository, root) is { } builder)
                        {
                            if (!sourceStamps.TryGetValue(builder.Path, out var stamp))
                            {
                                sourceStamps[builder.Path] = stamp = SourceStamp(builder, byPath, root);
                            }

                            Add(stamp ?? File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            Add(File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }
                    }
                }

                foreach (var document in project.AnalyzerConfigDocuments.Concat<TextDocument>(project.AdditionalDocuments))
                {
                    Add(document.FilePath ?? document.Name);
                    hash.AppendData((await document.GetTextAsync(token)).GetChecksum().AsSpan());
                }

                AppendSurface(hash, compilation.SyntaxTrees, token);

                var key = Convert.ToHexString(hash.GetHashAndReset());
                var file = Path.Combine(cache, $"symbols-{key}.bin");
                var cached = await CacheFile.ReadAsync<ProjectIndex>(file, token);
                // Binding every method body for diagnostics dwarfs reading a warm call index.
                // Only successful compilations can publish one, including generated trees.
                var hashes = HashFiles(compilation, token);
                var diagnostic = cached == null
                    ? await FirstErrorAsync(project, compilation, token)
                    : await FirstErrorAsync(project, compilation, cached, hashes, token);
                if (diagnostic != null)
                {
                    Unresolve(project.FilePath!, $"Cannot resolve {project.Name}. {diagnostic}");
                    continue;
                }

                stamps[id] = key;
                var generated = new HashSet<string>(StringComparer.Ordinal);
                // --semantic alone needs the output too after an edit of only comments, which a generator can write into code.
                foreach (var document in reachable || source.ComparesGenerated ? await project.GetSourceGeneratedDocumentsAsync(token) : [])
                {
                    if (await document.GetSyntaxTreeAsync(token) is { } tree)
                    {
                        generated.Add(tree.FilePath);
                    }
                }

                var (index, bound) = Refresh(compilation, cached, hashes, token, reachable, generated, external);
                FilesIndexed += bound;
                if (cached == null)
                {
                    CacheMisses++;
                }
                else
                {
                    CacheHits++;
                }

                if (cached == null || bound > 0)
                {
                    await CacheFile.WriteAsync(file, index, token);
                }

                // A changed name only binds differently in projects that can use the file that changed it.
                IReadOnlySet<string>? visible = byFullPath.TryGetValue(project.FilePath!, out var info) ? changes.Relevant(info) : null;
                foreach (var (path, part) in index.Files)
                {
                    source.MergeFile(compilation.AssemblyName!, part.Index, part.Reach ?? [], visible, generated.Contains(path) ? path : null, compilation);
                }

                if (source.PendingRebinds is { Count: > 0 } pending)
                {
                    if (!beforeLoaded)
                    {
                        beforeLoaded = true;
                        before = Before(solution, source.Originals, repository);
                    }

                    source.ResolveRebinds(await GeneratedReferencesAsync(project, before, pending, token));
                }

                // Only compare the output of generators that can depend on what they do not name, for projects that can see a change.
                // Such a generator can also have stopped writing a file, so compare when it has no output too.
                var unnamed = generated.Where(path => !Reachability.NamesItsInputs(path)).ToHashSet(StringComparer.Ordinal);
                if (source.ComparesGenerated && (unnamed.Count > 0 || project.AnalyzerReferences.Any(CollectsTypes)))
                {
                    if (visible is { Count: 0 })
                    {
                        unnamed.Clear();
                    }
                    else
                    {
                        if (!beforeLoaded)
                        {
                            beforeLoaded = true;
                            before = Before(solution, source.Originals, repository);
                        }

                        unnamed = (await ChangedGeneratedAsync(source, project, before, unnamed, token)).ToHashSet(StringComparer.Ordinal);
                    }
                }

                ResolveChanges(source, compilation, unnamed, token, info);
            }

            return Failed() ? source.Fallback() : source;

            void Unresolve(string path, string reason)
            {
                source.Unresolved.Add(path);
                Console.Error.WriteLine($"{reason} Keeping project-level selection for {Path.GetFileNameWithoutExtension(path)} and its dependents.");
            }

            // A failure that names no project in the repository could affect all of them.
            bool Failed()
            {
                var failed = false;
                while (failures.TryDequeue(out var message))
                {
                    // Restore warnings do not affect the compilation. FirstErrorAsync still checks that it binds.
                    if (IsRestoreWarning(message, RestoreAssets(projects, workspace.CurrentSolution), loadStarted))
                    {
                        continue;
                    }

                    var named = repository.Select(p => Path.GetFullPath(p.Path))
                        .Where(path => message.Contains(path, Repository.PathComparison)).ToArray();
                    foreach (var path in named)
                    {
                        Unresolve(path, message);
                    }

                    if (named.Length == 0)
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
            return source.Fallback();
        }
    }
}
