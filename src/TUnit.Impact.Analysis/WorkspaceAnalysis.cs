using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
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
    internal double WorkspaceLoadMs { get; private set; }
    internal double CompilationMs { get; private set; }
    internal double GeneratorMs { get; private set; }
    internal double BindingMs { get; private set; }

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

    // Call indexes of one project, per file. Hash covers the whole file; Surface enables symbol-level invalidation (#8201).
    internal sealed record FileIndex(
        string Hash,
        SourceImpact.CallIndex Index,
        Reachability.Part[]? Reach = null,
        string? RawSha256 = null,
        WorkspaceCache.FileSurface? Surface = null,
        bool IsGenerated = false);

    internal sealed record ProjectIndex(
        Dictionary<string, FileIndex> Files,
        string CompilationKey = "",
        string GeneratedInputKey = "",
        Dictionary<string, string>? GeneratedSources = null,
        string DependencySurfaceKey = "");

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
    internal static byte[] Digest(SyntaxTree tree, bool bodies, CancellationToken token)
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
        IReadOnlySet<string>? external = null, string? root = null,
        IReadOnlySet<string>? invalidatedNames = null, IReadOnlySet<string>? invalidatedBaseTypes = null,
        bool forceRebindAll = false, IReadOnlyDictionary<string, string>? rawHashes = null,
        IReadOnlyDictionary<string, WorkspaceCache.FileSurface>? surfaces = null,
        string compilationKey = "", string generatedInputKey = "", Dictionary<string, string>? generatedSources = null,
        IReadOnlyDictionary<string, string>? generatedPathMap = null)
    {
        var files = new ConcurrentDictionary<string, FileIndex>(StringComparer.Ordinal);
        var bound = 0;
        // Lazily: most refreshes extract no surface, and those that do share one scan of the project's global aliases.
        var managerAliases = new Lazy<HashSet<string>>(() => WorkspaceCache.ProjectManagerAliases(compilation.SyntaxTrees, token));
        var managerHolders = new Lazy<HashSet<string>>(() => WorkspaceCache.ProjectManagerHolders(compilation.SyntaxTrees, managerAliases.Value, token));
        // Binding is independent per file, and far slower than everything else on a cold cache.
        Parallel.ForEach(Files(compilation), new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Workers }, file =>
        {
            var isGen = generated?.Contains(file.Key) == true ||
                (generatedPathMap != null && generatedPathMap.ContainsKey(file.Key));
            var key = isGen && generatedPathMap != null && generatedPathMap.TryGetValue(file.Key, out var mappedGen)
                ? mappedGen
                : root != null
                    ? (isGen ? WorkspaceCache.NormalizeGeneratedPath(file.Key, null, root) : WorkspaceCache.NormalizePath(file.Key, root))
                    : file.Key;
            isGen |= generated?.Contains(key) == true;
            var hash = hashes[file.Key];
            var rawHash = rawHashes != null && rawHashes.TryGetValue(key, out var rh) ? rh : null;
            var surface = surfaces != null && surfaces.TryGetValue(key, out var sf) ? sf : null;

            if (!forceRebindAll &&
                cached?.Files.GetValueOrDefault(key) is { } previous &&
                previous.Hash == hash &&
                (!reachable || previous.Reach != null) &&
                !NeedsRebindForSurface(previous, invalidatedNames, invalidatedBaseTypes))
            {
                // Update lightweight metadata (raw hash / surface) without rebinding when only formatting or version attributes changed.
                if (rawHash != previous.RawSha256 || (surface != null && previous.Surface == null) || isGen != previous.IsGenerated)
                {
                    files[key] = previous with
                    {
                        RawSha256 = rawHash ?? previous.RawSha256,
                        Surface = surface ?? previous.Surface,
                        IsGenerated = isGen
                    };
                }
                else
                {
                    files[key] = previous;
                }

                return;
            }

            Interlocked.Increment(ref bound);
            var part = new SourceImpact();
            foreach (var tree in file)
            {
                part.Index(compilation.GetSemanticModel(tree), token);
            }

            if (surface == null && root != null)
            {
                var surfHash = string.Join(",", file.Select(tree => Convert.ToHexString(Digest(tree, false, token))).Order(StringComparer.Ordinal));
                surface = WorkspaceCache.ExtractSurface(file.ToArray(), surfHash, token, managerAliases.Value, managerHolders.Value);
            }

            files[key] = new FileIndex(hash, part.Snapshot(),
                reachable ? file.Select(tree => Reachability.Index(compilation.GetSemanticModel(tree), token, generated, external)).ToArray() : null,
                rawHash, surface, isGen);
        });
        return (new ProjectIndex(new(files, StringComparer.Ordinal), compilationKey, generatedInputKey, generatedSources), bound);
    }

    internal static bool NeedsRebindForSurface(FileIndex cachedFile, IReadOnlySet<string>? invalidatedNames,
        IReadOnlySet<string>? invalidatedBaseTypes)
    {
        if (invalidatedNames is { Count: > 0 } && cachedFile.Index.ReferencedNames.Overlaps(invalidatedNames))
        {
            return true;
        }

        if (invalidatedBaseTypes is { Count: > 0 } && cachedFile.Reach != null)
        {
            foreach (var part in cachedFile.Reach)
            {
                foreach (var member in part.Members.Values)
                {
                    if (member.Uses.Overlaps(invalidatedBaseTypes))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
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

        source.ResolveRemovedGenerated(compilation, token);

        // After ResolveImports, which can mark the entry point of a file whose statements read the same.
        var topLevel = source.TopLevelFiles.Select(Path.GetFullPath).ToHashSet(Repository.PathsComparer);
        if (compilation.SyntaxTrees.Any(tree => topLevel.Contains(tree.FilePath)))
        {
            source.ResolveEntryPoint(compilation);
        }

        if (!source.ComparesGenerated)
        {
            return;
        }

        foreach (var tree in compilation.SyntaxTrees.Where(tree => generated.Contains(tree.FilePath) &&
            (source.HasAnalyzerInputChanges || !Reachability.NamesItsInputs(tree.FilePath))))
        {
            // Without a changed type, nothing else made the change type-level, and the members below count only at that level.
            source.GeneratedChanged();
            var model = compilation.GetSemanticModel(tree);
            // Only the declarations that differ, such as the factory of MessagePack when an added message type only adds a branch
            // to one method. A call that passes the line it is on can pass another one now, which the comparison does not see.
            if (source.TakeGeneratedChanges(tree.FilePath) is { } changes && !Reachability.PassesCallerInfo(model, token))
            {
                if (changes.Members.Contains(SourceImpact.TopLevelEntryPoint))
                {
                    source.ResolveEntryPoint(compilation);
                }

                source.Touched.Members.UnionWith(Reachability.DeclaredMembers(model, token).Where(key =>
                    changes.Members.Contains(key) || changes.Types.Contains(key[..key.IndexOf("::", StringComparison.Ordinal)])));
                source.Touched.Types.UnionWith(changes.Types);
                continue;
            }

            source.Touched.Members.UnionWith(Reachability.DeclaredMembers(model, token));
            source.Touched.Types.UnionWith(Reachability.DeclaredTypes(tree.GetRoot(token)));
            source.Touched.MayLoseMvcTypes = true;
            if (tree.GetRoot(token) is CompilationUnitSyntax unit && unit.Members.Any(SyntaxKind.GlobalStatement))
            {
                source.ResolveEntryPoint(compilation);
            }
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
            var matched = false;
            var handled = new HashSet<DocumentId>();
            foreach (var document in solution.GetDocumentIdsWithFilePath(path))
            {
                handled.Add(document);
                matched = true;
                if (solution.ContainsDocument(document))
                {
                    solution = original == null ? solution.RemoveDocument(document) : solution.WithDocumentText(document, SourceText.From(original, Encoding.UTF8));
                }
                else if (solution.ContainsAdditionalDocument(document))
                {
                    solution = original == null ? solution.RemoveAdditionalDocument(document) : solution.WithAdditionalDocumentText(document, SourceText.From(original, Encoding.UTF8));
                }
                else if (solution.ContainsAnalyzerConfigDocument(document))
                {
                    solution = original == null ? solution.RemoveAnalyzerConfigDocument(document) : solution.WithAnalyzerConfigDocumentText(document, SourceText.From(original, Encoding.UTF8));
                }
            }

            var additional = solution.Projects.SelectMany(p => p.AdditionalDocuments)
                .Where(d => !handled.Contains(d.Id) && d.FilePath != null && Repository.PathsComparer.Equals(d.FilePath, path))
                .Select(d => d.Id).ToArray();
            if (additional.Length > 0)
            {
                matched = true;
                foreach (var document in additional)
                {
                    solution = original == null ? solution.RemoveAdditionalDocument(document) : solution.WithAdditionalDocumentText(document, SourceText.From(original, Encoding.UTF8));
                }
            }

            var configs = solution.Projects.SelectMany(p => p.AnalyzerConfigDocuments)
                .Where(d => !handled.Contains(d.Id) && d.FilePath != null && Repository.PathsComparer.Equals(d.FilePath, path))
                .Select(d => d.Id).ToArray();
            if (configs.Length > 0)
            {
                matched = true;
                foreach (var document in configs)
                {
                    solution = original == null ? solution.RemoveAnalyzerConfigDocument(document) : solution.WithAnalyzerConfigDocumentText(document, SourceText.From(original, Encoding.UTF8));
                }
            }

            if (matched || original == null)
            {
                continue;
            }

            // A deleted file, or one of a project that the solution does not load. Projects list the files of the merge base among
            // their inputs.
            var ownerInfos = repository.Where(project => project.Inputs.Contains(file)).ToArray();
            if (ownerInfos.Length == 0)
            {
                if (file.EndsWith(".cs", StringComparison.Ordinal))
                {
                    return null;
                }

                continue;
            }

            var owners = ownerInfos.Select(project => Path.GetFullPath(project.Path)).ToHashSet(Repository.PathsComparer);
            foreach (var project in solution.Projects.Where(project => project.FilePath != null && owners.Contains(project.FilePath)))
            {
                // Restore the file in every role that the project's evaluation gave it, not by its extension or contents: a C# file
                // listed only in AdditionalFiles is read by generators, not compiled, and an AdditionalFiles entry can hold config text.
                var infos = ownerInfos.Where(o => Repository.PathsComparer.Equals(Path.GetFullPath(o.Path), project.FilePath)).ToArray();
                var analyzerInput = infos.Any(o => o.AnalyzerInputs.Contains(file));
                var asConfig = infos.Any(o => o.AnalyzerConfigs.Contains(file));
                var asAdditional = infos.Any(o => o.AdditionalFiles.Contains(file));
                if (analyzerInput && !asConfig && !asAdditional)
                {
                    // An analyzer input without a recorded role: a config names itself, anything else is an additional file.
                    asConfig = IsAnalyzerConfig(path, original);
                    asAdditional = !asConfig;
                }

                // A deleted file is no longer a current Compile item, so the merge base's membership decides. A C# file that no
                // analyzer reads keeps its default role.
                var asSource = file.EndsWith(".cs", StringComparison.Ordinal) &&
                               (!analyzerInput || infos.Any(o => o.Sources.Contains(file) || o.BaselineSources.Contains(file)));
                if (!analyzerInput && !asSource && IsAnalyzerConfig(path, original))
                {
                    // A config the project does not list, such as an .editorconfig above a project that the graph did not see.
                    asConfig = true;
                }

                var text = SourceText.From(original, Encoding.UTF8);
                if (asSource)
                {
                    solution = solution.AddDocument(DocumentId.CreateNewId(project.Id), Path.GetFileName(path), text, filePath: path);
                }

                if (asConfig)
                {
                    solution = solution.AddAnalyzerConfigDocument(DocumentId.CreateNewId(project.Id), Path.GetFileName(path), text, filePath: path);
                }

                if (asAdditional)
                {
                    solution = solution.AddAdditionalDocument(DocumentId.CreateNewId(project.Id), Path.GetFileName(path), text, filePath: path);
                }
            }
        }

        return solution;
    }

    /// <summary>
    /// Whether a deleted file was an analyzer config: an .editorconfig, or a global config, which a project can list under any
    /// name in GlobalAnalyzerConfigFiles. A global config names itself with <c>is_global = true</c>.
    /// </summary>
    internal static bool IsAnalyzerConfig(string path, string text)
    {
        var name = Path.GetFileName(path);
        if (name.Equals(".editorconfig", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".globalconfig", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            if (trimmed.IsEmpty || trimmed[0] is '#' or ';')
            {
                continue;
            }

            // The key must come before any section.
            if (trimmed[0] == '[')
            {
                return false;
            }

            var equals = trimmed.IndexOf('=');
            if (equals > 0 && trimmed[..equals].Trim().Equals("is_global", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[(equals + 1)..].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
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
            // Nothing to compare with: an initializer of the output may have dropped a registration, or a type a base. The output with
            // that base can be gone, so this does not depend on the current output.
            source.Touched.MayHaveDropped |= candidates.Count > 0;
            source.RecordBases(true);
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

            Compilation? oldCompilation = null;
            var oldCompilationLoaded = false;
            async ValueTask<Compilation?> GetOldCompilationAsync()
            {
                if (!oldCompilationLoaded)
                {
                    oldCompilationLoaded = true;
                    oldCompilation = await old.GetCompilationAsync(token);
                }

                return oldCompilation;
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
                    var earlierRoot = earlier?.GetRoot(token) ?? CSharpSyntaxTree.ParseText("").GetRoot(token);
                    var currentRoot = tree.GetRoot(token);
                    SemanticModel? earlierModel = null;
                    if (earlier != null && SourceImpact.HasRemovedAttributedMethod(earlierRoot, currentRoot))
                    {
                        if (await GetOldCompilationAsync() is { } priorCompilation && priorCompilation.ContainsSyntaxTree(earlier))
                        {
                            earlierModel = priorCompilation.GetSemanticModel(earlier);
                        }
                        else
                        {
                            // Cannot resolve whether a removed attributed method was a [ModuleInitializer] (for example via a global alias).
                            source.Touched.MayHaveDropped = true;
                        }
                    }

                    source.RecordDropped(earlierRoot, currentRoot, earlierModel, token);

                    // New output can declare a constructor of a partial type that existed already.
                    source.RecordInitialization(earlierRoot, currentRoot);
                    source.RecordBases(TypeChanges.ChangesGeneratedBases(earlierRoot, currentRoot));
                    source.CompareGenerated(tree.FilePath, earlier, tree, token);
                }
            }

            var removed = previous.Where(pair => !current.Contains(pair.Key) &&
                (source.HasAnalyzerInputChanges || !Reachability.NamesItsInputs(pair.Key))).ToArray();
            if (removed.Length > 0)
            {
                // Output that is gone differs from the merge base too, which the comparison of the sources did not see.
                source.GeneratedChanged();
            }

            foreach (var (_, tree) in removed)
            {
                var gone = CSharpSyntaxTree.ParseText("").GetRoot(token);
                source.RecordInitialization(tree.GetRoot(token), gone);
                source.RecordBases(TypeChanges.ChangesGeneratedBases(tree.GetRoot(token), gone));
            }

            if (removed.Length > 0 && await GetOldCompilationAsync() is { } compilation)
            {
                foreach (var (_, tree) in removed)
                {
                    var model = compilation.GetSemanticModel(tree);
                    // Only a removed file that actually declared a [ModuleInitializer] could have dropped
                    // registrations that no current initializer declares (#8190).
                    if (tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>()
                        .Any(m => model.GetDeclaredSymbol(m, token)?.GetAttributes()
                            .Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.ModuleInitializerAttribute") == true))
                    {
                        source.Touched.MayHaveDropped = true;
                    }

                    source.Touched.Members.UnionWith(Reachability.DeclaredMembers(model, token));
                    source.Touched.Types.UnionWith(Reachability.DeclaredTypes(tree.GetRoot(token)));
                    source.Touched.MayLoseMvcTypes = true;
                }
            }
            else if (removed.Length > 0)
            {
                source.Touched.MayHaveDropped = true;
            }

            return changed;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Cannot run the source generators of {project.Name} on the merge base. Counting their output as changed. {error.Message}");
            source.Touched.MayHaveDropped |= candidates.Count > 0;
            source.RecordBases(true);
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
            var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var document in await old.GetSourceGeneratedDocumentsAsync(token))
            {
                if (await document.GetSyntaxTreeAsync(token) is { } tree)
                {
                    byPath[tree.FilePath] = tree.FilePath;
                    byPath[WorkspaceCache.NormalizeGeneratedPath(tree.FilePath, document.Name, "")] = tree.FilePath;
                }
            }

            var compilation = paths.Any(byPath.ContainsKey) ? await old.GetCompilationAsync(token) : null;
            var references = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                if (!byPath.TryGetValue(path, out var rawTreePath))
                {
                    references[path] = [];
                }
                else if (compilation?.SyntaxTrees.FirstOrDefault(tree => tree.FilePath == rawTreePath) is { } tree)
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
    /// <summary>
    /// The surface of every file in <paramref name="compilation"/>. A surface read before the compilation is reused only when it was
    /// taken from the same tokens the compilation holds: an edit between that read and the compilation's own read would otherwise
    /// publish a surface, a raw hash and bindings that describe different text.
    /// </summary>
    internal static Dictionary<string, WorkspaceCache.FileSurface> SurfacesForCompilation(Compilation compilation,
        IReadOnlyDictionary<string, string> compiledHashes, IReadOnlyDictionary<string, WorkspaceCache.FileSurface> readSurfaces,
        IReadOnlyDictionary<string, string> readTokenHashes, IReadOnlySet<string> generated, IReadOnlyDictionary<string, string> generatedPathMap,
        string root, CancellationToken token)
    {
        var surfaces = new Dictionary<string, WorkspaceCache.FileSurface>(StringComparer.Ordinal);
        var managerAliases = WorkspaceCache.ProjectManagerAliases(compilation.SyntaxTrees, token);
        var managerHolders = WorkspaceCache.ProjectManagerHolders(compilation.SyntaxTrees, managerAliases, token);
        foreach (var fileGroup in Files(compilation))
        {
            var normKey = generatedPathMap.TryGetValue(fileGroup.Key, out var mappedGen)
                ? mappedGen
                : WorkspaceCache.NormalizePath(fileGroup.Key, root);
            var sameText = !readTokenHashes.TryGetValue(normKey, out var readHash)
                || (compiledHashes.TryGetValue(fileGroup.Key, out var compiledHash) && compiledHash == readHash);
            if (sameText && readSurfaces.TryGetValue(normKey, out var existingSurface) && !generated.Contains(normKey))
            {
                surfaces[normKey] = existingSurface;
            }
            else
            {
                var surfHash = string.Join(",", fileGroup.Select(t => Convert.ToHexString(Digest(t, false, token))).Order(StringComparer.Ordinal));
                surfaces[normKey] = WorkspaceCache.ExtractSurface(fileGroup.ToArray(), surfHash, token, managerAliases, managerHolders);
            }
        }

        return surfaces;
    }

    private static IEnumerable<IGrouping<string, SyntaxTree>> Files(Compilation compilation) =>
        compilation.SyntaxTrees.GroupBy(tree => tree.FilePath, StringComparer.Ordinal);

    // The workspace references projects as source, so the compiler knows which of their methods are async and reports CS4014 for calls
    // that a build against their assemblies accepts. The warning does not change what a call binds to.
    private static bool IsError(Diagnostic diagnostic) =>
        diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsSuppressed && diagnostic.Id != "CS4014";

    // With an unchanged surface (or scoped symbol-level invalidation), only changed or symbol-invalidated files can introduce errors.
    internal static async ValueTask<Diagnostic?> FirstErrorAsync(Project project, Compilation compilation, ProjectIndex cached,
        IReadOnlyDictionary<string, string> hashes, CancellationToken token, string? root = null,
        IReadOnlySet<string>? invalidatedNames = null, IReadOnlySet<string>? invalidatedBaseTypes = null,
        IReadOnlyDictionary<string, string>? generatedPathMap = null)
    {
        foreach (var file in Files(compilation))
        {
            var key = generatedPathMap != null && generatedPathMap.TryGetValue(file.Key, out var mappedGen)
                ? mappedGen
                : root != null ? WorkspaceCache.NormalizePath(file.Key, root) : file.Key;
            if (cached.Files.GetValueOrDefault(key) is { } prev &&
                prev.Hash == hashes[file.Key] &&
                !NeedsRebindForSurface(prev, invalidatedNames, invalidatedBaseTypes))
            {
                continue;
            }

            foreach (var tree in file)
            {
                var error = compilation.GetSemanticModel(tree).GetDiagnostics(cancellationToken: token)
                    .FirstOrDefault(IsError);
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

    internal static async ValueTask<Diagnostic?> FirstErrorAsync(Project project, Compilation compilation, CancellationToken token)
    {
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

    private static string ComputePortableCompilationKey(
        string normalizedProjectPath,
        string assemblyName,
        string? targetFramework,
        string configuration,
        string? runtime,
        IEnumerable<string> externalAssemblyNames,
        int outputKind,
        int optimizationLevel,
        int warningLevel,
        int nullableContextOptions,
        bool allowUnsafe,
        bool checkOverflow,
        int platform,
        int generalDiagnosticOption,
        IEnumerable<KeyValuePair<string, int>> specificDiagnosticOptions,
        int languageVersion,
        IEnumerable<string> preprocessorSymbols,
        IEnumerable<(string TargetKey, IEnumerable<string> Aliases, bool Embed)> projectReferences,
        IEnumerable<(string Path, IEnumerable<string> Aliases, bool Embed)> metadataReferences,
        IEnumerable<string> analyzerPaths,
        IEnumerable<(string NormalizedPath, string ContentHash)> extraDocuments,
        ProjectInfo[] repository,
        IReadOnlyDictionary<string, ProjectInfo> byPath,
        Dictionary<string, string?> sourceStamps,
        string root)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));

        Add(WorkspaceCache.IndexSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(typeof(WorkspaceAnalysis).Assembly.ManifestModule.ModuleVersionId.ToString());
        Add(typeof(SourceImpact).Assembly.ManifestModule.ModuleVersionId.ToString());
        Add(normalizedProjectPath);
        Add(assemblyName);
        Add(targetFramework ?? "");
        Add(configuration);
        Add(runtime ?? "");
        foreach (var name in externalAssemblyNames.Order(StringComparer.Ordinal))
        {
            Add("EXT:" + name);
        }

        Add(outputKind.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(optimizationLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(warningLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(nullableContextOptions.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(allowUnsafe.ToString());
        Add(checkOverflow.ToString());
        Add(platform.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(generalDiagnosticOption.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var option in specificDiagnosticOptions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            Add(option.Key);
            Add(option.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Add(languageVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var sym in preprocessorSymbols.Order(StringComparer.Ordinal))
        {
            Add("DEF:" + sym);
        }

        foreach (var reference in ReferenceKeys(projectReferences))
        {
            Add("PR:" + reference);
        }

        foreach (var reference in ReferenceKeys(metadataReferences.Select(r =>
            (WorkspaceCache.PortableAssemblyStamp(r.Path), r.Aliases, r.Embed))))
        {
            Add("PE:" + reference);
        }

        var analyzerStamps = new List<string>();
        foreach (var path in analyzerPaths)
        {
            if (Builder(path, repository, root) is { } builder)
            {
                if (!sourceStamps.TryGetValue(builder.Path, out var stamp))
                {
                    sourceStamps[builder.Path] = stamp = SourceStamp(builder, byPath, root);
                }

                analyzerStamps.Add(builder.Path + "\0" + (stamp ?? WorkspaceCache.PortableAssemblyStamp(path)));
            }
            else
            {
                analyzerStamps.Add(WorkspaceCache.PortableAssemblyStamp(path));
            }
        }

        analyzerStamps.Sort(StringComparer.Ordinal);
        foreach (var stamp in analyzerStamps)
        {
            Add("AN:" + stamp);
        }

        foreach (var (docPath, docHash) in extraDocuments.OrderBy(d => d.NormalizedPath, StringComparer.Ordinal))
        {
            Add("DOC:" + docPath);
            Add(docHash);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Whether a refreshed index differs from the cached one and must be written. A refresh that rebinds nothing can still update a
    /// file's raw hash or surface (a formatting-only edit): without writing it, the next run sees the same byte change again and
    /// reruns the generators every time.
    /// </summary>
    internal static bool NeedsPublish(ProjectIndex? cached, ProjectIndex index, int bound) =>
        cached == null || bound > 0 ||
        cached.CompilationKey != index.CompilationKey ||
        cached.GeneratedInputKey != index.GeneratedInputKey ||
        cached.DependencySurfaceKey != index.DependencySurfaceKey ||
        cached.Files.Count != index.Files.Count ||
        index.Files.Any(pair => !cached.Files.TryGetValue(pair.Key, out var previous) || !ReferenceEquals(previous, pair.Value)) ||
        !SameGeneratedSources(cached.GeneratedSources, index.GeneratedSources);

    // Rerun generators can emit text that differs only in comments or formatting, which token hashes and binding counts ignore.
    private static bool SameGeneratedSources(Dictionary<string, string>? cached, Dictionary<string, string>? current)
    {
        if (ReferenceEquals(cached, current))
        {
            return true;
        }

        if (cached == null || current == null || cached.Count != current.Count)
        {
            return (cached?.Count ?? 0) == 0 && (current?.Count ?? 0) == 0;
        }

        foreach (var (path, text) in current)
        {
            if (!cached.TryGetValue(path, out var previous) || !string.Equals(previous, text, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the cached generated trees still describe the project's generator output. Token hashes, which the generated-input
    /// key uses, ignore comments and formatting that a generator can read, so changed bytes in a project with generators always
    /// count, and a project whose source bytes are unchanged can still skip its generators.
    /// </summary>
    internal static bool GeneratorInputsUnchanged(bool compilationKeyMatches, bool hasCachedGenerated, bool hasAnyGenerator,
        bool ownBytesChanged, bool generatedInputKeyMatches, bool ownInputsChanged, bool hasTypeCollector, bool dependencyInvalidatesAnyFile) =>
        compilationKeyMatches && hasCachedGenerated &&
        !(hasAnyGenerator && ownBytesChanged) &&
        (generatedInputKeyMatches || (!ownInputsChanged && !hasTypeCollector && !dependencyInvalidatesAnyFile));

    /// <summary>
    /// The SHA-256 of each source file's bytes, by normalized path, for the files that still hold the text the compilation indexed.
    /// The next run reuses a file's index without parsing it when the hash matches, so an edit since the text was read must leave
    /// the hash unset rather than pair new bytes with an old index.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, string>> IndexedRawHashesAsync(Compilation compilation, IReadOnlySet<string> generated,
        string root, CancellationToken token)
    {
        var hashes = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(compilation.SyntaxTrees.Where(t => !string.IsNullOrEmpty(t.FilePath) && !generated.Contains(t.FilePath)),
            new ParallelOptions { CancellationToken = token }, async (tree, ct) =>
            {
                if (WorkspaceCache.RawFileSha256IfMatches(tree.FilePath, await tree.GetTextAsync(ct)) is { } raw)
                {
                    hashes[WorkspaceCache.NormalizePath(tree.FilePath, root)] = raw;
                }
            });
        return hashes;
    }

    private static string ComputeGeneratedInputKey(string compilationKey, IEnumerable<(string NormalizedPath, string FileHash)> sourceFileHashes,
        IEnumerable<string> dependencySurfaceDigests)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
        Add(compilationKey);
        foreach (var (path, digest) in sourceFileHashes.OrderBy(p => p.NormalizedPath, StringComparer.Ordinal))
        {
            Add(path);
            Add(digest);
        }

        foreach (var dep in dependencySurfaceDigests.Order(StringComparer.Ordinal))
        {
            Add("DEP:" + dep);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Identifies what a project exposes to its consumers: its declaration surfaces and its compilation key. The key covers what
    /// can change the meaning of an unchanged declaration, such as a reference alias, so a consumer that a scoped run skipped
    /// still sees the change in a later run.
    /// </summary>
    internal static string ComputeProjectSurfaceDigest(string compilationKey, IReadOnlyDictionary<string, FileIndex> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(compilationKey + "\0"));
        foreach (var (path, file) in files.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path + "\0" + (file.Surface?.SurfaceHash ?? file.Hash) + "\0"));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Identifies the declaration surfaces of the in-repository projects that a project transitively references.
    /// </summary>
    internal static string DependencySurfaceKey(IEnumerable<string> digests)
    {
        var ordered = digests.Order(StringComparer.Ordinal).ToArray();
        return ordered.Length == 0 ? "" : CacheFile.Digest(string.Join(",", ordered));
    }

    /// <summary>
    /// The diff that dependencies bring to a reused index. Each dependency diffs against its own previous cache entry, which a
    /// scoped run can have updated without rebinding this project, so the diff only applies when the index was bound against
    /// that previous state (or already against the current one). Otherwise nothing says what changed, and everything rebinds.
    /// </summary>
    internal static WorkspaceCache.SurfaceDiff DependencyDiff(ProjectIndex? cached, bool compilationKeyMatches, string priorKey, string currentKey,
        WorkspaceCache.SurfaceDiff incoming) =>
        !compilationKeyMatches || cached!.DependencySurfaceKey == priorKey || cached.DependencySurfaceKey == currentKey
            ? incoming
            : WorkspaceCache.SurfaceDiff.Full;

    private static WorkspaceCache.SurfaceDiff CombineDiffs(IEnumerable<WorkspaceCache.SurfaceDiff> diffs)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var baseTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var diff in diffs)
        {
            if (diff.ProjectWide)
            {
                return WorkspaceCache.SurfaceDiff.Full;
            }

            names.UnionWith(diff.ChangedNames);
            baseTypes.UnionWith(diff.ChangedBaseTypes);
        }

        return names.Count == 0 && baseTypes.Count == 0
            ? WorkspaceCache.SurfaceDiff.Empty
            : new WorkspaceCache.SurfaceDiff(false, names, baseTypes);
    }

    private static async Task<WorkspaceCache.ProjectSpec[]?> TryLoadCachedSpecsAsync(
        ProjectInfo[] projects,
        IReadOnlyDictionary<string, ProjectInfo> byPath,
        string root,
        string configuration,
        string? runtime,
        string cache,
        CancellationToken token)
    {
        var fileHashCache = new Dictionary<string, string>(Repository.PathsComparer);
        var specsById = new Dictionary<string, WorkspaceCache.ProjectSpec>(StringComparer.Ordinal);
        foreach (var proj in projects)
        {
            var specFile = WorkspaceCache.ProjectSpecFile(cache, proj.Path, configuration, runtime);
            var entry = await CacheFile.ReadAsync<WorkspaceCache.ProjectSpecEntry>(specFile, token);
            if (entry == null || entry.Version != WorkspaceCache.SnapshotSchemaVersion || entry.Targets.Length == 0)
            {
                return null;
            }

            var expectedDigest = WorkspaceCache.ComputeProjectInputDigest(proj, byPath, root, configuration, runtime, fileHashCache);
            if (entry.InputDigest != expectedDigest)
            {
                return null;
            }

            foreach (var target in entry.Targets)
            {
                specsById[target.SpecId] = target;
            }
        }

        // Verify all referenced specs exist in the loaded set and all referenced files still exist on disk.
        foreach (var spec in specsById.Values)
        {
            if (spec.ProjectReferences.Any(r => !specsById.ContainsKey(r.TargetSpecId)))
            {
                return null;
            }
        }

        var ordered = TopologicalSortSpecs(specsById);
        if (ordered == null)
        {
            return null;
        }

        var snapshot = new WorkspaceCache.WorkspaceSnapshot(WorkspaceCache.SnapshotSchemaVersion, "", ordered);
        return WorkspaceCache.IsSnapshotUsable(snapshot, root) ? ordered : null;
    }

    private static WorkspaceCache.ProjectSpec[]? TopologicalSortSpecs(Dictionary<string, WorkspaceCache.ProjectSpec> byId)
    {
        var result = new List<WorkspaceCache.ProjectSpec>(byId.Count);
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in byId.Keys.Order(StringComparer.Ordinal))
        {
            if (!Visit(id))
            {
                return null;
            }
        }

        return result.ToArray();

        bool Visit(string id)
        {
            if (state.TryGetValue(id, out var s))
            {
                return s == 2;
            }

            state[id] = 1;
            var spec = byId[id];
            foreach (var r in spec.ProjectReferences)
            {
                if (!byId.ContainsKey(r.TargetSpecId) || !Visit(r.TargetSpecId))
                {
                    return false;
                }
            }

            state[id] = 2;
            result.Add(spec);
            return true;
        }
    }

    public async Task<SourceImpact> LoadAsync(SourceImpact source, ProjectInfo[] projects, ProjectInfo[] repository,
        string configuration, string? runtime, string cache, CancellationToken token, bool progress)
    {
        if (projects.Length == 0)
        {
            return source;
        }

        var root = Environment.CurrentDirectory;
        var byPath = repository.ToDictionary(p => p.Path, Repository.PathsComparer);
        var byFullPath = repository.GroupBy(p => Path.GetFullPath(p.Path, root), Repository.PathsComparer)
            .ToDictionary(g => g.Key, g => g.First(), Repository.PathsComparer);
        var changes = new ChangeScope(repository, source.Files.ToArray(), source);
        var sourceStamps = new Dictionary<string, string?>(Repository.PathsComparer);

        try
        {
            // Fast warm path (#8196, #8202): reuse cached per-project MSBuild design-time specs when project graph inputs are unchanged.
            var wsTimer = Stopwatch.StartNew();
            var cachedSpecs = await TryLoadCachedSpecsAsync(projects, byPath, root, configuration, runtime, cache, token);
            wsTimer.Stop();
            if (cachedSpecs != null)
            {
                WorkspaceLoadMs += wsTimer.Elapsed.TotalMilliseconds;
                if (progress)
                {
                    Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} reused cached workspace specs ({cachedSpecs.Length} project targets).");
                }

                return await LoadFromSpecsAsync(source, cachedSpecs, repository, byPath, byFullPath, changes, sourceStamps,
                    configuration, runtime, cache, root, token);
            }

            // Cold or invalidated path: open MSBuildWorkspace once and save per-project specs for subsequent runs.
            return await LoadFromMSBuildAsync(source, projects, repository, byPath, byFullPath, changes, sourceStamps,
                configuration, runtime, cache, root, token, progress);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Semantic analysis unavailable. Keeping project-level selection. {error.Message}");
            return source.Fallback();
        }
    }

    private async Task<SourceImpact> LoadFromSpecsAsync(
        SourceImpact source,
        WorkspaceCache.ProjectSpec[] specs,
        ProjectInfo[] repository,
        Dictionary<string, ProjectInfo> byPath,
        Dictionary<string, ProjectInfo> byFullPath,
        ChangeScope changes,
        Dictionary<string, string?> sourceStamps,
        string configuration,
        string? runtime,
        string cache,
        string root,
        CancellationToken token)
    {
        var specsById = specs.ToDictionary(s => s.SpecId, StringComparer.Ordinal);
        var resolvedIds = new HashSet<string>(StringComparer.Ordinal);
        var diffsBySpec = new Dictionary<string, WorkspaceCache.SurfaceDiff>(StringComparer.Ordinal);
        var surfaceDigestBySpec = new Dictionary<string, string>(StringComparer.Ordinal);
        // The surface digest of each in-repository project's cache entry before this run, which its diff starts from.
        var priorDigestBySpec = new Dictionary<string, string>(StringComparer.Ordinal);
        var cachedGeneratedBySpec = new Dictionary<string, (string FilePath, string Text)[]>(StringComparer.Ordinal);

        string[] TransitiveInternalSpecs(WorkspaceCache.ProjectSpec spec)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>(spec.ProjectReferences.Select(r => r.TargetSpecId));
            while (pending.TryPop(out var id))
            {
                if (seen.Add(id) && specsById.TryGetValue(id, out var target))
                {
                    foreach (var r in target.ProjectReferences)
                    {
                        pending.Push(r.TargetSpecId);
                    }
                }
            }

            // A project outside the repository is referenced by its built assembly, which the compilation key covers.
            return seen.Where(id => specsById.TryGetValue(id, out var target) && !target.IsExternal).ToArray();
        }

        AdhocWorkspace? adhoc = null;
        var addedAdhocIds = new Dictionary<string, ProjectId>(StringComparer.Ordinal);
        var analyzerLoader = new WorkspaceCache.CachedAnalyzerAssemblyLoader();
        Solution? before = null;
        var beforeLoaded = false;

        try
        {
            foreach (var spec in specs)
            {
                var fullProjectPath = spec.IsExternal ? spec.ProjectPath : WorkspaceCache.ResolvePath(spec.ProjectPath, root);
                if (source.Unresolved.Contains(fullProjectPath) || spec.ProjectReferences.Any(r => !resolvedIds.Contains(r.TargetSpecId)))
                {
                    source.Unresolved.Add(fullProjectPath);
                    continue;
                }

                if (spec.IsExternal)
                {
                    resolvedIds.Add(spec.SpecId);
                    diffsBySpec[spec.SpecId] = WorkspaceCache.SurfaceDiff.Empty;
                    surfaceDigestBySpec[spec.SpecId] = spec.SpecId;
                    continue;
                }

                var extraDocs = new List<(string NormalizedPath, string ContentHash)>();
                foreach (var docPath in spec.AnalyzerConfigFiles)
                {
                    var full = WorkspaceCache.ResolvePath(docPath, root);
                    var normalizedText = WorkspaceCache.NormalizeConfigText(await File.ReadAllTextAsync(full, token), root);
                    extraDocs.Add(("cfg:" + WorkspaceCache.NormalizePath(full, root), CacheFile.Digest(normalizedText)));
                }

                foreach (var docPath in spec.AdditionalFiles)
                {
                    var full = WorkspaceCache.ResolvePath(docPath, root);
                    extraDocs.Add(("add:" + WorkspaceCache.NormalizePath(full, root), WorkspaceCache.RawFileSha256(full)));
                }

                if (spec.CryptoKeyFile != null)
                {
                    extraDocs.Add(WorkspaceCache.SigningKeyEntry(WorkspaceCache.ResolvePath(spec.CryptoKeyFile, root), root));
                }

                var compilationKey = ComputePortableCompilationKey(
                    spec.ProjectPath,
                    spec.AssemblyName,
                    spec.TargetFramework,
                    configuration,
                    runtime,
                    spec.ExternalAssemblyNames,
                    spec.OutputKind,
                    spec.OptimizationLevel,
                    spec.WarningLevel,
                    spec.NullableContextOptions,
                    spec.AllowUnsafe,
                    spec.CheckOverflow,
                    spec.Platform,
                    spec.GeneralDiagnosticOption,
                    spec.SpecificDiagnosticOptions,
                    spec.LanguageVersion,
                    spec.PreprocessorSymbols,
                    spec.ProjectReferences.Select(r => (specsById[r.TargetSpecId].ProjectPath + "|" + specsById[r.TargetSpecId].AssemblyName,
                        (IEnumerable<string>)r.Aliases, r.EmbedInteropTypes)),
                    spec.MetadataReferences.Select(r => (r.Path, (IEnumerable<string>)r.Aliases, r.EmbedInteropTypes)),
                    spec.AnalyzerPaths,
                    extraDocs,
                    repository,
                    byPath,
                    sourceStamps,
                    root);

                var symbolFile = WorkspaceCache.ProjectSymbolFile(cache, spec.ProjectPath, spec.AssemblyName, spec.TargetFramework, configuration, runtime);
                using var _ = await CacheFile.AcquireLockAsync(symbolFile + ".lock", token);
                var cached = await CacheFile.ReadAsync<ProjectIndex>(symbolFile, token);

                var compilationKeyMatches = cached != null && cached.CompilationKey == compilationKey;
                priorDigestBySpec[spec.SpecId] = compilationKeyMatches ? ComputeProjectSurfaceDigest(compilationKey, cached!.Files) : "";
                var dependencies = TransitiveInternalSpecs(spec);
                var priorDependencyKey = DependencySurfaceKey(dependencies.Select(id => priorDigestBySpec.GetValueOrDefault(id, "")));
                var dependencyKey = DependencySurfaceKey(dependencies.Select(id => surfaceDigestBySpec.GetValueOrDefault(id, "")));
                var incomingDiff = DependencyDiff(cached, compilationKeyMatches, priorDependencyKey, dependencyKey,
                    CombineDiffs(spec.ProjectReferences.Select(r => diffsBySpec.GetValueOrDefault(r.TargetSpecId, WorkspaceCache.SurfaceDiff.Empty))));

                // Compute fast raw SHA-256 hashes of source files on disk without invoking Roslyn.
                var rawHashes = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
                Parallel.ForEach(spec.SourceFiles, new ParallelOptions { CancellationToken = token }, src =>
                {
                    rawHashes[src] = WorkspaceCache.RawFileSha256(WorkspaceCache.ResolvePath(src, root));
                });

                var parseOptions = new CSharpParseOptions(
                    languageVersion: (LanguageVersion)spec.LanguageVersion,
                    documentationMode: (DocumentationMode)spec.DocumentationMode,
                    kind: (SourceCodeKind)spec.SourceCodeKind,
                    preprocessorSymbols: spec.PreprocessorSymbols)
                    .WithFeatures(spec.ParseFeatures);

                // Determine changed source files and compute syntax-only surface diff for symbol-level invalidation (#8201).
                var changedSourceFiles = new List<string>();
                var currentSurfaces = new Dictionary<string, WorkspaceCache.FileSurface>(StringComparer.Ordinal);
                var sourceTokenHashes = new List<(string NormalizedPath, string FileHash)>(spec.SourceFiles.Length);
                // Token hashes ignore comments and formatting, which generators can read. Any file whose bytes differ from the ones the
                // cached index recorded may give generators other input, even when its tokens are the same.
                var ownBytesChanged = false;
                var pendingSurfaces = new List<(string Src, SyntaxTree Tree)>();

                if (compilationKeyMatches)
                {
                    foreach (var src in spec.SourceFiles)
                    {
                        var raw = rawHashes[src];
                        if (cached!.Files.TryGetValue(src, out var prev) && prev.RawSha256 == raw && prev.Surface != null)
                        {
                            currentSurfaces[src] = prev.Surface;
                            sourceTokenHashes.Add((src, prev.Hash));
                        }
                        else
                        {
                            ownBytesChanged = true;
                            var full = WorkspaceCache.ResolvePath(src, root);
                            var text = await File.ReadAllTextAsync(full, token);
                            var tree = CSharpSyntaxTree.ParseText(text, parseOptions, full, Encoding.UTF8, token);
                            var fullHash = Convert.ToHexString(Digest(tree, true, token));
                            sourceTokenHashes.Add((src, fullHash));
                            if (cached.Files.TryGetValue(src, out prev) && prev.Hash == fullHash && prev.Surface != null)
                            {
                                // Only version attributes or formatting changed; surface and semantics are identical.
                                currentSurfaces[src] = prev.Surface;
                            }
                            else
                            {
                                pendingSurfaces.Add((src, tree));
                                changedSourceFiles.Add(src);
                            }
                        }
                    }

                    // Keep cached generated file surfaces for diffing until we know whether generators re-run.
                    foreach (var (path, prev) in cached!.Files)
                    {
                        if (prev.IsGenerated && prev.Surface != null)
                        {
                            currentSurfaces[path] = prev.Surface;
                        }
                    }

                    // A global alias in any file can name ResourceManager in a changed one, so the changed files are extracted once
                    // the project's aliases are known: from the reused surfaces and from the files just parsed.
                    var managerAliases = WorkspaceCache.ProjectManagerAliases(currentSurfaces.Values);
                    managerAliases.UnionWith(WorkspaceCache.ProjectManagerAliases(pendingSurfaces.Select(pending => pending.Tree), token));
                    // Likewise the partial types that declare a manager: reused surfaces record theirs, changed files are scanned.
                    var managerHolders = WorkspaceCache.ProjectManagerHolders(currentSurfaces.Values);
                    managerHolders.UnionWith(WorkspaceCache.ProjectManagerHolders(pendingSurfaces.Select(pending => pending.Tree), managerAliases, token));
                    foreach (var (src, tree) in pendingSurfaces)
                    {
                        currentSurfaces[src] = WorkspaceCache.ExtractSurface(tree, Convert.ToHexString(Digest(tree, false, token)), token, managerAliases, managerHolders);
                    }
                }

                var localDiff = compilationKeyMatches
                    ? WorkspaceCache.DiffSurfaces(cached!.Files, currentSurfaces)
                    : WorkspaceCache.SurfaceDiff.Full;
                // A dependency's changed constant can change the value of one here that names it; downstream sees both.
                var effectiveDiff = WorkspaceCache.Expand(CombineDiffs([incomingDiff, localDiff]), currentSurfaces.Values);

                var depSurfaceDigests = spec.ProjectReferences.Select(r => surfaceDigestBySpec.GetValueOrDefault(r.TargetSpecId, ""));
                var generatedInputKey = compilationKeyMatches
                    ? ComputeGeneratedInputKey(compilationKey, sourceTokenHashes, depSurfaceDigests)
                    : "";

                // When the project has no type-collecting generators (such as MessagePack/OpenAPI) and its own inputs did not change,
                // symbol-level changes in dependencies that no file in this project mentions cannot alter its generated output.
                var ownInputsChanged = !compilationKeyMatches || changedSourceFiles.Count > 0 ||
                    spec.SourceFiles.Length != cached!.Files.Count(kv => !kv.Value.IsGenerated) ||
                    spec.HasAnyGenerator && ownBytesChanged;
                var depInvalidatesAnyFile = compilationKeyMatches && effectiveDiff.HasChanges &&
                    (effectiveDiff.ProjectWide || cached!.Files.Values.Any(f => NeedsRebindForSurface(f, effectiveDiff.ChangedNames, effectiveDiff.ChangedBaseTypes)));
                var generatorInputsUnchanged = GeneratorInputsUnchanged(compilationKeyMatches, cached?.GeneratedSources != null,
                    spec.HasAnyGenerator, ownBytesChanged, cached?.GeneratedInputKey == generatedInputKey, ownInputsChanged,
                    spec.HasTypeCollectorGenerator, depInvalidatesAnyFile);

                IReadOnlySet<string>? visible = byFullPath.TryGetValue(fullProjectPath, out var info) ? changes.Relevant(info) : null;
                var needsGeneratorDiff = source.ComparesGenerated && visible is not { Count: 0 } &&
                    (source.HasAnalyzerInputChanges ? spec.HasAnyGenerator :
                        (spec.HasTypeCollectorGenerator || (cached?.Files.Any(kv => kv.Value.IsGenerated && !Reachability.NamesItsInputs(kv.Key)) == true)));
                var needsCompilationForSource = compilationKeyMatches &&
                    (needsGeneratorDiff || source.NeedsCompilationForProject(info, visible, cached!.Files.Values));

                var needsAnyRebind = !compilationKeyMatches || !generatorInputsUnchanged ||
                    changedSourceFiles.Count > 0 || depInvalidatesAnyFile ||
                    cached!.Files.Values.Any(f => f.Reach == null);

                // ZERO-COMPILATION WARM FAST PATH (#8196, #8202)!
                if (!needsAnyRebind && !needsCompilationForSource)
                {
                    CacheHits++;
                    resolvedIds.Add(spec.SpecId);
                    diffsBySpec[spec.SpecId] = effectiveDiff;
                    surfaceDigestBySpec[spec.SpecId] = ComputeProjectSurfaceDigest(compilationKey, cached!.Files);
                    if (cached.DependencySurfaceKey != dependencyKey)
                    {
                        // The dependency diff was applied and touched no file, so the index now matches the current dependencies.
                        await CacheFile.WriteAsync(symbolFile, cached with { DependencySurfaceKey = dependencyKey }, token);
                    }

                    if (cached.GeneratedSources != null)
                    {
                        cachedGeneratedBySpec[spec.SpecId] = cached.GeneratedSources.Select(kv => (kv.Key, kv.Value)).ToArray();
                    }

                    foreach (var (path, part) in cached.Files)
                    {
                        source.MergeFile(spec.AssemblyName, part.Index, reachable ? (part.Reach ?? []) : [], visible,
                            part.IsGenerated ? path : null, compilation: null, path: path);
                    }

                    continue;
                }

                // LAZY ADHOC COMPILATION PATH: compile only this project (and its transitive references) without MSBuild!
                adhoc ??= new AdhocWorkspace();
                var attachAnalyzers = !generatorInputsUnchanged || needsGeneratorDiff || spec.HasAnyGenerator && ownInputsChanged;
                if (!attachAnalyzers && cached!.GeneratedSources is { } cachedGenerated)
                {
                    // Without its generators the compilation needs the generated trees of the last run, such as a GeneratedRegex body.
                    cachedGeneratedBySpec[spec.SpecId] = cachedGenerated.Select(kv => (kv.Key, kv.Value)).ToArray();
                }
                var prevAdhocCount = addedAdhocIds.Count;
                var compTimer = Stopwatch.StartNew();
                var adhocProjectId = WorkspaceCache.EnsureAdhocProject(adhoc, spec, specsById, addedAdhocIds, root,
                    attachAnalyzers, cachedGeneratedBySpec, analyzerLoader);
                if (addedAdhocIds.Count != prevAdhocCount)
                {
                    beforeLoaded = false;
                    before = null;
                }
                var adhocProject = adhoc.CurrentSolution.GetProject(adhocProjectId)!;
                var compilation = await adhocProject.GetCompilationAsync(token) as CSharpCompilation;
                compTimer.Stop();
                CompilationMs += compTimer.Elapsed.TotalMilliseconds;

                if (compilation == null)
                {
                    Unresolve(fullProjectPath, $"Cannot resolve {spec.Name}.");
                    continue;
                }

                var genTimer = Stopwatch.StartNew();
                var generated = new HashSet<string>(StringComparer.Ordinal);
                var generatedPathMap = new Dictionary<string, string>(StringComparer.Ordinal);
                var generatedSources = new Dictionary<string, string>(StringComparer.Ordinal);
                if (attachAnalyzers)
                {
                    foreach (var document in await adhocProject.GetSourceGeneratedDocumentsAsync(token))
                    {
                        if (await document.GetSyntaxTreeAsync(token) is { } tree)
                        {
                            var normGenPath = WorkspaceCache.NormalizeGeneratedPath(tree.FilePath, document.Name, root);
                            generated.Add(tree.FilePath);
                            generated.Add(normGenPath);
                            generatedPathMap[tree.FilePath] = normGenPath;
                            generatedSources[normGenPath] = (await tree.GetTextAsync(token)).ToString();
                        }
                    }
                }
                else if (cached?.GeneratedSources != null)
                {
                    foreach (var (genPath, genText) in cached.GeneratedSources)
                    {
                        generated.Add(genPath);
                        generatedPathMap[genPath] = genPath;
                        generatedSources[genPath] = genText;
                    }
                }

                genTimer.Stop();
                GeneratorMs += genTimer.Elapsed.TotalMilliseconds;

                // Recompute hashes and surfaces for all trees (including generated ones).
                var hashes = HashFiles(compilation, token);
                var surfaceTokenHashes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (path, tokenHash) in sourceTokenHashes)
                {
                    surfaceTokenHashes[path] = tokenHash;
                }

                var allSurfaces = SurfacesForCompilation(compilation, hashes, currentSurfaces, surfaceTokenHashes, generated, generatedPathMap, root, token);

                // Recompute diff including any generated file changes.
                var fullLocalDiff = compilationKeyMatches
                    ? WorkspaceCache.DiffSurfaces(cached!.Files, allSurfaces)
                    : WorkspaceCache.SurfaceDiff.Full;
                effectiveDiff = WorkspaceCache.Expand(CombineDiffs([incomingDiff, fullLocalDiff]), allSurfaces.Values);

                var diagTimer = Stopwatch.StartNew();
                var forceFullRebind = !compilationKeyMatches || effectiveDiff.ProjectWide;
                var diagnostic = forceFullRebind
                    ? await FirstErrorAsync(adhocProject, compilation, token)
                    : await FirstErrorAsync(adhocProject, compilation, cached!, hashes, token, root,
                        effectiveDiff.ChangedNames, effectiveDiff.ChangedBaseTypes, generatedPathMap);
                diagTimer.Stop();
                CompilationMs += diagTimer.Elapsed.TotalMilliseconds;

                if (diagnostic != null)
                {
                    Unresolve(fullProjectPath, $"Cannot resolve {spec.Name}. {diagnostic}");
                    continue;
                }

                var finalGenInputKey = ComputeGeneratedInputKey(compilationKey,
                    spec.SourceFiles.Select(s => (s, hashes.GetValueOrDefault(WorkspaceCache.ResolvePath(s, root)) ?? rawHashes.GetValueOrDefault(s, ""))),
                    depSurfaceDigests);

                // The raw hash lets the next run reuse a file's index without parsing it, so it must describe the text that this
                // compilation indexed, not the earlier disk read above: an edit in between leaves the hash unset and the next run parses.
                var indexedRawHashes = await IndexedRawHashesAsync(compilation, generated, root, token);

                var externalSet = spec.ExternalAssemblyNames.ToHashSet(StringComparer.Ordinal);
                var bindTimer = Stopwatch.StartNew();
                // Always index Reachability so --semantic, index --semantic, benchmark, and --reachable share one cache (#8200).
                var (index, bound) = Refresh(compilation, compilationKeyMatches ? cached : null, hashes, token,
                    reachable: true, generated: generated, external: externalSet, root: root,
                    invalidatedNames: effectiveDiff.ChangedNames, invalidatedBaseTypes: effectiveDiff.ChangedBaseTypes,
                    forceRebindAll: forceFullRebind, rawHashes: indexedRawHashes, surfaces: allSurfaces,
                    compilationKey: compilationKey, generatedInputKey: finalGenInputKey, generatedSources: generatedSources,
                    generatedPathMap: generatedPathMap);
                bindTimer.Stop();
                BindingMs += bindTimer.Elapsed.TotalMilliseconds;

                FilesIndexed += bound;
                if (!compilationKeyMatches)
                {
                    CacheMisses++;
                }
                else
                {
                    CacheHits++;
                }

                index = index with { DependencySurfaceKey = dependencyKey };
                if (NeedsPublish(compilationKeyMatches ? cached : null, index, bound))
                {
                    await CacheFile.WriteAsync(symbolFile, index, token);
                }

                resolvedIds.Add(spec.SpecId);
                diffsBySpec[spec.SpecId] = effectiveDiff;
                surfaceDigestBySpec[spec.SpecId] = ComputeProjectSurfaceDigest(compilationKey, index.Files);
                cachedGeneratedBySpec[spec.SpecId] = generatedSources.Select(kv => (kv.Key, kv.Value)).ToArray();

                foreach (var (path, part) in index.Files)
                {
                    source.MergeFile(compilation.AssemblyName!, part.Index, reachable ? (part.Reach ?? []) : [], visible,
                        part.IsGenerated ? path : null, compilation, path: path);
                }

                if (source.PendingRebinds is { Count: > 0 } pending)
                {
                    var genDiffTimer = Stopwatch.StartNew();
                    if (!beforeLoaded)
                    {
                        beforeLoaded = true;
                        before = Before(adhoc.CurrentSolution, source.Originals, repository);
                    }

                    source.ResolveRebinds(await GeneratedReferencesAsync(adhocProject, before, pending, token));
                    genDiffTimer.Stop();
                    GeneratorMs += genDiffTimer.Elapsed.TotalMilliseconds;
                }

                var unnamed = source.HasAnalyzerInputChanges
                    ? generated.Where(p => compilation.SyntaxTrees.Any(t => t.FilePath == p)).ToHashSet(StringComparer.Ordinal)
                    : generated.Where(p => compilation.SyntaxTrees.Any(t => t.FilePath == p) && !Reachability.NamesItsInputs(p)).ToHashSet(StringComparer.Ordinal);
                var hasGenForDiff = source.HasAnalyzerInputChanges ? spec.HasAnyGenerator : spec.HasTypeCollectorGenerator;
                if (source.ComparesGenerated && (unnamed.Count > 0 || hasGenForDiff))
                {
                    if (visible is { Count: 0 })
                    {
                        unnamed.Clear();
                    }
                    else
                    {
                        var genDiffTimer = Stopwatch.StartNew();
                        if (!beforeLoaded)
                        {
                            beforeLoaded = true;
                            before = Before(adhoc.CurrentSolution, source.Originals, repository);
                        }

                        unnamed = (await ChangedGeneratedAsync(source, adhocProject, before, unnamed, token)).ToHashSet(StringComparer.Ordinal);
                        genDiffTimer.Stop();
                        GeneratorMs += genDiffTimer.Elapsed.TotalMilliseconds;
                    }
                }

                ResolveChanges(source, compilation, unnamed, token, info);
            }

            return source;
        }
        finally
        {
            adhoc?.Dispose();
        }

        void Unresolve(string path, string reason)
        {
            source.Unresolved.Add(path);
            Console.Error.WriteLine($"{reason} Keeping project-level selection for {Path.GetFileNameWithoutExtension(path)} and its dependents.");
        }
    }

    private async Task<SourceImpact> LoadFromMSBuildAsync(
        SourceImpact source,
        ProjectInfo[] projects,
        ProjectInfo[] repository,
        Dictionary<string, ProjectInfo> byPath,
        Dictionary<string, ProjectInfo> byFullPath,
        ChangeScope changes,
        Dictionary<string, string?> sourceStamps,
        string configuration,
        string? runtime,
        string cache,
        string root,
        CancellationToken token,
        bool progress)
    {
        var properties = new Dictionary<string, string> { ["Configuration"] = configuration };
        if (runtime != null)
        {
            properties["RuntimeIdentifier"] = runtime;
        }

        // Hash each project's inputs before MSBuild reads them: a project file edited during the run then no longer matches the
        // spec that this run extracts, so the next run rebuilds it instead of reusing stale symbols.
        var fileHashCache = new Dictionary<string, string>(Repository.PathsComparer);
        var inputDigests = new Dictionary<string, string>(Repository.PathsComparer);
        var digestPending = new Stack<string>(projects.Select(p => p.Path));
        while (digestPending.TryPop(out var digestPath))
        {
            if (inputDigests.ContainsKey(digestPath) || !byPath.TryGetValue(digestPath, out var digestProject))
            {
                continue;
            }

            inputDigests[digestPath] = WorkspaceCache.ComputeProjectInputDigest(digestProject, byPath, root, configuration, runtime, fileHashCache);
            foreach (var reference in digestProject.References)
            {
                digestPending.Push(reference);
            }
        }

        var wsTimer = Stopwatch.StartNew();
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

        wsTimer.Stop();
        WorkspaceLoadMs += wsTimer.Elapsed.TotalMilliseconds;

        var solution = workspace.CurrentSolution;
        var loaded = solution.Projects.Select(p => p.FilePath).ToHashSet(Repository.PathsComparer);
        if (Failed())
        {
            Console.Error.WriteLine("Incomplete semantic workspace. Keeping project-level selection.");
            return source.Fallback();
        }

        var anyMissing = false;
        foreach (var missing in projects.Select(p => Path.GetFullPath(p.Path)).Where(path => !loaded.Contains(path)))
        {
            anyMissing = true;
            Unresolve(missing, $"Cannot load {missing}.");
        }

        if (progress)
        {
            Console.Error.WriteLine($"{ImpactRequest.SemanticProgress} workspace loaded ({solution.ProjectIds.Count} projects including external references and target frameworks).");
        }

        var graph = solution.GetProjectDependencyGraph();
        var sortedIds = graph.GetTopologicallySortedProjects(token).ToArray();
        var specIds = new Dictionary<ProjectId, string>();
        foreach (var id in sortedIds)
        {
            var proj = solution.GetProject(id)!;
            var rel = proj.FilePath != null ? WorkspaceCache.NormalizePath(proj.FilePath, root) : proj.Name;
            var tfm = WorkspaceCache.ExtractTargetFramework(proj) ?? "";
            specIds[id] = $"{rel}|{proj.AssemblyName}|{tfm}";
        }

        var resolvedIds = new HashSet<ProjectId>();
        var diffsById = new Dictionary<ProjectId, WorkspaceCache.SurfaceDiff>();
        var surfaceDigestById = new Dictionary<ProjectId, string>();
        var priorDigestById = new Dictionary<ProjectId, string>();
        var extractedSpecs = new Dictionary<string, List<WorkspaceCache.ProjectSpec>>(Repository.PathsComparer);
        var uncacheableProjects = new HashSet<string>(Repository.PathsComparer);
        Solution? before = null;
        var beforeLoaded = false;

        foreach (var id in sortedIds)
        {
            var project = solution.GetProject(id)!;
            // Selection keeps every dependent of an unresolved project, so do not analyze them either.
            // Without a stamp, this also reaches dependents through a project outside the repository.
            if (source.Unresolved.Contains(project.FilePath!) || project.ProjectReferences.Any(r => !resolvedIds.Contains(r.ProjectId)))
            {
                source.Unresolved.Add(project.FilePath!);
                continue;
            }

            if (project.FilePath is { } location && IsExternalProject(root, location))
            {
                resolvedIds.Add(id);
                diffsById[id] = WorkspaceCache.SurfaceDiff.Empty;
                surfaceDigestById[id] = project.Version.ToString();
                continue;
            }

            var compTimer = Stopwatch.StartNew();
            if (project.Language != LanguageNames.CSharp || await project.GetCompilationAsync(token) is not CSharpCompilation compilation)
            {
                compTimer.Stop();
                CompilationMs += compTimer.Elapsed.TotalMilliseconds;
                Unresolve(project.FilePath!, $"Cannot resolve {project.Name}.");
                continue;
            }

            compTimer.Stop();
            CompilationMs += compTimer.Elapsed.TotalMilliseconds;

            var normProjectPath = WorkspaceCache.NormalizePath(project.FilePath!, root);
            var tfm = WorkspaceCache.ExtractTargetFramework(project);
            var external = graph.GetProjectsThatThisProjectTransitivelyDependsOn(id).Select(solution.GetProject)
                .Where(reference => reference?.FilePath is { } path && IsExternalProject(root, path))
                .Select(reference => reference!.AssemblyName).ToHashSet(StringComparer.Ordinal);

            var parseOptions = (CSharpParseOptions)project.ParseOptions!;
            var extraDocs = new List<(string NormalizedPath, string ContentHash)>();
            foreach (var doc in project.AnalyzerConfigDocuments)
            {
                var docText = (await doc.GetTextAsync(token)).ToString();
                var normalizedText = WorkspaceCache.NormalizeConfigText(docText, root);
                extraDocs.Add(("cfg:" + WorkspaceCache.NormalizePath(doc.FilePath ?? doc.Name, root), CacheFile.Digest(normalizedText)));
            }

            foreach (var doc in project.AdditionalDocuments)
            {
                var docText = await doc.GetTextAsync(token);
                extraDocs.Add(("add:" + WorkspaceCache.NormalizePath(doc.FilePath ?? doc.Name, root), Convert.ToHexString(docText.GetChecksum().AsSpan())));
            }

            if (!string.IsNullOrEmpty(compilation.Options.CryptoKeyFile))
            {
                extraDocs.Add(WorkspaceCache.SigningKeyEntry(WorkspaceCache.SigningKeyPath(compilation.Options.CryptoKeyFile, project.FilePath), root));
            }

            var inRepoProjectRefs = new List<(string TargetKey, IEnumerable<string> Aliases, bool Embed)>();
            var peRefs = compilation.References.OfType<PortableExecutableReference>()
                .Where(r => !string.IsNullOrEmpty(r.FilePath))
                .Select(r => (r.FilePath!, (IEnumerable<string>)r.Properties.Aliases, r.Properties.EmbedInteropTypes))
                .ToList();
            foreach (var r in project.ProjectReferences)
            {
                var target = solution.GetProject(r.ProjectId)!;
                if (target.FilePath != null && IsExternalProject(root, target.FilePath) &&
                    !string.IsNullOrEmpty(target.OutputFilePath) && File.Exists(target.OutputFilePath))
                {
                    peRefs.Add((target.OutputFilePath, r.Aliases, r.EmbedInteropTypes));
                }
                else
                {
                    var targetPath = target.FilePath != null ? WorkspaceCache.NormalizePath(target.FilePath, root) : target.Name;
                    inRepoProjectRefs.Add((targetPath + "|" + target.AssemblyName, r.Aliases, r.EmbedInteropTypes));
                }
            }

            var compilationKey = ComputePortableCompilationKey(
                normProjectPath,
                compilation.AssemblyName ?? project.AssemblyName,
                tfm,
                configuration,
                runtime,
                external,
                (int)compilation.Options.OutputKind,
                (int)compilation.Options.OptimizationLevel,
                compilation.Options.WarningLevel,
                (int)compilation.Options.NullableContextOptions,
                compilation.Options.AllowUnsafe,
                compilation.Options.CheckOverflow,
                (int)compilation.Options.Platform,
                (int)compilation.Options.GeneralDiagnosticOption,
                compilation.Options.SpecificDiagnosticOptions.Select(kv => new KeyValuePair<string, int>(kv.Key, (int)kv.Value)),
                (int)parseOptions.LanguageVersion,
                parseOptions.PreprocessorSymbolNames,
                inRepoProjectRefs,
                peRefs,
                project.AnalyzerReferences.Select(a => a.FullPath).Where(p => !string.IsNullOrEmpty(p)).Cast<string>(),
                extraDocs,
                repository,
                byPath,
                sourceStamps,
                root);

            var symbolFile = WorkspaceCache.ProjectSymbolFile(cache, normProjectPath, compilation.AssemblyName ?? project.AssemblyName, tfm, configuration, runtime);
            // Single-flight lock across concurrent runs sharing one cache (#8197)!
            using var _ = await CacheFile.AcquireLockAsync(symbolFile + ".lock", token);
            var cached = await CacheFile.ReadAsync<ProjectIndex>(symbolFile, token);
            var compilationKeyMatches = cached != null && cached.CompilationKey == compilationKey;
            priorDigestById[id] = compilationKeyMatches ? ComputeProjectSurfaceDigest(compilationKey, cached!.Files) : "";
            var dependencies = graph.GetProjectsThatThisProjectTransitivelyDependsOn(id)
                .Where(reference => solution.GetProject(reference)?.FilePath is not { } path || !IsExternalProject(root, path)).ToArray();
            var priorDependencyKey = DependencySurfaceKey(dependencies.Select(reference => priorDigestById.GetValueOrDefault(reference, "")));
            var dependencyKey = DependencySurfaceKey(dependencies.Select(reference => surfaceDigestById.GetValueOrDefault(reference, "")));

            var genTimer = Stopwatch.StartNew();
            var generated = new HashSet<string>(StringComparer.Ordinal);
            var generatedPathMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var generatedSources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var document in await project.GetSourceGeneratedDocumentsAsync(token))
            {
                if (await document.GetSyntaxTreeAsync(token) is { } tree)
                {
                    var normGenPath = WorkspaceCache.NormalizeGeneratedPath(tree.FilePath, document.Name, root);
                    generated.Add(tree.FilePath);
                    generated.Add(normGenPath);
                    generatedPathMap[tree.FilePath] = normGenPath;
                    generatedSources[normGenPath] = (await tree.GetTextAsync(token)).ToString();
                }
            }

            genTimer.Stop();
            GeneratorMs += genTimer.Elapsed.TotalMilliseconds;

            var hashes = HashFiles(compilation, token);
            var rawHashes = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            await Parallel.ForEachAsync(project.Documents.Where(d => !string.IsNullOrEmpty(d.FilePath)), new ParallelOptions { CancellationToken = token }, async (doc, ct) =>
            {
                // The raw hash lets the next run reuse this file's index without parsing it, so it must describe the text that was
                // indexed. MSBuild read the file earlier; an edit since then leaves the hash unset and the next run parses again.
                if (WorkspaceCache.RawFileSha256IfMatches(doc.FilePath!, await doc.GetTextAsync(ct)) is { } raw)
                {
                    rawHashes[WorkspaceCache.NormalizePath(doc.FilePath!, root)] = raw;
                }
            });

            var surfaces = new ConcurrentDictionary<string, WorkspaceCache.FileSurface>(StringComparer.Ordinal);
            var managerAliases = WorkspaceCache.ProjectManagerAliases(compilation.SyntaxTrees, token);
            var managerHolders = WorkspaceCache.ProjectManagerHolders(compilation.SyntaxTrees, managerAliases, token);
            Parallel.ForEach(Files(compilation), new ParallelOptions { CancellationToken = token }, fileGroup =>
            {
                var normKey = generatedPathMap.TryGetValue(fileGroup.Key, out var mappedGen)
                    ? mappedGen
                    : WorkspaceCache.NormalizePath(fileGroup.Key, root);
                var surfHash = string.Join(",", fileGroup.Select(t => Convert.ToHexString(Digest(t, false, token))).Order(StringComparer.Ordinal));
                surfaces[normKey] = WorkspaceCache.ExtractSurface(fileGroup.ToArray(), surfHash, token, managerAliases, managerHolders);
            });

            var incomingDiff = DependencyDiff(cached, compilationKeyMatches, priorDependencyKey, dependencyKey,
                CombineDiffs(project.ProjectReferences.Select(r => diffsById.GetValueOrDefault(r.ProjectId, WorkspaceCache.SurfaceDiff.Empty))));
            var localDiff = compilationKeyMatches
                ? WorkspaceCache.DiffSurfaces(cached!.Files, surfaces)
                : WorkspaceCache.SurfaceDiff.Full;
            var effectiveDiff = WorkspaceCache.Expand(CombineDiffs([incomingDiff, localDiff]), surfaces.Values);
            var forceFullRebind = !compilationKeyMatches || effectiveDiff.ProjectWide;

            var diagTimer = Stopwatch.StartNew();
            var diagnostic = forceFullRebind
                ? await FirstErrorAsync(project, compilation, token)
                : await FirstErrorAsync(project, compilation, cached!, hashes, token, root,
                    effectiveDiff.ChangedNames, effectiveDiff.ChangedBaseTypes, generatedPathMap);
            diagTimer.Stop();
            CompilationMs += diagTimer.Elapsed.TotalMilliseconds;

            if (diagnostic != null)
            {
                Unresolve(project.FilePath!, $"Cannot resolve {project.Name}. {diagnostic}");
                continue;
            }

            // Extract ProjectSpec for caching when every external ProjectReference of this project has a built assembly on disk.
            var canCacheSpec = project.ProjectReferences.All(r =>
            {
                var t = solution.GetProject(r.ProjectId);
                return t?.FilePath == null || !IsExternalProject(root, t.FilePath) ||
                    (!string.IsNullOrEmpty(t.OutputFilePath) && File.Exists(t.OutputFilePath));
            });
            if (canCacheSpec)
            {
                var spec = WorkspaceCache.ExtractProjectSpec(project, compilation, solution, graph, root, specIds);
                if (!extractedSpecs.TryGetValue(normProjectPath, out var list))
                {
                    extractedSpecs[normProjectPath] = list = [];
                }

                list.Add(spec);
            }
            else
            {
                uncacheableProjects.Add(normProjectPath);
            }

            var depSurfaceDigests = project.ProjectReferences.Select(r => surfaceDigestById.GetValueOrDefault(r.ProjectId, ""));
            var genInputKey = ComputeGeneratedInputKey(compilationKey,
                project.Documents.Where(d => !string.IsNullOrEmpty(d.FilePath))
                    .Select(d => (WorkspaceCache.NormalizePath(d.FilePath!, root), hashes.GetValueOrDefault(d.FilePath!, ""))),
                depSurfaceDigests);

            var bindTimer = Stopwatch.StartNew();
            var (index, bound) = Refresh(compilation, compilationKeyMatches ? cached : null, hashes, token,
                reachable: true, generated: generated, external: external, root: root,
                invalidatedNames: effectiveDiff.ChangedNames, invalidatedBaseTypes: effectiveDiff.ChangedBaseTypes,
                forceRebindAll: forceFullRebind, rawHashes: rawHashes, surfaces: surfaces,
                compilationKey: compilationKey, generatedInputKey: genInputKey, generatedSources: generatedSources,
                generatedPathMap: generatedPathMap);
            bindTimer.Stop();
            BindingMs += bindTimer.Elapsed.TotalMilliseconds;

            FilesIndexed += bound;
            if (!compilationKeyMatches)
            {
                CacheMisses++;
            }
            else
            {
                CacheHits++;
            }

            index = index with { DependencySurfaceKey = dependencyKey };
            if (NeedsPublish(compilationKeyMatches ? cached : null, index, bound))
            {
                await CacheFile.WriteAsync(symbolFile, index, token);
            }

            resolvedIds.Add(id);
            diffsById[id] = effectiveDiff;
            surfaceDigestById[id] = ComputeProjectSurfaceDigest(compilationKey, index.Files);

            // A changed name only binds differently in projects that can use the file that changed it.
            IReadOnlySet<string>? visible = byFullPath.TryGetValue(project.FilePath!, out var info) ? changes.Relevant(info) : null;
            foreach (var (path, part) in index.Files)
            {
                source.MergeFile(compilation.AssemblyName!, part.Index, reachable ? (part.Reach ?? []) : [], visible,
                    part.IsGenerated ? path : null, compilation, path: path);
            }

            if (source.PendingRebinds is { Count: > 0 } pending)
            {
                var genDiffTimer = Stopwatch.StartNew();
                if (!beforeLoaded)
                {
                    beforeLoaded = true;
                    before = Before(solution, source.Originals, repository);
                }

                source.ResolveRebinds(await GeneratedReferencesAsync(project, before, pending, token));
                genDiffTimer.Stop();
                GeneratorMs += genDiffTimer.Elapsed.TotalMilliseconds;
            }

            // Only compare the output of generators that can depend on what they do not name, for projects that can see a change.
            // When analyzer-only inputs (AdditionalFiles / .editorconfig / .globalconfig) changed, compare all generators (#8194).
            // Such a generator can also have stopped writing a file, so compare when it has no output too.
            var unnamed = source.HasAnalyzerInputChanges
                ? generated.Where(p => compilation.SyntaxTrees.Any(t => t.FilePath == p)).ToHashSet(StringComparer.Ordinal)
                : generated.Where(p => compilation.SyntaxTrees.Any(t => t.FilePath == p) && !Reachability.NamesItsInputs(p)).ToHashSet(StringComparer.Ordinal);
            var hasAnyGenerator = source.HasAnalyzerInputChanges
                ? project.AnalyzerReferences.Any(r => r.GetGenerators(LanguageNames.CSharp).Length > 0)
                : project.AnalyzerReferences.Any(CollectsTypes);
            if (source.ComparesGenerated && (unnamed.Count > 0 || hasAnyGenerator))
            {
                if (visible is { Count: 0 })
                {
                    unnamed.Clear();
                }
                else
                {
                    var genDiffTimer = Stopwatch.StartNew();
                    if (!beforeLoaded)
                    {
                        beforeLoaded = true;
                        before = Before(solution, source.Originals, repository);
                    }

                    unnamed = (await ChangedGeneratedAsync(source, project, before, unnamed, token)).ToHashSet(StringComparer.Ordinal);
                    genDiffTimer.Stop();
                    GeneratorMs += genDiffTimer.Elapsed.TotalMilliseconds;
                }
            }

            ResolveChanges(source, compilation, unnamed, token, info);
        }

        if (Failed())
        {
            return source.Fallback();
        }

        // Persist per-project MSBuild design-time specs for cleanly loaded projects so future warm runs skip MSBuild (#8196, #8202).
        if (!anyMissing && extractedSpecs.Count > 0)
        {
            foreach (var (normPath, targets) in extractedSpecs)
            {
                if (uncacheableProjects.Contains(normPath) || !byPath.TryGetValue(normPath, out var projInfo))
                {
                    continue;
                }

                // Do not cache spec for a project that failed compilation or whose dependencies failed.
                if (source.Unresolved.Contains(Path.GetFullPath(projInfo.Path, root)))
                {
                    continue;
                }

                var specFile = WorkspaceCache.ProjectSpecFile(cache, projInfo.Path, configuration, runtime);
                if (!inputDigests.TryGetValue(projInfo.Path, out var digest))
                {
                    continue;
                }

                await CacheFile.WriteAsync(specFile, new WorkspaceCache.ProjectSpecEntry(
                    WorkspaceCache.SnapshotSchemaVersion, digest, targets.ToArray()), token);
            }
        }

        return source;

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
}
