using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TUnit.ImpactAnalysis;

// Use symbols for body edits and for added or removed members and types. Signature edits,
// generic types and risky removals need Reachability, which can follow the uses of a whole type.
// Directives and unsupported languages retain the enclosing project selection.
internal sealed class SourceImpact
{
    // All overloads share Namespace.Type::Method. Removing one can silently
    // rebind an unchanged caller to another overload in the current compilation.
    public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _calls = [];
    private readonly HashSet<string> _uncertain = [];
    private readonly Dictionary<string, HashSet<string>> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _static = new(StringComparer.Ordinal);
    private Dictionary<string, List<string>>? _callers;
    private readonly Dictionary<string, HashSet<string>> _unbound = [];
    // Removing an instance method can redirect an unchanged call to an extension, including
    // one in another assembly. The current graph has no edge to the old method. Check names
    // once per diff and index, independently of whether the workspace reused a cached graph.
    private readonly HashSet<string> _removedNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _extensionNames = new(StringComparer.Ordinal);
    // A type or static member added or removed in another file can change how an unchanged name binds.
    private readonly HashSet<string> _changedNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _referencedNames = new(StringComparer.Ordinal);
    private bool? _mayRebind;
    // Full paths of projects without a complete index. Their dependents keep project-level selection.
    internal HashSet<string> Unresolved { get; } = new(Repository.PathsComparer);
    // The last names of expressions that an edit removed. The index of the current sources cannot bind them.
    private readonly HashSet<string> _removedReferences = new(StringComparer.Ordinal);
    private HashSet<string>? _staticNames;
    // Only with --reachable.
    internal Reachability? Reach { get; set; }

    // What one changed file contributes. A project is only judged by the files that it can use.
    private sealed class FileChange
    {
        internal HashSet<string> Changed { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Types { get; } = new(StringComparer.Ordinal);
        // Changed members of those types. "Type::*" means every member.
        internal HashSet<string> TypeMembers { get; } = new(StringComparer.Ordinal);
        internal List<TypeChanges.RemovedBase> RemovedBases { get; } = [];
        // What the compilation of each project that owns the file resolved those to, which of them one resolved, and by whom. A
        // file that several projects compile can mean other types in each.
        internal List<TypeChanges.RemovedBase> ResolvedBases { get; } = [];
        internal HashSet<TypeChanges.RemovedBase> Settled { get; } = new(ReferenceEqualityComparer.Instance);
        // By compilation: a project that targets several frameworks has one for each, which can reference other assemblies.
        internal HashSet<object> ResolvedBy { get; } = new(ReferenceEqualityComparer.Instance);
        internal IEnumerable<TypeChanges.RemovedBase> Bases => ResolvedBases.Concat(RemovedBases.Where(removed => !Settled.Contains(removed)));
        // Types and static members that the edit added or removed. Unchanged code that mentions one can bind differently now,
        // but only in projects that can use this file.
        internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        // The names that only static members other than extension methods have, with the metadata names of their types, and the
        // names that something else has too. See TypeChanges.Scopes.
        internal Dictionary<string, HashSet<string>> Scopes { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Unscoped { get; } = new(StringComparer.Ordinal);
        // What a global using alias in another file could stand for: attributes of removed members and names of removed bases.
        internal HashSet<string> Attributes { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> BaseNames { get; } = new(StringComparer.Ordinal);
        // Whether the two versions differ only in comments, blank lines and other whitespace. Lines can still have moved.
        internal bool OnlyTrivia { get; set; }
        // The text of the merge base, to tell which arguments have new text. Null for an added file.
        internal string? Before { get; set; }
        // Whether both versions exist and their text differs, even only in line breaks.
        internal bool Edited { get; set; }
        // The lines of the current version that the edit can have moved or changed: from First, up to End or to the end of the file
        // when the edit added or removed lines. Comparisons ignore those moves, but CallerLineNumber passes them on.
        internal (int First, int End, bool Moves)? Lines { get; set; }
    }

    private readonly Dictionary<string, FileChange> _files = new(Repository.PathsComparer);
    private FileChange _file;
    // Files that cannot be compared, with the reason.
    private readonly Dictionary<string, string> _opaque = new(Repository.PathsComparer);
    // Files whose using directives changed. The workspace decides what those directives affect.
    private readonly Dictionary<string, TypeChanges> _imports = new(Repository.PathsComparer);
    // Declared in files that can now bind a name differently.
    private readonly FileChange _rebound = new();
    // Generated files whose index mentions a changed name, with the names, until ResolveRebinds knows what their merge base mentioned.
    private readonly List<(string Path, FileChange Change, HashSet<string> Names, IReadOnlyCollection<Reachability.Part> Parts)> _pendingRebinds = [];
    // Compile-time-only analyzer/config files (AdditionalFiles, .editorconfig, .globalconfig) that changed (#8194).
    private readonly HashSet<string> _analyzerFiles = new(Repository.PathsComparer);
    // Embedded .resx files compared by entry (#8193).
    private readonly HashSet<string> _resxFiles = new(Repository.PathsComparer);
    private bool _typeLevel;

    internal bool HasAnalyzerInputChanges => _analyzerFiles.Count > 0;
    internal bool HasResxChanges => _resxFiles.Count > 0;

    internal SourceImpact()
    {
        _files.Add("", _file = new FileChange());
    }

    /// <summary>Types and members that count as changed with everything that uses them. Only with --reachable.</summary>
    internal Reachability.Touched Touched { get; } = new();

    /// <summary>Whether a changed file could not be compared, so every project that uses it keeps project-level selection.</summary>
    internal bool IsOpaque(string file) => _opaque.ContainsKey(file) || _imports.ContainsKey(file);

    /// <summary>Whether the file stays opaque even with a workspace.</summary>
    internal bool IsUnsupported(string file) => _opaque.ContainsKey(file);

    /// <summary>Why a changed file cannot be compared, or null when it can.</summary>
    internal string? OpaqueReason(string file) => _opaque.GetValueOrDefault(file) ??
        (_imports.ContainsKey(file) ? "a changed using directive needs the compilation, which was not loaded" : null) ?? _reasons?.GetValueOrDefault(file);

    // The reasons of the analysis that a fallback replaces. They only explain the selection.
    private Dictionary<string, string>? _reasons;

    /// <summary>
    /// An empty analysis, which keeps project-level selection, for when the workspace cannot be loaded. It still says why each
    /// file could not be compared.
    /// </summary>
    internal SourceImpact Fallback()
    {
        var reasons = new Dictionary<string, string>(Repository.PathsComparer);
        foreach (var file in _opaque.Keys.Concat(_imports.Keys))
        {
            reasons.TryAdd(file, OpaqueReason(file)!);
        }

        return new SourceImpact { _reasons = reasons };
    }

    /// <summary>The changed C# files that were compared, and those that could not be.</summary>
    internal IEnumerable<string> Files => _files.Keys.Where(file => file.Length > 0).Concat(_opaque.Keys).Distinct(Repository.PathsComparer);

    private void Opaque(string file, string reason) => _opaque.TryAdd(file, reason);

    /// <summary>The changed files whose top-level statements, the body of <see cref="TopLevelEntryPoint"/>, changed.</summary>
    internal IEnumerable<string> TopLevelFiles => _files.Where(pair => pair.Key.Length > 0 && pair.Value.Changed.Contains(TopLevelEntryPoint)).Select(pair => pair.Key);

    // Methods that the new output of a generator no longer declares, by the key of their type and their name.
    private readonly HashSet<(string Type, string Name)> _removedGenerated = [];
    // Those that were extension methods, with their namespace: an extension call of the name where that namespace or the type was
    // in scope could have named one.
    private readonly HashSet<(string Name, string Namespace, string Type)> _removedExtensions = [];

    /// <summary>
    /// Code that still names a method that generated output removed, such as a method group in a registration, can bind to another
    /// method now, such as one of a base type, though it reads the same. That code can be in another file, a part of a partial type or
    /// a derived type. Marks the members that hold it changed, with no registration kept.
    /// </summary>
    internal void ResolveRemovedGenerated(Compilation compilation, CancellationToken token = default)
    {
        if (_removedGenerated.Count == 0)
        {
            return;
        }

        var names = _removedGenerated.Select(removed => removed.Name).ToHashSet(StringComparer.Ordinal);
        List<ITypeSymbol>? globalImports = null;
        foreach (var tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            List<ITypeSymbol>? imports = null;
            foreach (var name in tree.GetRoot(token).DescendantNodes().OfType<SimpleNameSyntax>().Where(name => names.Contains(name.Identifier.ValueText)))
            {
                model ??= compilation.GetSemanticModel(tree);
                var info = model.GetSymbolInfo(name, token);
                // What the name binds to now, which can be a delegate-valued property or field of a base type.
                // A local, parameter or range variable hides members, so it never named the removed method.
                var bound = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                if (bound is not (IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
                {
                    continue;
                }

                // The types that the name is looked up in: those of the qualifier, or else the enclosing types and those that a using static
                // directive imports, of the file or global. A directive of another namespace block of the file counts too, to stay safe.
                IEnumerable<ITypeSymbol> lookups;
                imports ??= StaticImports(model, directive => directive.GlobalKeyword.RawKind == 0);
                globalImports ??= compilation.SyntaxTrees.SelectMany(other =>
                    StaticImports(compilation.GetSemanticModel(other), directive => directive.GlobalKeyword.RawKind != 0)).ToList();
                if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
                {
                    lookups = (model.GetSymbolInfo(access.Expression, token).Symbol as INamedTypeSymbol ?? model.GetTypeInfo(access.Expression, token).Type) is { } qualifier ? [qualifier] : [];
                }
                else
                {
                    lookups = Enclosing(model.GetEnclosingSymbol(name.SpanStart, token)?.ContainingType).Concat(imports).Concat(globalImports);
                }

                // An extension call is looked up in the static classes of the namespaces in scope, which no lookup type tells.
                var extension = bound is IMethodSymbol { ReducedFrom: not null } && _removedExtensions.Any(removed => removed.Name == name.Identifier.ValueText &&
                    (InScope(model, name, removed.Namespace) || imports.Concat(globalImports).Any(type => type.OriginalDefinition.ToDisplayString(KeyFormat) == removed.Type)));
                if (!extension && !lookups.Any(type => Bases(type).Any(lookup => _removedGenerated.Contains((lookup.OriginalDefinition.ToDisplayString(KeyFormat), name.Identifier.ValueText)))))
                {
                    continue;
                }

                var member = model.GetEnclosingSymbol(name.SpanStart, token);
                while (member is IMethodSymbol { MethodKind: MethodKind.LambdaMethod or MethodKind.LocalFunction })
                {
                    member = member.ContainingSymbol;
                }

                if (member is { ContainingType: not null })
                {
                    var key = Key(member);
                    Touched.Members.Add(key);
                    Touched.Kept[key] = new(StringComparer.Ordinal);
                    if (Touched.DroppedTypes.Remove(key))
                    {
                        Touched.Dropped.Add(key);
                    }
                }
            }
        }

        // The namespace encloses the name, or a using directive of its file (of any namespace block, to stay safe) or a global one imports it.
        bool InScope(SemanticModel model, SyntaxNode name, string space)
        {
            if (space.Length == 0)
            {
                return true;
            }

            for (var enclosing = model.GetEnclosingSymbol(name.SpanStart, token)?.ContainingNamespace; enclosing != null; enclosing = enclosing.ContainingNamespace)
            {
                if (!enclosing.IsGlobalNamespace && enclosing.ToDisplayString() == space)
                {
                    return true;
                }
            }

            // A directive can name its namespace relative to the one it is in, so it is compared by what it binds to.
            return compilation.SyntaxTrees.Where(tree => tree == model.SyntaxTree || tree.GetRoot(token) is CompilationUnitSyntax { Usings: var usings } &&
                    usings.Any(directive => directive.GlobalKeyword.RawKind != 0))
                .Any(tree =>
                {
                    var treeModel = tree == model.SyntaxTree ? model : compilation.GetSemanticModel(tree);
                    return tree.GetRoot(token).DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>()
                        .Where(directive => directive.Alias == null && directive.StaticKeyword.RawKind == 0 && directive.NamespaceOrType != null &&
                            (tree == model.SyntaxTree || directive.GlobalKeyword.RawKind != 0))
                        .Any(directive => treeModel.GetSymbolInfo(directive.NamespaceOrType!, token).Symbol is INamespaceSymbol imported &&
                            imported.ToDisplayString() == space);
                });
        }

        List<ITypeSymbol> StaticImports(SemanticModel model, Func<UsingDirectiveSyntax, bool> filter) => model.SyntaxTree.GetRoot(token)
            .DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>()
            .Where(directive => directive.StaticKeyword.RawKind != 0 && directive.NamespaceOrType != null && filter(directive))
            .Select(directive => model.GetSymbolInfo(directive.NamespaceOrType!, token).Symbol).OfType<ITypeSymbol>().ToList();

        static IEnumerable<ITypeSymbol> Enclosing(INamedTypeSymbol? type)
        {
            for (; type != null; type = type.ContainingType)
            {
                yield return type;
            }
        }

        static IEnumerable<ITypeSymbol> Bases(ITypeSymbol? type)
        {
            for (; type != null; type = type.BaseType)
            {
                yield return type;
            }
        }
    }

    /// <summary>
    /// The top-level statements of a test executable run before every test it hosts, though no test calls them. Marks the host's own
    /// entry point changed, which only its own tests start from. Those of an application run only when a test calls its entry point.
    /// </summary>
    internal void ResolveEntryPoint(Compilation compilation)
    {
        if (Reachability.IsTestHost(compilation))
        {
            Touched.Members.Add(Reachability.EntryPointKey(compilation.AssemblyName));
        }
    }

    /// <summary>Whether indexing the sources could narrow the selection of some project.</summary>
    internal bool CanNarrow => Precise || _typeLevel || _analyzerFiles.Count > 0 || _resxFiles.Count > 0;

    /// <summary>
    /// Whether <see cref="Reach"/> can judge the change. It needs every changed member in the index, except removed
    /// ones. A change that uses static mutable state can affect tests that never run it.
    /// </summary>
    internal bool CanFollowTests => CanFollow(null);

    /// <param name="files">The changed files that a project can use, or null for all of them.</param>
    internal bool CanFollow(IReadOnlySet<string>? files)
    {
        if (Reach == null || Changed.Count == 0 && !_typeLevel && _analyzerFiles.Count == 0 && _resxFiles.Count == 0 ||
            _removedReferences.Overlaps(_staticNames ??= _static.Where(key => !key.StartsWith("type:", StringComparison.Ordinal))
                .Select(MemberOf).ToHashSet(StringComparer.Ordinal)))
        {
            return false;
        }

        // Members outside a file come from a direct comparison.
        var changes = _files.Where(pair => files == null || pair.Key.Length == 0 || files.Contains(pair.Key)).Select(pair => pair.Value).Append(_rebound).ToArray();
        return changes.SelectMany(change => change.Changed).All(key => (Reach.Contains(key) || _removedNames.Contains(MemberOf(key))) && !UsesStaticState(key)) &&
            !changes.SelectMany(change => change.Bases).Any(type => Reach.MayBeModelConfiguration(type, Touched.Types)) &&
            !changes.SelectMany(change => change.Types).Any(type => _static.Contains("type:" + type)) &&
            !changes.SelectMany(change => change.TypeMembers).Any(key => MemberOf(key) == "*" ? UsersOfStaticState.Contains(TypeOf(key)) : UsesStaticState(key));

        bool UsesStaticState(string key) => _static.Contains("type:" + TypeOf(key)) || _calls.TryGetValue(key, out var calls) && calls.Overlaps(_static);
    }

    private bool _changesBases;
    // The files whose new types have a base from a changed using directive.
    private readonly HashSet<FileChange> _newBases = [];
    // By the full path of the file, because another project or file can have a type of the same name.
    private readonly Dictionary<string, TypeChanges> _changesByPath = new(Repository.PathsComparer);
    private HashSet<string>? _usersOfStaticState;
    private HashSet<string> UsersOfStaticState => _usersOfStaticState ??= _calls.Where(pair => pair.Value.Overlaps(_static))
        .Select(pair => TypeOf(pair.Key)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a recording that lists this member saw the change run. Metadata writes Type`1 for Type&lt;T&gt;.</summary>
    internal bool Observes(string key)
    {
        if (Changed.Contains(key))
        {
            return true;
        }

        if (!_typeLevel)
        {
            return false;
        }

        _observable ??= Changed.Concat(Touched.Members).Select(member => Reachability.MetadataName(TypeOf(member)) + "::" + MemberOf(member))
            .Concat(Touched.Types.Select(Reachability.MetadataName)).ToHashSet(StringComparer.Ordinal);
        return _observable.Contains(key) || _observable.Contains(TypeOf(key));
    }

    private HashSet<string>? _observable;

    /// <summary>Whether a declared link to this type or member can mean a changed type.</summary>
    internal bool TouchesLink(string name)
    {
        if (Touched.Types.Count == 0 && Touched.MembersChanged.Count == 0 && Touched.Members.Count == 0)
        {
            return false;
        }

        if (name.Contains("::", StringComparison.Ordinal))
        {
            if (Touched.Members.Contains(name))
            {
                return true;
            }

            // Derived::Extra names a member that Derived inherits when its base type gained or changed Base::Extra. Only a member of
            // that name, declared by the linked type or one it derives from, matches: an added member does not match every member of
            // the derived type, nor a same-named member of an unrelated type.
            var member = name[name.IndexOf("::", StringComparison.Ordinal)..];
            if (Touched.MembersChanged.Count > 0 &&
                (Reach?.InheritsChanged(TypeOf(name), member, Touched) ?? Touched.Members.Any(changed => changed.EndsWith(member, StringComparison.Ordinal))) &&
                (Reach?.MembersChangedOf(TypeOf(name), Touched) ?? true))
            {
                return true;
            }
        }
        else if (Touched.MembersChanged.Contains(name) ||
                 // The member list of a derived type includes what its base types gained.
                 Touched.MembersChanged.Count > 0 && (Reach?.MembersChangedOf(name, Touched) ?? true))
        {
            return true;
        }

        if (Touched.Types.Count == 0 && Touched.InterfaceMembersAdded.Count == 0)
        {
            return false;
        }

        var type = name.Contains("::", StringComparison.Ordinal) ? TypeOf(name) : name;
        // Without an index, nothing says whether the type derives from a changed one.
        return Reach?.IsTouched(type, Touched) ?? true;
    }

    // An edit of only comments and whitespace changes no member, unless it moves a line that CallerLineNumber passes on.
    public bool Precise => (Changed.Count > 0 || _analyzerFiles.Count > 0 || _files.Values.Any(change => change.OnlyTrivia)) && !_typeLevel && !MayRebind;

    internal bool MayRebind => _mayRebind ??=
        _removedNames.Overlaps(_extensionNames) || _changedNames.Overlaps(_referencedNames);

    // Members the compiler calls through a pattern instead of an explicit invocation.
    internal static readonly HashSet<string> PatternMembers = new(StringComparer.Ordinal)
    {
        "GetAwaiter", "GetResult", "IsCompleted", "OnCompleted", "UnsafeOnCompleted", "GetEnumerator",
        "GetAsyncEnumerator", "MoveNext", "MoveNextAsync", "Current", "Dispose", "DisposeAsync", "Deconstruct",
        "Add", "Select", "SelectMany", "Where", "Join", "GroupJoin", "GroupBy", "OrderBy", "OrderByDescending",
        "ThenBy", "ThenByDescending", "Cast", "Slice", "GetPinnableReference", "AppendLiteral", "AppendFormatted",
        // Tuple comparisons invoke element operators without separate comparison expressions.
        "op_Equality", "op_Inequality",
        // Tuple conversions and compound assignments can insert conversions without a source expression.
        "op_Implicit", "op_Explicit", "op_CheckedExplicit",
        "op_True", "op_False", "Invoke", "Main", "Finalize", "ToString", "Equals", "GetHashCode"
    };

    /// <param name="types">Whether an edit outside a method body can mark its type as changed. Only <see cref="Reachability"/> can follow that.</param>
    internal static async Task<SourceImpact> ReadAsync(Repository repository, string[]? changes = null, bool types = false,
        ProjectInfo[]? projects = null, HashSet<string>? declaredFiles = null)
    {
        var impact = new SourceImpact();
        changes ??= repository.Changes;
        var sources = new List<string>();
        var analyzerFiles = new List<string>();
        var resxFiles = new List<(string File, string[] BaseNames)>();

        foreach (var file in changes)
        {
            switch (Classify(file, types, projects, declaredFiles, out var baseNames))
            {
                case ChangedFileKind.Source:
                    sources.Add(file);
                    break;
                case ChangedFileKind.AnalyzerInput:
                    analyzerFiles.Add(file);
                    break;
                case ChangedFileKind.EmbeddedResx:
                    resxFiles.Add((file, baseNames!));
                    break;
                default:
                    impact.Opaque(file, "it is not a C# file");
                    break;
            }
        }

        var toFetch = sources.Concat(analyzerFiles).Concat(resxFiles.Select(r => r.File)).ToArray();
        if (toFetch.Length == 0)
        {
            return impact;
        }

        HashSet<string> existing;
        try
        {
            existing = (await Repository.GitAsync(repository.Root, ["ls-tree", "-z", "--name-only", repository.MergeBase, "--", .. toFetch]))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        }
        catch (InvalidOperationException error)
        {
            foreach (var file in toFetch)
            {
                impact.Opaque(file, "git cannot list the files of the merge base: " + error.Message);
            }

            return impact;
        }

        async Task<(bool Ok, string? Original)> ReadOriginalAsync(string file)
        {
            if (!existing.Contains(file))
            {
                return (true, null);
            }

            try
            {
                return (true, await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{file}"));
            }
            catch (InvalidOperationException error)
            {
                impact.Opaque(file, "git cannot read the version of the merge base: " + error.Message);
                return (false, null);
            }
        }

        foreach (var file in sources)
        {
            var (ok, original) = await ReadOriginalAsync(file);
            if (!ok)
            {
                continue;
            }

            impact.Originals[file] = original;
            impact.Read(file, original, File.Exists(file) ? await File.ReadAllTextAsync(file) : null, types);
        }

        foreach (var file in analyzerFiles)
        {
            var (ok, original) = await ReadOriginalAsync(file);
            if (!ok)
            {
                continue;
            }

            impact.Originals[file] = original;
            impact.ReadAnalyzerFile(file, original);
        }

        foreach (var (file, baseNames) in resxFiles)
        {
            var (ok, original) = await ReadOriginalAsync(file);
            if (!ok)
            {
                continue;
            }

            impact.Originals[file] = original;
            var (read, current, error) = await ReadCurrentAsync(file);
            if (!read)
            {
                impact.Opaque(file, "cannot read it: " + error);
                continue;
            }

            impact.ReadResx(file, original, current, baseNames);
        }

        return impact;
    }

    /// <summary>
    /// The current text of a changed file, or <c>null</c> when it is gone. <c>Ok</c> is false when it exists but cannot be read, as
    /// when an editor replaces or locks it: its content is then unknown, not deleted.
    /// </summary>
    internal static async Task<(bool Ok, string? Text, string? Error)> ReadCurrentAsync(string file)
    {
        if (!File.Exists(file))
        {
            return (true, null, null);
        }

        try
        {
            return (true, await File.ReadAllTextAsync(file), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Even a file that vanished after the check is not known to be deleted.
            return (false, null, error.Message);
        }
    }

    internal enum ChangedFileKind { Source, AnalyzerInput, EmbeddedResx, Opaque }

    /// <summary>How a changed file is compared, from the roles that the projects give it.</summary>
    internal static ChangedFileKind Classify(string file, bool types, ProjectInfo[]? projects, HashSet<string>? declaredFiles, out string[]? baseNames)
    {
        baseNames = null;
        // A C# file that no project compiles, but that analyzers read, such as AdditionalFiles, is an analyzer input. A deleted file
        // is no longer a current Compile item, so the merge base's membership counts too.
        if (file.EndsWith(".cs", StringComparison.Ordinal) &&
            (projects == null || projects.Any(p => p.Sources.Contains(file) || p.BaselineSources.Contains(file)) ||
             !IsAnalyzerOnly(file, projects, declaredFiles)))
        {
            return ChangedFileKind.Source;
        }

        if (IsAnalyzerOnly(file, projects, declaredFiles))
        {
            return ChangedFileKind.AnalyzerInput;
        }

        // A .resx file that is also read another way, such as copied Content, is compared entry by entry only when it is
        // nothing but an embedded resource.
        if (types && file.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) &&
            declaredFiles?.Contains(file) != true &&
            projects != null &&
            !projects.Any(p => p.NonEmbeddedResx.Contains(file)) &&
            projects.SelectMany(p => p.EmbeddedResources.GetValueOrDefault(file) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } names)
        {
            baseNames = names;
            return ChangedFileKind.EmbeddedResx;
        }

        return ChangedFileKind.Opaque;
    }

    internal static bool IsAnalyzerOnly(string file, ProjectInfo[]? projects, HashSet<string>? declaredFiles)
    {
        if (projects == null || declaredFiles?.Contains(file) == true)
        {
            return false;
        }

        if (projects.Any(p => p.RuntimeInputs.Contains(file)))
        {
            return false;
        }

        return projects.Any(p => p.AnalyzerInputs.Contains(file));
    }

    /// <summary>Records a compile-time-only analyzer/config file change (e.g. AdditionalFiles, .editorconfig, .globalconfig) (#8194).</summary>
    internal void ReadAnalyzerFile(string file, string? before)
    {
        _analyzerFiles.Add(file);
        _files[file] = new FileChange { Before = before, OnlyTrivia = true };
    }

    /// <summary>Records an entry-level diff of an embedded .resx file (#8193).</summary>
    internal void ReadResx(string file, string? before, string? after, IReadOnlyCollection<string> baseNames)
    {
        _files[file] = new FileChange { Before = before };
        if (baseNames.Count == 0)
        {
            Opaque(file, "cannot determine the resource base name");
            return;
        }

        var changedKeys = ResxImpact.Diff(before, after, out var reason);
        if (changedKeys == null)
        {
            Opaque(file, reason ?? "cannot compare .resx entries");
            return;
        }

        _resxFiles.Add(file);
        if (changedKeys.Count > 0)
        {
            _typeLevel = true;
            foreach (var baseName in baseNames)
            {
                foreach (var key in changedKeys)
                {
                    Touched.Resources.Add(baseName + "::" + key);
                }
            }
        }
    }

    /// <summary>Records the difference between two versions of a file, or that they cannot be compared.</summary>
    internal void Read(string file, string? before, string? after, bool types)
    {
        _files[file] = _file = new FileChange { Before = before, Edited = before != null && after != null && before != after };
        if (before != null && after != null)
        {
            _file.Lines = ChangedLines(before, after);
        }

        // A deleted or added file can hold a constructor of a partial type that lives on in another file.
        var (oldRoot, newRoot) = (CSharpSyntaxTree.ParseText(before ?? "").GetRoot(), CSharpSyntaxTree.ParseText(after ?? "").GetRoot());
        RecordInitialization(oldRoot, newRoot);
        RecordAdded(oldRoot, newRoot);
        RecordBases(TypeChanges.ChangesBases(oldRoot, newRoot));

        if (before == null && after == null)
        {
            Opaque(file, "neither version can be read");
        }
        else if (!Compare(before, after, types))
        {
            string? reason = "an edit outside a method body needs --reachable";
            if (!types || !CompareTypes(before, after, file, out reason))
            {
                Opaque(file, reason ?? "it cannot be compared");
            }
        }
    }

    // Compares lines from both ends. Line breaks stay in the lines, so a file whose line endings change differs on every line.
    private static (int First, int End, bool Moves)? ChangedLines(string before, string after)
    {
        // The lines as Roslyn counts them, without their breaks: a checkout can turn them into CRLF, which moves no line.
        var old = Microsoft.CodeAnalysis.Text.SourceText.From(before).Lines.Select(line => line.ToString()).ToArray();
        var current = Microsoft.CodeAnalysis.Text.SourceText.From(after).Lines.Select(line => line.ToString()).ToArray();
        var first = 0;
        while (first < old.Length && first < current.Length && old[first] == current[first])
        {
            first++;
        }

        if (first == old.Length && first == current.Length)
        {
            return null;
        }

        var same = 0;
        while (same < old.Length - first && same < current.Length - first && old[^(same + 1)] == current[^(same + 1)])
        {
            same++;
        }

        return (first, current.Length - same, old.Length != current.Length);
    }

    /// <summary>
    /// Whether to compare what source generators write with what they wrote on the merge base. A changed type can change what a
    /// generator collects. So can an edit of only comments or one that moves lines: a generator can write a comment or a line.
    /// </summary>
    internal bool ComparesGenerated => Touched.Types.Count > 0 || Touched.MembersChanged.Count > 0 || Touched.Members.Count > 0 ||
        _analyzerFiles.Count > 0 || _resxFiles.Count > 0 ||
        _files.Values.Any(change => change.OnlyTrivia || change.Lines is { Moves: true });

    /// <summary>Records that generated output differs from that of the merge base, which the comparison of the sources did not see.</summary>
    internal void GeneratedChanged()
    {
        _typeLevel = true;
        _observable = null;
    }

    /// <summary>The edited C# files whose lines can have moved.</summary>
    internal IEnumerable<string> MovedFiles => _files.Where(pair => pair.Value.Edited).Select(pair => pair.Key);

    /// <summary>
    /// Marks the code that passes a line that the edit changed to a <c>[CallerLineNumber]</c> parameter, by leaving out the argument.
    /// The comparison ignores lines, so it cannot tell that such a call passes another value now.
    /// </summary>
    internal void ResolveCallerLines(string file, SemanticModel model, CancellationToken token = default)
    {
        if (!_files.TryGetValue(file, out var change) || !change.Edited || IsOpaque(file))
        {
            return;
        }

        // Without lines that differ apart from line breaks, no line moved.
        var (first, end, moves) = change.Lines ?? (int.MaxValue, 0, false);
        const string line = "System.Runtime.CompilerServices.CallerLineNumberAttribute";
        const string expression = "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute";
        var tree = model.SyntaxTree;
        // The calls of the merge base, by the member that makes them, what they call and their place among those calls.
        Dictionary<string, SyntaxNode>? earlier = null;
        Dictionary<SyntaxNode, string>? current = null;
        foreach (var node in tree.GetRoot(token).DescendantNodes())
        {
            if (!IsCall(node))
            {
                continue;
            }

            // A moved call passes another line. The text that CallerArgumentExpression passes on keeps spaces, comments and line
            // breaks, which the comparison of the code ignores: compare it with that of the same call of the merge base.
            var lines = tree.GetLineSpan(node.Span, token);
            var moved = lines.EndLinePosition.Line >= first && (moves || lines.StartLinePosition.Line < end);
            if (!(moved && Passes(node, line)) && !PassesNewText(node))
            {
                continue;
            }

            if (Owner(node) is not { } key)
            {
                // An attribute of a type, a parameter of one or the assembly: the type stores the value, so anything can read it.
                Opaque(file, "an attribute that takes [CallerLineNumber] or [CallerArgumentExpression] moved or changed");
                return;
            }

            Changed.Add(key);
            change.Changed.Add(key);
            _observable = null;
        }

        // Whether the call leaves out a CallerArgumentExpression argument whose expression has other text than in the same call before.
        bool PassesNewText(SyntaxNode node)
        {
            var captured = Captured(node);
            if (captured.Count == 0)
            {
                return false;
            }

            if (change.Before == null)
            {
                return true;
            }

            earlier ??= Calls(CSharpSyntaxTree.ParseText(change.Before).GetRoot(token)).GroupBy(pair => pair.Value, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);
            current ??= Calls(tree.GetRoot(token));
            return !earlier.TryGetValue(current[node], out var old) || captured.Any(pair => Text(old, pair.Place) != pair.Text);
        }

        // Where each captured expression is, as in "receiver", "name:value" or "index:0", and its text.
        List<(string Place, string Text)> Captured(SyntaxNode node)
        {
            var result = new List<(string, string)>();
            if (node is AttributeSyntax applied)
            {
                if (model.GetSymbolInfo(applied, token).Symbol is IMethodSymbol constructor)
                {
                    var positional = (applied.ArgumentList?.Arguments ?? []).Where(argument => argument.NameEquals == null).ToArray();
                    foreach (var parameter in constructor.Parameters.Where(parameter => Takes(parameter, expression) && !Supplied(parameter)))
                    {
                        if (Target(parameter) is { } name && constructor.Parameters.FirstOrDefault(candidate => candidate.Name == name) is { } target &&
                            (positional.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == name) is { } named
                                ? ("name:" + name, named.Expression.ToString())
                                : target.Ordinal < positional.Length && positional[target.Ordinal].NameColon == null
                                    ? ("index:" + target.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture), positional[target.Ordinal].Expression.ToString())
                                    : default((string, string)?)) is { } place)
                        {
                            result.Add(place);
                        }
                    }

                    bool Supplied(IParameterSymbol parameter) => positional.Select((argument, index) =>
                        argument.NameColon?.Name.Identifier.ValueText ?? constructor.Parameters.ElementAtOrDefault(index)?.Name).Contains(parameter.Name);
                }

                return result;
            }

            var operation = model.GetOperation(node, token) is var found && found is IExpressionStatementOperation statement ? statement.Operation : found;
            var arguments = operation switch
            {
                IInvocationOperation call => call.Arguments,
                IObjectCreationOperation creation => creation.Arguments,
                IPropertyReferenceOperation indexer => indexer.Arguments,
                _ => []
            };
            // Each Add call of a collection initializer captures from its own arguments: compare the element it adds.
            if (Collected(operation) is { } collection && Implicit(collection, expression, model.Compilation) ||
                node is QueryExpressionSyntax && Passes(node, expression))
            {
                result.Add(("node", node.ToString()));
                return result;
            }

            // Each call of an interpolated string handler captures from its own arguments: compare the hole it formats.
            if (Handler(operation) is { } handler)
            {
                var holes = Holes(node);
                foreach (var calls in Handled(handler))
                {
                    foreach (var omitted in calls.Where(Omits))
                    {
                        if (Captures(calls, omitted) is not { } captured || !node.Span.Contains(captured.Span))
                        {
                            continue;
                        }

                        // The part of the hole that it captures: the value, the alignment or the format.
                        result.Add(captured.AncestorsAndSelf().OfType<InterpolationSyntax>().FirstOrDefault() is { } hole && holes.IndexOf(hole) is var at and >= 0 &&
                            Part(hole, captured) is { } part
                            ? ("hole:" + at.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + part, Piece(hole, part))
                            : ("node", node.ToString()));
                    }
                }

                return result;
            }

            if (operation is IObjectCreationOperation created)
            {
                var elements = Elements(node);
                foreach (var add in Added(created).Where(add => add.Arguments.Any(argument => Omits(argument) && Captures(add.Arguments, argument) != null)))
                {
                    result.Add(("element:" + elements.IndexOf(add.Syntax).ToString(System.Globalization.CultureInfo.InvariantCulture), add.Syntax.ToString()));
                }
            }

            foreach (var omitted in arguments.Where(Omits))
            {
                if (Captures(arguments, omitted) is not { } syntax)
                {
                    continue;
                }

                result.Add(syntax switch
                {
                    ArgumentSyntax { NameColon: { } colon } argument => ("name:" + colon.Name.Identifier.ValueText, argument.Expression.ToString()),
                    ArgumentSyntax { Parent: BaseArgumentListSyntax list } argument =>
                        ("index:" + list.Arguments.IndexOf(argument).ToString(System.Globalization.CultureInfo.InvariantCulture), argument.Expression.ToString()),
                    // The receiver of an extension method, as in (a + b).Capture().
                    _ when node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } && access.Expression == syntax => ("receiver", syntax.ToString()),
                    // The receiver of a conditional extension call, as in (a + b)?.Capture().
                    not ArgumentSyntax when node is InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } && Receiver(node) is { } receiver => ("receiver", receiver),
                    // Such as the elements of a params array: compare the whole call.
                    _ => ("node", node.ToString())
                });
            }

            return result;

            static bool Omits(IArgumentOperation argument) =>
                argument.ArgumentKind == ArgumentKind.DefaultValue && argument.Parameter is { } parameter && Takes(parameter, expression);

            // The syntax of the argument whose expression an omitted argument of the same call captures.
            static SyntaxNode? Captures(System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments, IArgumentOperation omitted) =>
                Target(omitted.Parameter!) is var name &&
                arguments.FirstOrDefault(argument => argument.Parameter?.Name == name && argument.ArgumentKind != ArgumentKind.DefaultValue) is { Syntax: var syntax }
                    ? syntax
                    : null;
        }

        // The receiver of a call to a member: before the dot, or before ?. for a conditional access.
        static string? Receiver(SyntaxNode node) => node switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Expression.ToString(),
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } => node.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(conditional => conditional.WhenNotNull.Span.Contains(node.Span))?.Expression.ToString(),
            _ => null
        };

        static string? Part(InterpolationSyntax hole, SyntaxNode captured) =>
            hole.Expression.Span.Contains(captured.Span) ? "value" :
            hole.AlignmentClause?.Span.Contains(captured.Span) == true ? "alignment" :
            hole.FormatClause?.Span.Contains(captured.Span) == true ? "format" : null;

        static string Piece(InterpolationSyntax hole, string part) => part switch
        {
            "value" => hole.Expression.ToString(),
            "alignment" => hole.AlignmentClause?.Value.ToString() ?? "",
            _ => hole.FormatClause?.FormatStringToken.Text ?? ""
        };

        // The holes of an interpolated string, in order.
        static List<InterpolationSyntax> Holes(SyntaxNode node) =>
            node is InterpolatedStringExpressionSyntax text ? text.Contents.OfType<InterpolationSyntax>().ToList() : [];

        // The elements of the collection initializers of a creation, in order.
        static List<SyntaxNode> Elements(SyntaxNode node) => node.DescendantNodes()
            .Where(child => child.Parent is InitializerExpressionSyntax parent && parent.IsKind(SyntaxKind.CollectionInitializerExpression)).ToList();

        // TUnit's test attributes derive from BaseTestAttribute, which keeps the place of the test only to report it.
        static bool ReportsTest(INamedTypeSymbol? type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (current.ToDisplayString() == "TUnit.Core.BaseTestAttribute")
                {
                    return true;
                }
            }

            return false;
        }

        static string? Target(IParameterSymbol parameter) => parameter.GetAttributes()
            .FirstOrDefault(applied => applied.AttributeClass?.ToDisplayString() == expression)?.ConstructorArguments.FirstOrDefault().Value as string;

        // The text at the same place of a call of the merge base.
        static string? Text(SyntaxNode node, string place)
        {
            if (place == "node")
            {
                return node.ToString();
            }

            if (place.StartsWith("element:", StringComparison.Ordinal))
            {
                var elements = Elements(node);
                var at = int.Parse(place[8..], System.Globalization.CultureInfo.InvariantCulture);
                return at >= 0 && at < elements.Count ? elements[at].ToString() : null;
            }

            if (place == "receiver")
            {
                return Receiver(node);
            }

            if (place.StartsWith("hole:", StringComparison.Ordinal))
            {
                var holes = Holes(node);
                var parts = place.Split(':');
                var at = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                return at >= 0 && at < holes.Count ? Piece(holes[at], parts[2]) : null;
            }

            var arguments = node switch
            {
                AttributeSyntax applied => (applied.ArgumentList?.Arguments ?? []).Where(argument => argument.NameEquals == null)
                    .Select(argument => (Name: argument.NameColon?.Name.Identifier.ValueText, Text: argument.Expression.ToString())).ToArray(),
                _ => (node switch
                {
                    InvocationExpressionSyntax call => call.ArgumentList,
                    BaseObjectCreationExpressionSyntax creation => creation.ArgumentList,
                    ConstructorInitializerSyntax initializer => initializer.ArgumentList,
                    PrimaryConstructorBaseTypeSyntax primary => primary.ArgumentList,
                    ElementAccessExpressionSyntax access => access.ArgumentList,
                    ElementBindingExpressionSyntax binding => (BaseArgumentListSyntax)binding.ArgumentList,
                    ImplicitElementAccessSyntax access => access.ArgumentList,
                    _ => null
                })?.Arguments.Select(argument => (Name: argument.NameColon?.Name.Identifier.ValueText, Text: argument.Expression.ToString())).ToArray() ?? []
            };
            return place.StartsWith("name:", StringComparison.Ordinal)
                ? arguments.FirstOrDefault(argument => argument.Name == place[5..]).Text
                : int.Parse(place[6..], System.Globalization.CultureInfo.InvariantCulture) is var index && index < arguments.Length ? arguments[index].Text : null;
        }

        // Each call with the declarations around it, what it calls and how many such calls come before it there.
        static Dictionary<SyntaxNode, string> Calls(SyntaxNode root)
        {
            var result = new Dictionary<SyntaxNode, string>();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var node in root.DescendantNodes().Where(IsCall))
            {
                var scope = string.Join("/", node.Ancestors().Reverse().Select(Label).OfType<string>()) + "|" + Callee(node);
                counts[scope] = counts.GetValueOrDefault(scope) + 1;
                result[node] = scope + "#" + counts[scope].ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return result;

            static string? Label(SyntaxNode node) => node switch
            {
                BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
                TypeDeclarationSyntax type => type.Identifier.ValueText + "`" + (type.TypeParameterList?.Parameters.Count ?? 0),
                MethodDeclarationSyntax method => method.Identifier.ValueText + Tokens(method.ParameterList),
                ConstructorDeclarationSyntax constructor => (constructor.Modifiers.Any(SyntaxKind.StaticKeyword) ? ".cctor" : ".ctor") + Tokens(constructor.ParameterList),
                BaseMethodDeclarationSyntax other => other.Kind() + Tokens(other.ParameterList),
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                IndexerDeclarationSyntax indexer => "this" + Tokens(indexer.ParameterList),
                EventDeclarationSyntax declared => declared.Identifier.ValueText,
                AccessorDeclarationSyntax accessor => accessor.Keyword.ValueText,
                VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax } field => field.Identifier.ValueText,
                GlobalStatementSyntax => "<top>",
                _ => null
            };

            static string Callee(SyntaxNode node) => node switch
            {
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Name.Identifier.ValueText,
                InvocationExpressionSyntax { Expression: SimpleNameSyntax name } => name.Identifier.ValueText,
                InvocationExpressionSyntax call => Tokens(call.Expression),
                ObjectCreationExpressionSyntax creation => "new " + Tokens(creation.Type),
                AttributeSyntax applied => "[" + Tokens(applied.Name),
                _ => node.Kind().ToString()
            };

            static string Tokens(SyntaxNode node) => string.Concat(node.DescendantTokens().Select(token => token.Text));
        }

        static bool IsCall(SyntaxNode node) => node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax or
            PrimaryConstructorBaseTypeSyntax or ElementAccessExpressionSyntax or ElementBindingExpressionSyntax or AttributeSyntax or CollectionExpressionSyntax or ImplicitElementAccessSyntax or
            InterpolatedStringExpressionSyntax or QueryExpressionSyntax;

        // TUnit's own attributes take the line only to report where a test is.
        // foreach and await call methods by a pattern too, but C# rejects optional parameters on those.
        bool Passes(SyntaxNode node, string attribute) => node is QueryExpressionSyntax
            // A query calls Select, Where and the like without naming them.
            ? model.GetOperation(node, token)?.DescendantsAndSelf().OfType<IInvocationOperation>()
                .Any(call => call.IsImplicit && LeavesOut(call.Arguments, attribute)) == true
            : PassesCall(node, attribute);

        bool PassesCall(SyntaxNode node, string attribute) => node is AttributeSyntax applied
            ? model.GetSymbolInfo(applied, token).Symbol is IMethodSymbol constructor &&
                !(attribute == line && ReportsTest(constructor.ContainingType)) &&
                constructor.Parameters.Any(parameter => Takes(parameter, attribute) &&
                !(applied.ArgumentList?.Arguments ?? []).Where(argument => argument.NameEquals == null)
                    .Select((argument, index) => argument.NameColon?.Name.Identifier.ValueText ?? constructor.Parameters.ElementAtOrDefault(index)?.Name)
                    .Contains(parameter.Name))
            : (model.GetOperation(node, token) is var operation && operation is IExpressionStatementOperation statement ? statement.Operation : operation) switch
            {
                IInvocationOperation call => LeavesOut(call.Arguments, attribute),
                IObjectCreationOperation creation => LeavesOut(creation.Arguments, attribute) ||
                    Added(creation).Any(add => LeavesOut(add.Arguments, attribute)),
                IPropertyReferenceOperation indexer => LeavesOut(indexer.Arguments, attribute),
                var other => Collected(other) is { } collection ? Implicit(collection, attribute, model.Compilation) :
                    Handler(other) is { } handler && Handled(handler).Any(arguments => LeavesOut(arguments, attribute))
            };

        // The handler that an interpolated string, or the sum of such strings, is converted to.
        static IInterpolatedStringHandlerCreationOperation? Handler(IOperation? operation)
        {
            for (var current = operation; current != null; current = current.Parent)
            {
                switch (current)
                {
                    case IInterpolatedStringHandlerCreationOperation handler:
                        return handler;
                    case IInterpolatedStringOperation or IInterpolatedStringAdditionOperation:
                        continue;
                    default:
                        return null;
                }
            }

            return null;
        }

        // The calls that an interpolated string handler makes without naming them: its constructor and each Append call.
        static IEnumerable<System.Collections.Immutable.ImmutableArray<IArgumentOperation>> Handled(IInterpolatedStringHandlerCreationOperation handler) =>
            handler.DescendantsAndSelf().Where(operation => operation.IsImplicit).Select(operation => operation switch
            {
                IInvocationOperation call => call.Arguments,
                IObjectCreationOperation creation => creation.Arguments,
                _ => []
            });

        // A collection expression creates its type and calls Add, or a builder method, without naming either.
        static ICollectionExpressionOperation? Collected(IOperation? operation) => operation switch
        {
            ICollectionExpressionOperation collection => collection,
            IConversionOperation { Operand: ICollectionExpressionOperation collection } => collection,
            _ => null
        };

        // Whether a method that the collection expression calls can take the line or the text: the operations do not show the
        // Add calls, so any Add of the type that takes one element counts.
        static bool Implicit(ICollectionExpressionOperation collection, string attribute, Compilation compilation)
        {
            if (collection.ConstructMethod?.Parameters.Any(parameter => Takes(parameter, attribute)) == true)
            {
                return true;
            }

            if (collection.Elements.Length == 0 || collection.Type is not { } type)
            {
                return false;
            }

            // Only an Add that takes one element (every other parameter optional) and that an element converts to. An element
            // whose type is unknown can call any.
            var adds = Hierarchy(type).SelectMany(current => current.GetMembers("Add")).OfType<IMethodSymbol>()
                .Concat(type.AllInterfaces.SelectMany(face => face.GetMembers("Add")).OfType<IMethodSymbol>())
                .Concat((collection.SemanticModel?.LookupSymbols(collection.Syntax.SpanStart, type, "Add", includeReducedExtensionMethods: true) ?? [])
                    .OfType<IMethodSymbol>())
                .Where(add => add.Parameters.Length > 0 && add.Parameters.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams)).ToArray();
            return collection.Elements.Any(element => Element(element) is not { } added
                ? adds.Any(add => add.Parameters.Any(parameter => Takes(parameter, attribute)))
                : adds.Any(add => add.Parameters.Any(parameter => Takes(parameter, attribute)) &&
                    // A generic Add infers its type arguments from the element, which this does not: count it.
                    (add.IsGenericMethod || add.Parameters[0].Type.TypeKind == TypeKind.TypeParameter ||
                        compilation.ClassifyConversion(added, add.Parameters[0].Type).IsImplicit)));

            // The type of what an element adds, before C# converts it. Null for a constant, which converts to more types.
            static ITypeSymbol? Element(IOperation element) => element switch
            {
                ISpreadOperation spread => spread.ElementType,
                IConversionOperation { IsImplicit: true, Operand: var operand } => operand.ConstantValue.HasValue ? null : operand.Type,
                _ => element.ConstantValue.HasValue ? null : element.Type
            };
        }

        static IEnumerable<ITypeSymbol> Hierarchy(ITypeSymbol type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                yield return current;
            }
        }

        // The Add calls that a collection initializer makes, also of a collection that a member initializer fills.
        static IEnumerable<IInvocationOperation> Added(IObjectCreationOperation creation) =>
            creation.Initializer?.DescendantsAndSelf().OfType<IInvocationOperation>().Where(call => call.IsImplicit) ?? [];

        static bool LeavesOut(System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments, string attribute) => arguments.Any(argument =>
            argument.ArgumentKind == ArgumentKind.DefaultValue && argument.Parameter is { } parameter && Takes(parameter, attribute));

        static bool Takes(IParameterSymbol parameter, string attribute) =>
            parameter.GetAttributes().Any(applied => applied.AttributeClass?.ToDisplayString() == attribute);

        // The member whose code makes the call, as the index names it.
        string? Owner(SyntaxNode node)
        {
            foreach (var ancestor in node.AncestorsAndSelf())
            {
                var symbol = ancestor switch
                {
                    PrimaryConstructorBaseTypeSyntax { Parent.Parent: TypeDeclarationSyntax type } => model.GetDeclaredSymbol(type, token)?.InstanceConstructors
                        .FirstOrDefault(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(token) == type)),
                    GlobalStatementSyntax { Parent: CompilationUnitSyntax unit } => model.GetDeclaredSymbol(unit, token),
                    AccessorDeclarationSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or
                        VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax } => model.GetDeclaredSymbol(ancestor, token),
                    _ => null
                };
                if (symbol is { ContainingType: not null })
                {
                    return Key(symbol);
                }
            }

            return null;
        }
    }

    /// <summary>The synthesized entry point key for C# top-level statements (<c>Program.&lt;Main&gt;$</c>).</summary>
    internal const string TopLevelEntryPoint = "Program::<Main>$";

    /// <summary>The merge base version of each changed C# file, or null for an added file.</summary>
    internal Dictionary<string, string?> Originals { get; } = new(Repository.PathsComparer);

    /// <summary>
    /// Records every type that differs between two versions of a file. Returns false when the difference reaches
    /// code that names none of them.
    /// </summary>
    private bool CompareTypes(string? before, string? after, string file, out string? reason)
    {
        var oldRoot = CSharpSyntaxTree.ParseText(before ?? "").GetCompilationUnitRoot();
        var root = CSharpSyntaxTree.ParseText(after ?? "").GetCompilationUnitRoot();
        reason = root.ContainsDiagnostics || oldRoot.ContainsDiagnostics ? "a version does not parse"
            : (UnsupportedDirective(root) ?? UnsupportedDirective(oldRoot)) is { } directive
                ? $"it has a preprocessor directive that can hide code ({directive.ToString().Trim()})"
                : null;
        if (reason != null)
        {
            return false;
        }

        if (TypeChanges.Compare(oldRoot, root, out reason) is not { } changes)
        {
            return false;
        }

        _typeLevel = true;
        _mayRebind = null;
        foreach (var (old, method) in changes.Bodies)
        {
            var key = TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText;
            Changed.Add(key);
            _file.Changed.Add(key);
            RecordRemoved(old, [method]);
            RecordDropped(key, old, method);
            RecordWrittenTypes(key, old, method);
        }

        if (changes.TopLevelStatements is var (oldTopLevel, newTopLevel))
        {
            Changed.Add(TopLevelEntryPoint);
            _file.Changed.Add(TopLevelEntryPoint);
            foreach (var oldStatement in oldTopLevel)
            {
                RecordRemoved(oldStatement, newTopLevel);
            }
        }

        foreach (var (old, current) in changes.Edits)
        {
            RecordRemoved(old, current);
        }

        Touched.Types.UnionWith(changes.Types);
        Touched.Types.UnionWith(changes.NestedTypes);
        Touched.MembersChanged.UnionWith(changes.MembersChanged);
        Touched.InterfaceMembersAdded.UnionWith(changes.InterfaceMembersAdded);
        Touched.Members.UnionWith(changes.ChangedMembers);
        RecordDeclarations(changes);
        _file.Types.UnionWith(changes.Types);
        _file.Types.UnionWith(changes.NestedTypes);
        _file.TypeMembers.UnionWith(changes.Members);
        _file.TypeMembers.UnionWith(changes.NestedTypes.Select(type => type + "::*"));
        _file.RemovedBases.AddRange(changes.RemovedBases);
        _file.Names.UnionWith(changes.Names);
        foreach (var name in changes.Names)
        {
            if (changes.Scopes.TryGetValue(name, out var types))
            {
                if (!_file.Scopes.TryGetValue(name, out var all))
                {
                    _file.Scopes.Add(name, all = new(StringComparer.Ordinal));
                }

                all.UnionWith(types);
            }
            else
            {
                _file.Unscoped.Add(name);
            }
        }

        _file.Attributes.UnionWith(changes.Attributes);
        _file.BaseNames.UnionWith(changes.BaseNames);
        _changedNames.UnionWith(changes.Names);
        _changesByPath[Path.GetFullPath(file)] = changes;
        if (changes.AddedImports.Count + changes.RemovedImports.Count > 0)
        {
            _imports.Add(file, changes);
        }

        return true;
    }

    /// <summary>
    /// Records whether the edit, or the output that generators write for it, changes the bases of an existing type. The output of
    /// a later project can still tell that after ResolveImports.
    /// </summary>
    internal void RecordBases(bool changed)
    {
        if (!changed || _changesBases)
        {
            return;
        }

        _changesBases = true;
        foreach (var change in _newBases)
        {
            change.RemovedBases.Add(TypeChanges.RemovedBase.Unknown);
        }
    }

    /// <summary>Marks the code that changed using directives bind differently. The file stays opaque when that is unknown.</summary>
    internal void ResolveImports(string file, SemanticModel model, CancellationToken token = default)
    {
        // A file can belong to more than one compilation, such as one per target framework.
        if (!_imports.TryGetValue(file, out var changes) && !_resolvedImports.TryGetValue(file, out changes))
        {
            return;
        }

        var change = _files[file];
        if (TypeChanges.FindRebound(model, changes.AddedImports, changes.RemovedImports, token) is not { } nodes)
        {
            Opaque(file, "a changed using directive can change calls that the analysis cannot find, such as an extern alias, an added import or an operator");
            return;
        }

        foreach (var node in nodes)
        {
            if (node.Ancestors().FirstOrDefault(TypeChanges.IsType) is not { } type)
            {
                if (node.FirstAncestorOrSelf<GlobalStatementSyntax>() != null)
                {
                    var entryKey = model.SyntaxTree.GetRoot(token) is CompilationUnitSyntax unit &&
                        model.GetDeclaredSymbol(unit, token) is { ContainingType: not null } entry
                        ? Key(entry)
                        : TopLevelEntryPoint;
                    Changed.Add(entryKey);
                    change.Changed.Add(entryKey);
                    _observable = null;
                    continue;
                }

                Opaque(file, "a changed using directive changes code outside a type");
                return;
            }

            // The arguments of a base call are in the base list too, but they only change what the constructor runs.
            // The base of a type that this file adds named nothing before. But when an existing type gains or loses a base, the types
            // nested in it or in a type derived from it can find other nested types, and nothing records that their bases changed.
            if (node.FirstAncestorOrSelf<BaseTypeSyntax>()?.Type.Contains(node) == true)
            {
                if (_changesBases || !changes.AddedTypes.Contains(TypeChanges.Key(type)))
                {
                    // The base type reads the same, but nothing here tells what it named before.
                    change.RemovedBases.Add(TypeChanges.RemovedBase.Unknown);
                }
                else
                {
                    _newBases.Add(change);
                }
            }

            var key = TypeChanges.Key(type);
            if (node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } changed &&
                change.Changed.Contains(key + "::" + changed.Identifier.ValueText))
            {
                // Its statements can read the same and name another type now.
                var methodKey = key + "::" + changed.Identifier.ValueText;
                Touched.Kept[methodKey] = new(StringComparer.Ordinal);
                if (Touched.DroppedTypes.Remove(methodKey))
                {
                    Touched.Dropped.Add(methodKey);
                }
            }
            else
            {
                Touched.Types.Add(key);
                Touched.MayLoseMvcTypes = true;
                // A registration in it can name another type now, and nothing tells which one it named before. So can its base list
                // or a constructor, which changes what creating it runs.
                Touched.Rebound.Add(key);
                Touched.Initialized.Add(key);
                change.Types.Add(key);
                change.TypeMembers.Add(key + "::*");
            }
        }

        _imports.Remove(file);
        _resolvedImports[file] = changes;
    }

    private readonly Dictionary<string, TypeChanges> _resolvedImports = new(Repository.PathsComparer);

    /// <summary>The changed files whose using directives need the workspace.</summary>
    internal IEnumerable<string> ImportFiles => _imports.Keys.Concat(_resolvedImports.Keys);

    /// <summary>
    /// Whether this project needs a Roslyn compilation to resolve aliases, bases, imports, caller lines,
    /// or scoped static-member name rebinds on its cached files (#8202).
    /// </summary>
    internal bool NeedsCompilationForProject(ProjectInfo? project, IReadOnlySet<string>? visible,
        IEnumerable<WorkspaceAnalysis.FileIndex> cachedFiles)
    {
        if (project != null)
        {
            foreach (var (file, change) in _files)
            {
                if (file.Length == 0 || !project.Inputs.Contains(file))
                {
                    continue;
                }

                if (change.Edited || _imports.ContainsKey(file) || _resolvedImports.ContainsKey(file) ||
                    change.Attributes.Count > 0 || change.BaseNames.Count > 0 ||
                    change.RemovedBases.Any(r => r.Scopes.Count > 0))
                {
                    return true;
                }
            }
        }

        // Check if any cached file mentions a scoped changed static member name (CanName needs compilation)
        // or a generated file mentions any changed name (PendingRebinds needs Before()).
        var hasNamedChanges = _files.Any(pair => pair.Value.Names.Count > 0 &&
            (pair.Key.Length == 0 || visible == null || visible.Contains(pair.Key)));
        if (!hasNamedChanges)
        {
            return false;
        }

        foreach (var file in cachedFiles)
        {
            foreach (var (changedFile, change) in _files)
            {
                if (change.Names.Count == 0 || (changedFile.Length > 0 && visible != null && !visible.Contains(changedFile)))
                {
                    continue;
                }

                if (change.Names.Overlaps(file.Index.ReferencedNames))
                {
                    if (file.IsGenerated || change.Names.Any(n => file.Index.ReferencedNames.Contains(n) && !change.Unscoped.Contains(n) && change.Scopes.ContainsKey(n)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Checks the global using aliases of a compilation. One can give an attribute of a removed member the meaning of a
    /// hook, or stand for a removed base type. Other files cannot see the aliases of a file.
    /// </summary>
    /// <param name="project">
    /// The project of the compilation, whose inputs name the changed files that it can see, deleted ones included. Null for all of them.
    /// </param>
    internal void ResolveAliases(Compilation compilation, ProjectInfo? project = null, CancellationToken token = default)
    {
        var files = _files.Where(pair => pair.Key.Length > 0 && (pair.Value.Attributes.Count > 0 || pair.Value.BaseNames.Count > 0) &&
            project?.Inputs.Contains(pair.Key) != false).ToArray();
        if (files.Length == 0)
        {
            return;
        }

        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.GetRoot(token) is not CompilationUnitSyntax root || !root.Usings.Any(directive => directive.GlobalKeyword.RawKind != 0 && directive.Alias != null))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            foreach (var directive in root.Usings.Where(directive => directive.GlobalKeyword.RawKind != 0 && directive.Alias != null))
            {
                var alias = directive.Alias!.Name.Identifier.ValueText;
                var target = (model.GetDeclaredSymbol(directive, token) as IAliasSymbol)?.Target as INamedTypeSymbol;
                foreach (var (file, change) in files)
                {
                    // An attribute can leave out the suffix of an alias.
                    var attribute = change.Attributes.FirstOrDefault(name => name == alias || name + "Attribute" == alias);
                    if (attribute != null && (target == null || Hook(target) ||
                            target.ToDisplayString() == "System.Runtime.CompilerServices.ModuleInitializerAttribute"))
                    {
                        Opaque(file, $"a removed or changed member has the attribute {attribute}, which a global using alias makes {target?.ToDisplayString() ?? "unknown"}");
                    }

                    if (change.BaseNames.Contains(alias))
                    {
                        change.RemovedBases.Add(TypeChanges.RemovedBase.Unknown);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Which base that a removed or changed type no longer lists could have configured an Entity Framework model, which keeps the
    /// change from being followed into tests. Null when none could.
    /// </summary>
    /// <param name="files">The changed files that a project can use, or null for all of them.</param>
    internal string? ModelConfigurationReason(IReadOnlySet<string>? files)
    {
        if (Reach == null)
        {
            return null;
        }

        foreach (var (file, change) in _files.Where(pair => files == null || pair.Key.Length == 0 || files.Contains(pair.Key))
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal).Append(new("", _rebound)))
        {
            if (change.Bases.FirstOrDefault(removed => Reach.MayBeModelConfiguration(removed, Touched.Types)) is { } removed)
            {
                return (file.Length > 0 ? file + ": " : "") + (removed is { Owner: { } owner, Written: { } written }
                    ? $"{owner} no longer lists {written}, which could have been an Entity Framework configuration"
                    : "a type can have stopped naming a base that could have been an Entity Framework configuration");
            }
        }

        return null;
    }

    /// <summary>The bases that removed or changed types no longer list. For tests.</summary>
    internal IEnumerable<TypeChanges.RemovedBase> RemovedBases => _files.Values.SelectMany(change => change.Bases);

    /// <summary>
    /// Resolves the bases that removed or changed types no longer list, as the compiler would have found their names: in the
    /// compilation of the project of the file, which sees the assemblies that the project references and nothing else. A base of
    /// a library that is no model configuration is dropped. One of the repository is resolved to its name, so the index can tell
    /// whether it is one, now or before the change. Anything else stays unknown. Each project that owns the file adds what it finds.
    /// </summary>
    /// <param name="project">The project of the compilation, whose inputs name its changed files. Null for all of them.</param>
    internal void ResolveBases(Compilation compilation, ProjectInfo? project = null, CancellationToken token = default)
    {
        string[]? globals = null;
        // The syntax trees name files by their full paths.
        HashSet<string>? changed = null;
        foreach (var (file, change) in _files)
        {
            if (file.Length == 0 || project?.Inputs.Contains(file) == false || change.RemovedBases.All(removed => removed.Scopes.Count == 0) ||
                !change.ResolvedBy.Add(compilation))
            {
                continue;
            }

            // Global using directives of other files import into every file.
            globals ??= [.. compilation.SyntaxTrees.Select(tree => tree.GetRoot(token)).OfType<CompilationUnitSyntax>()
                .SelectMany(root => root.Usings).Where(directive => directive.GlobalKeyword.RawKind != 0 && directive.Alias == null &&
                    directive.StaticKeyword.RawKind == 0 && directive.NamespaceOrType is NameSyntax)
                .Select(directive => TypeChanges.Dotted((NameSyntax)directive.NamespaceOrType!).Replace("global::", ""))];
            foreach (var removed in change.RemovedBases.Where(removed => removed.Scopes.Count > 0))
            {
                if (Resolve(removed, file) is { } result)
                {
                    change.ResolvedBases.Add(result);
                }

                change.Settled.Add(removed);
            }
        }

        // Null when a library type that is no model configuration was found.
        TypeChanges.RemovedBase? Resolve(TypeChanges.RemovedBase removed, string file)
        {
            var parts = removed.Name.Split('.');
            // A nested type finds its base first in the types around it, with what they inherit.
            foreach (var container in removed.Containers)
            {
                if (container.TypeParameters.Contains(parts[0].Split('`')[0]) || compilation.GetTypeByMetadataName(container.MetadataName) is not { } outer)
                {
                    return removed.AsUnknown();
                }

                // The current compilation only tells what the removed type found when the edit changed none of the types it looked in,
                // other than removing it from the container: no base or nested type of theirs, also in a partial declaration elsewhere.
                changed ??= _files.Keys.Where(path => path.Length > 0).Select(Path.GetFullPath).ToHashSet(Repository.PathsComparer);
                var path = Path.GetFullPath(file);
                if (Owners(outer).Any(owner => owner.DeclaringSyntaxReferences.Any(reference => changed.Contains(reference.SyntaxTree.FilePath) &&
                        (!SymbolEqualityComparer.Default.Equals(owner, outer) || !Repository.PathsComparer.Equals(reference.SyntaxTree.FilePath, path)))))
                {
                    return removed.AsUnknown();
                }

                var (inner, ambiguous) = Inner(outer, parts[0]);
                // A type that the edit added to the container, whose name the removed type found elsewhere before.
                if (ambiguous || inner != null && SymbolEqualityComparer.Default.Equals(inner.ContainingType, outer) && !container.Nested.Contains(parts[0]) &&
                    inner.DeclaringSyntaxReferences.Any(reference => Repository.PathsComparer.Equals(reference.SyntaxTree.FilePath, path)))
                {
                    return removed.AsUnknown();
                }

                if (inner == null)
                {
                    // The edit removed a type of that name from it, or nothing there had that name.
                    if (container.Nested.Contains(parts[0]))
                    {
                        return removed.AsUnknown();
                    }

                    continue;
                }

                INamespaceOrTypeSymbol? current = inner;
                foreach (var part in parts.Skip(1))
                {
                    current = current == null ? null : Member(current, part, typesOnly: false);
                }

                return current is INamedTypeSymbol type ? Found(type) : removed.AsUnknown();
            }

            for (var i = 0; i < removed.Scopes.Count; i++)
            {
                var (namespaces, imported) = removed.Scopes[i];
                if (ReferenceEquals(namespaces, TypeChanges.RemovedBase.Unresolvable))
                {
                    return removed.AsUnknown();
                }

                IEnumerable<string[]> spaces = namespaces;
                if (imported && i == removed.Scopes.Count - 1)
                {
                    spaces = spaces.Concat(globals!.Select(name => new[] { name }));
                }

                var found = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                foreach (var candidates in spaces)
                {
                    // A using directive means the most specific of its namespaces that exists.
                    var space = candidates.Select(Namespace).FirstOrDefault(symbol => symbol != null);
                    if (space == null)
                    {
                        continue;
                    }

                    // An imported namespace only gives its types.
                    INamespaceOrTypeSymbol? current = Member(space, parts[0], typesOnly: imported);
                    foreach (var part in parts.Skip(1))
                    {
                        current = current == null ? null : Member(current, part, typesOnly: false);
                    }

                    if (current is INamedTypeSymbol type)
                    {
                        found.Add(type);
                    }
                    else if (current != null || Member(space, parts[0], typesOnly: imported) != null)
                    {
                        // The name leads somewhere that is not a type, which the compiler would not accept.
                        return removed.AsUnknown();
                    }
                }

                if (found.Count == 1)
                {
                    return Found(found.First());
                }

                if (found.Count > 1)
                {
                    return removed.AsUnknown();
                }
            }

            return removed.AsUnknown();

            TypeChanges.RemovedBase? Found(INamedTypeSymbol symbol) => Configures(symbol) ? removed.AsUnknown()
                : symbol.DeclaringSyntaxReferences.Length == 0 ? null : removed with { Resolved = MetadataName(symbol), Containers = [] };
        }

        // A type that the container declares or inherits, and that code inside it can use.
        (INamedTypeSymbol? Type, bool Ambiguous) Inner(INamedTypeSymbol container, string part)
        {
            var tick = part.IndexOf('`');
            var name = tick < 0 ? part : part[..tick];
            var arity = tick < 0 ? 0 : int.Parse(part[(tick + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            foreach (var owner in Owners(container))
            {
                var types = owner.GetTypeMembers(name, arity).Where(type => compilation.IsSymbolAccessibleWithin(type, container)).ToArray();
                if (types.Length > 0)
                {
                    return (types.Length == 1 ? types[0] : null, types.Length > 1);
                }
            }

            return (null, false);
        }

        // The types that code inside the container finds nested types in, in order.
        static IEnumerable<INamedTypeSymbol> Owners(INamedTypeSymbol container) =>
            container.TypeKind == TypeKind.Interface ? container.AllInterfaces.Prepend(container) : Bases(container);

        static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                yield return current;
            }
        }

        INamespaceSymbol? Namespace(string name)
        {
            var current = compilation.GlobalNamespace;
            foreach (var part in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                current = current.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);
                if (current == null)
                {
                    return null;
                }
            }

            return current;
        }

        INamespaceOrTypeSymbol? Member(INamespaceOrTypeSymbol container, string part, bool typesOnly)
        {
            var tick = part.IndexOf('`');
            var name = tick < 0 ? part : part[..tick];
            var arity = tick < 0 ? 0 : int.Parse(part[(tick + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            var types = container.GetTypeMembers(name, arity).Where(type => compilation.IsSymbolAccessibleWithin(type, compilation.Assembly)).ToArray();
            if (types.Length > 0)
            {
                return types.Length == 1 ? types[0] : null;
            }

            return !typesOnly && arity == 0 && container is INamespaceSymbol space ? space.GetNamespaceMembers().FirstOrDefault(member => member.Name == name) : null;
        }

        static bool Configures(INamedTypeSymbol type) => type.AllInterfaces.Prepend(type).Any(candidate =>
            candidate.MetadataName == "IEntityTypeConfiguration`1" && candidate.ContainingNamespace.ToDisplayString() == "Microsoft.EntityFrameworkCore");

        // The name that the index gives a type, with the number of type arguments of each part.
        static string MetadataName(INamedTypeSymbol type) => type.ContainingType is { } outer
            ? MetadataName(outer) + "." + type.MetadataName
            : (type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() + "." : "") + type.MetadataName;
    }

    /// <summary>
    /// Adds the index of one file. A changed name can bind differently in every file that mentions it, and the index
    /// of the current sources no longer shows the old target.
    /// </summary>
    /// <param name="files">The changed files that the project of the index can use, or null for all of them.</param>
    /// <param name="generated">
    /// The path of the file when a source generator wrote it. Its rebinding waits for <see cref="ResolveRebinds"/>: a generator
    /// can write a name only because the edit added it, as the factory of MessagePack mentions each new message type.
    /// </param>
    /// <param name="compilation">
    /// The compilation of the project, which tells the types through which a changed static member binds. Without it, every file
    /// that mentions the name of one rebinds.
    /// </param>
    /// <param name="path">The path of the file, which tells the types and bases that the edit added to it. Without it, the edit added none.</param>
    internal void MergeFile(string assembly, CallIndex index, IReadOnlyCollection<Reachability.Part> parts, IReadOnlySet<string>? files = null,
        string? generated = null, Compilation? compilation = null, string? path = null)
    {
        Merge(index);
        foreach (var part in parts)
        {
            (Reach ??= new()).Merge(assembly, part);
        }

        if (_removedNames.Overlaps(index.ExtensionNames))
        {
            Rebind(_rebound, _changedNames, parts, path);
        }

        foreach (var (file, change) in _files)
        {
            // Changes outside a file come from a direct comparison.
            if (change.Names.Count > 0 && (file.Length == 0 || files == null || files.Contains(file)) && change.Names.Overlaps(index.ReferencedNames))
            {
                // A static member, such as Reporter.Report, cannot bind in a file that cannot name its type, such as one that only calls
                // progress.Report or declares a Report of its own.
                var names = change.Names.Where(name => !index.ReferencedNames.Contains(name) || CanName(change, name, index, parts, compilation))
                    .ToHashSet(StringComparer.Ordinal);
                if (!names.Overlaps(index.ReferencedNames))
                {
                    continue;
                }

                if (generated != null)
                {
                    _pendingRebinds.Add((generated, change, names.Where(index.ReferencedNames.Contains).ToHashSet(StringComparer.Ordinal), parts));
                }
                else
                {
                    Rebind(change, names, parts, path);
                }
            }
        }
    }

    // Whether the file can bind the name to the changed member: always, unless only static members other than extension methods
    // have it. Those bind through their type, so the file must name the type, or a type derived from it, or declare a type inside one.
    private bool CanName(FileChange change, string name, CallIndex index, IReadOnlyCollection<Reachability.Part> parts, Compilation? compilation) =>
        compilation == null || change.Unscoped.Contains(name) || !change.Scopes.TryGetValue(name, out var types) ||
        types.Any(type => Scope(compilation, type) is not { } scope || index.ReferencedNames.Overlaps(scope.Names) ||
            parts.Any(part => part.Types.Keys.Any(scope.Types.Contains)));

    private Compilation? _scopeCompilation;
    private readonly Dictionary<string, (HashSet<string> Names, HashSet<string> Types)?> _scopes = new(StringComparer.Ordinal);

    /// <summary>
    /// The simple names of a type and of the types derived from it, and the keys of those types and of the types nested in them: a
    /// file has to name one or declare one to bind a static member of the type. Null when another file can bring its members into
    /// scope without a name, with a global using static directive or a global alias, or when the compilation does not find the type.
    /// </summary>
    private (HashSet<string> Names, HashSet<string> Types)? Scope(Compilation compilation, string metadataName)
    {
        if (!ReferenceEquals(_scopeCompilation, compilation))
        {
            _scopeCompilation = compilation;
            _scopes.Clear();
        }

        if (!_scopes.TryGetValue(metadataName, out var scope))
        {
            _scopes.Add(metadataName, scope = FindScope(compilation, metadataName));
        }

        return scope;

        static (HashSet<string> Names, HashSet<string> Types)? FindScope(Compilation compilation, string metadataName)
        {
            if (compilation.GetTypeByMetadataName(metadataName) is not { TypeKind: not TypeKind.Interface } type)
            {
                return null;
            }

            // A type derived from it lives in an assembly that references the assembly of the type, or one that does, as Leaf : Middle in
            // a third assembly derives from it through Middle without naming its assembly.
            var owners = new HashSet<string>(StringComparer.Ordinal) { type.ContainingAssembly.Identity.Name };
            var candidates = compilation.SourceModule.ReferencedAssemblySymbols.ToList();
            for (var found = true; found;)
            {
                found = false;
                foreach (var candidate in candidates.ToArray())
                {
                    if (candidate.Modules.Any(module => module.ReferencedAssemblies.Any(reference => owners.Contains(reference.Name))))
                    {
                        owners.Add(candidate.Identity.Name);
                        candidates.Remove(candidate);
                        found = true;
                    }
                }
            }

            var assemblies = compilation.SourceModule.ReferencedAssemblySymbols.Where(assembly => owners.Contains(assembly.Identity.Name))
                .Prepend(type.ContainingAssembly).Prepend(compilation.Assembly).Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default);
            var all = assemblies.SelectMany(assembly => TypesIn(assembly.GlobalNamespace)).ToArray();
            var derived = all.Where(candidate => Derives(candidate, type)).Prepend(type).ToHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var names = derived.Select(candidate => candidate.Name).ToHashSet(StringComparer.Ordinal);
            if (compilation.SyntaxTrees.Any(tree => tree.GetCompilationUnitRoot().Usings.Any(directive => directive.GlobalKeyword.RawKind != 0 &&
                    (directive.StaticKeyword.RawKind != 0 || directive.Alias != null) &&
                    directive.NamespaceOrType.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(simple => names.Contains(simple.Identifier.ValueText)))))
            {
                return null;
            }

            var keys = all.Where(candidate => Containers(candidate).Any(derived.Contains)).Append(type)
                .Select(candidate => candidate.OriginalDefinition.ToDisplayString(KeyFormat)).ToHashSet(StringComparer.Ordinal);
            return (names, keys);
        }

        static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol container) =>
            container.GetMembers().OfType<INamespaceOrTypeSymbol>().SelectMany(member => member is INamedTypeSymbol named ? TypesIn(named).Prepend(named) : TypesIn(member));

        static bool Derives(INamedTypeSymbol candidate, INamedTypeSymbol type)
        {
            for (var current = candidate.BaseType; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type))
                {
                    return true;
                }
            }

            return false;
        }

        static IEnumerable<INamedTypeSymbol> Containers(INamedTypeSymbol type)
        {
            for (var current = type; current != null; current = current.ContainingType)
            {
                yield return current;
            }
        }
    }

    /// <summary>The generated files whose rebinding waits for the names that their merge base output referenced.</summary>
    internal IReadOnlyCollection<string> PendingRebinds => _pendingRebinds.Select(pending => pending.Path).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Rebinds the generated files that <see cref="MergeFile"/> held back. A name can only bind differently in a file whose merge
    /// base version referenced it too: a mention that only the new output has was not bound to anything before, and the
    /// comparison of the output with that of the merge base covers it. A file that only the new output has rebinds nothing.
    /// </summary>
    /// <param name="before">The names that the merge base version of each file referenced, empty for a file it did not have, or null
    /// when they are not known, which rebinds every file as before.</param>
    internal void ResolveRebinds(IReadOnlyDictionary<string, HashSet<string>>? before)
    {
        foreach (var (path, change, names, parts) in _pendingRebinds)
        {
            if (before == null || !before.TryGetValue(path, out var referenced))
            {
                Rebind(change, names, parts);
            }
            else if (names.Where(referenced.Contains).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } kept)
            {
                Rebind(change, kept, parts);
            }
        }

        _pendingRebinds.Clear();
    }

    private void Rebind(FileChange change, HashSet<string> names, IReadOnlyCollection<Reachability.Part> parts, string? path = null)
    {
        var own = path == null ? null : _changesByPath.GetValueOrDefault(Path.GetFullPath(path));
        foreach (var part in parts)
        {
            // A base that the edit did not add can name an added type now, and nothing tells what it named before.
            if (part.Types.Any(type => own?.AddedTypes.Contains(type.Key) != true && type.Value.Parents
                    .Any(name => names.Contains(name.Split('`')[0]) && own?.AddedBases.Contains((type.Key, name)) != true)))
            {
                change.RemovedBases.Add(TypeChanges.RemovedBase.Unknown);
            }

            // Code that lists the names it mentions, such as the assembly attributes that every test host creates, only
            // binds differently when it mentions one of them.
            var members = part.Members.Where(pair => pair.Value.Mentions?.Overlaps(names) != false).Select(pair => pair.Key).ToArray();
            Touched.Types.UnionWith(part.Types.Keys);
            Touched.MayLoseMvcTypes = true;
            Touched.Members.UnionWith(members);
            // A registration among them can name another type now, and so can what creating them runs.
            Touched.Dropped.UnionWith(members);
            Touched.Initialized.UnionWith(part.Types.Keys);
            change.Types.UnionWith(part.Types.Keys);
            change.TypeMembers.UnionWith(members);
        }
    }

    // Compare whole expressions: A.Value can disappear while B.Value stays.
    private void RecordRemoved(SyntaxNode old, IReadOnlyCollection<SyntaxNode> current)
    {
        var kept = current.SelectMany(References).Select(name => name.Text).ToHashSet(StringComparer.Ordinal);
        _removedReferences.UnionWith(References(old).Where(name => !kept.Contains(name.Text)).Select(name => name.Name));

        static IEnumerable<(string Text, string Name)> References(SyntaxNode node) =>
            node.DescendantNodes().OfType<IdentifierNameSyntax>().Select(name =>
                ((name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access.WithoutTrivia() : (SyntaxNode)name).ToString(),
                    name.Identifier.ValueText));
    }

    /// <summary>
    /// Records a method whose edit dropped a statement, such as a registration of a module initializer. When the edit only added
    /// statements, records the others as kept: a registration that the merge base made the same way, in the same order, did not
    /// change.
    /// </summary>
    internal void RecordDropped(string key, BaseMethodDeclarationSyntax old, BaseMethodDeclarationSyntax current) => Keep(key, Matched(key, old, current));

    // Another declaration with the key, such as in another project, keeps only what both keep.
    private void Keep(string key, HashSet<string> matched)
    {
        if (Touched.Kept.TryGetValue(key, out var all))
        {
            all.IntersectWith(matched);
        }
        else
        {
            Touched.Kept.Add(key, matched);
        }
    }

    // The registrations of the current declaration that the merge base made in the same way, in the same order.
    // When only registration statements or type-dispatch branches were added or removed (keeping relative order of surviving statements),
    // records the types of dropped registrations/branches in Touched.DroppedTypes and keeps the surviving ones (#8190).
    // Empty (and marks Touched.Dropped when a non-registration statement or duplicate was dropped) otherwise.
    private HashSet<string> Matched(string key, BaseMethodDeclarationSyntax old, BaseMethodDeclarationSyntax current)
    {
        var statements = Statements(current).ToArray();
        var before = Statements(old).ToArray();
        var remaining = statements.GroupBy(statement => statement.Text, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var surviving = new List<string>(before.Length);
        var dropped = new List<(SyntaxNode Node, string Text)>();
        foreach (var statement in before)
        {
            if (remaining.TryGetValue(statement.Text, out var count) && count > 0)
            {
                remaining[statement.Text] = count - 1;
                surviving.Add(statement.Text);
            }
            else
            {
                dropped.Add(statement);
            }
        }

        // The surviving statements of the merge base, in their order, with others added between them. Reordered registrations
        // can register something else for a type that two of them register, so they leave every registration changed.
        var matched = new List<string>(surviving.Count);
        var next = 0;
        foreach (var (node, text) in statements)
        {
            if (next < surviving.Count && surviving[next] == text)
            {
                next++;
                matched.Add(key + "#" + node.SpanStart.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        if (next != surviving.Count)
        {
            if (dropped.Count > 0)
            {
                Touched.Dropped.Add(key);
            }

            return new(StringComparer.Ordinal);
        }

        if (dropped.Count == 0)
        {
            return new(matched, StringComparer.Ordinal);
        }

        // Dropping one of two identical statements (a duplicate) can change which registration wins for its type.
        var survivingSet = new HashSet<string>(surviving, StringComparer.Ordinal);
        var droppedTypes = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, NameSyntax>? aliases = null;
        foreach (var (node, text) in dropped)
        {
            if (survivingSet.Contains(text) || RegistrationTypes(node) is not { Count: > 0 } types)
            {
                Touched.Dropped.Add(key);
                return new(StringComparer.Ordinal);
            }

            droppedTypes.UnionWith(types);
        }

        if (!Touched.DroppedTypes.TryGetValue(key, out var allDropped))
        {
            Touched.DroppedTypes.Add(key, allDropped = new(StringComparer.Ordinal));
        }

        allDropped.UnionWith(droppedTypes);
        return new(matched, StringComparer.Ordinal);

        // A call that an expression body makes is the same as that of a statement, which only adds a semicolon.
        static IEnumerable<(SyntaxNode Node, string Text)> Statements(BaseMethodDeclarationSyntax method) =>
            (method.ExpressionBody is { } arrow ? [arrow.Expression] : method.Body?.Statements ?? (IEnumerable<SyntaxNode>)[])
            .Select(statement => statement is ExpressionStatementSyntax { Expression: var expression } ? expression : statement)
            .Select(statement => (statement, string.Join(" ", statement.DescendantTokens().Select(token => token.Text))));

        // Extracts the registered/dispatched type names from a registration call (*.Register*(...)) or a
        // type-dispatch branch (if (type == typeof(T)) return ...;). Returns null for any other statement.
        HashSet<string>? RegistrationTypes(SyntaxNode node)
        {
            var types = new HashSet<string>(StringComparer.Ordinal);
            if (node is IfStatementSyntax { Else: null, Condition: BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression } condition } branch &&
                (branch.Statement is BlockSyntax { Statements: [var only] } ? only : branch.Statement) is ReturnStatementSyntax { Expression: not null })
            {
                // Only a branch that compares a System.Type parameter runs nothing before its type matches. Another condition, such
                // as MarkAndGetType() == typeof(Gadget), ran for every caller.
                var (typeOf, other) = condition.Left is TypeOfExpressionSyntax left
                    ? (left, condition.Right)
                    : (condition.Right as TypeOfExpressionSyntax, condition.Left);
                if (typeOf != null && IsTypeParameter(other))
                {
                    CollectTypeNames(Unalias(typeOf.Type), types);
                    return types.Count > 0 ? types : null;
                }

                return null;
            }

            if (node is InvocationExpressionSyntax call)
            {
                var invokedName = call.Expression switch
                {
                    MemberAccessExpressionSyntax access => access.Name,
                    SimpleNameSyntax simple => simple,
                    _ => null
                };
                if (invokedName == null || !invokedName.Identifier.ValueText.StartsWith("Register", StringComparison.Ordinal))
                {
                    return null;
                }

                // The merge base has no semantic model, so only a call whose receiver is a name and whose arguments only hand code
                // over, such as lambdas, method groups, types and constants, ran nothing when the initializer ran. A computed
                // receiver or argument, such as Announce() or new Config(), ran for every test, so its removal is an ordinary drop.
                if (call.Expression is MemberAccessExpressionSyntax { Expression: var receiver } && !IsName(receiver) ||
                    !call.ArgumentList.Arguments.All(argument => argument.RefKindKeyword.IsKind(SyntaxKind.None) && HandsOver(argument.Expression)))
                {
                    return null;
                }

                if (invokedName is GenericNameSyntax generic)
                {
                    foreach (var arg in generic.TypeArgumentList.Arguments)
                    {
                        CollectTypeNames(Unalias(arg), types);
                    }
                }

                foreach (var typeOf in call.ArgumentList.DescendantNodes().OfType<TypeOfExpressionSyntax>())
                {
                    CollectTypeNames(Unalias(typeOf.Type), types);
                }

                return types.Count > 0 ? types : null;
            }

            return null;
        }

        static bool IsName(ExpressionSyntax expression) => expression switch
        {
            IdentifierNameSyntax or GenericNameSyntax or PredefinedTypeSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax or ThisExpressionSyntax => true,
            MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access => IsName(access.Expression),
            _ => false
        };

        static bool HandsOver(ExpressionSyntax expression) => expression switch
        {
            ParenthesizedExpressionSyntax inner => HandsOver(inner.Expression),
            AnonymousFunctionExpressionSyntax or TypeOfExpressionSyntax or LiteralExpressionSyntax or DefaultExpressionSyntax => true,
            MemberAccessExpressionSyntax { Expression: TypeOfExpressionSyntax, Name.Identifier.ValueText: "Name" or "FullName" or "AssemblyQualifiedName" } => true,
            InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } => true,
            ImplicitArrayCreationExpressionSyntax { Initializer: var initializer } => initializer.Expressions.All(HandsOver),
            ArrayCreationExpressionSyntax { Type.RankSpecifiers: var ranks, Initializer: var initializer } =>
                ranks.SelectMany(rank => rank.Sizes).All(size => size is OmittedArraySizeExpressionSyntax or LiteralExpressionSyntax) &&
                initializer?.Expressions.All(HandsOver) != false,
            // A method group, which the registration keeps for later.
            _ => IsName(expression)
        };

        bool IsTypeParameter(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax paren)
            {
                expression = paren.Expression;
            }

            return expression is IdentifierNameSyntax { Identifier.ValueText: var name } &&
                   old.ParameterList.Parameters.Any(parameter => parameter.Identifier.ValueText == name &&
                       parameter.Type?.ToString().Replace("global::", "", StringComparison.Ordinal) is "Type" or "System.Type" or "Type?" or "System.Type?");
        }

        // A name that a using alias of the merge base gives, such as Old in using Old = Lib.Widget;, stands for its target. The alias
        // is gone from the current sources, so only the merge base can tell what type it named.
        TypeSyntax Unalias(TypeSyntax type)
        {
            aliases ??= Aliases(old);
            if (aliases.Count == 0)
            {
                return type;
            }

            // The leftmost name of each qualified name, including those in type arguments: Old, Old.Inner, Box<Old>.
            var replaced = type.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                .Where(name => !(name.Parent is QualifiedNameSyntax qualified && qualified.Right == name))
                .Where(name => aliases.ContainsKey(name.Identifier.ValueText))
                .ToArray();
            return replaced.Length == 0
                ? type
                : type.ReplaceNodes(replaced, (name, _) => aliases[name.Identifier.ValueText].WithTriviaFrom(name));
        }

        // The using aliases in scope of a declaration; an inner namespace's alias hides an outer one.
        static Dictionary<string, NameSyntax> Aliases(SyntaxNode declaration)
        {
            var result = new Dictionary<string, NameSyntax>(StringComparer.Ordinal);
            foreach (var scope in declaration.Ancestors())
            {
                var usings = scope switch
                {
                    BaseNamespaceDeclarationSyntax ns => ns.Usings,
                    CompilationUnitSyntax unit => unit.Usings,
                    _ => default
                };
                foreach (var directive in usings)
                {
                    if (directive.Alias?.Name.Identifier.ValueText is { } alias && directive.NamespaceOrType is NameSyntax target)
                    {
                        result.TryAdd(alias, target);
                    }
                }
            }

            return result;
        }

        static void CollectTypeNames(TypeSyntax type, HashSet<string> result)
        {
            switch (type)
            {
                case ArrayTypeSyntax array:
                    CollectTypeNames(array.ElementType, result);
                    break;
                case NullableTypeSyntax nullable:
                    CollectTypeNames(nullable.ElementType, result);
                    break;
                default:
                    var normalized = NormalizeType(type);
                    if (normalized.Length > 0)
                    {
                        result.Add(normalized);
                    }

                    // For closed generic library wrappers like ILogger<Widget> or List<Guid>, also collect inner type arguments
                    // so a repository type inside a library generic matches Reachability's OwnTypes extraction. Each argument
                    // collects its own nested arguments, so only the outermost argument lists are visited here.
                    foreach (var arg in type.DescendantNodes(node => node == type || node is not TypeArgumentListSyntax)
                                 .OfType<TypeArgumentListSyntax>().SelectMany(list => list.Arguments))
                    {
                        CollectTypeNames(arg, result);
                    }

                    break;
            }
        }

        static string NormalizeType(TypeSyntax type) =>
            string.Concat(type.DescendantTokens().Select(token => token.Text)).Replace("global::", "", StringComparison.Ordinal);
    }

    /// <summary>
    /// Records the types whose constructors, static constructor, field and property initializers, parameters or bases the edit
    /// changed: what creating one, or first using its type, runs. That includes declarations that only one version has.
    /// </summary>
    internal void RecordInitialization(SyntaxNode old, SyntaxNode current)
    {
        var before = Initialization(old);
        var after = Initialization(current);
        foreach (var (key, text) in after)
        {
            // A declaration that only the new version has can be a part of a partial type that existed elsewhere, such as a
            // constructor that new Factory() binds to now. For a new type, the entry does no harm.
            if (before.TryGetValue(key, out var earlier) ? earlier != text : text.Length > 0)
            {
                Touched.Initialized.Add(key);
            }
        }

        // A declaration that only the old version has, such as a part of a partial type that lives on in another file, took its
        // constructors and initializers along.
        foreach (var (key, text) in before)
        {
            if (!after.ContainsKey(key) && text.Length > 0)
            {
                Touched.Initialized.Add(key);
            }
        }

        static Dictionary<string, string> Initialization(SyntaxNode root) => root.DescendantNodes().OfType<TypeDeclarationSyntax>()
            .GroupBy(TypeChanges.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => string.Join("\n", group.SelectMany(type =>
                // A constant runs no code, such as the bucket count of the factory that MessagePack generates (#8214).
                type.Members.Where(member => !member.Modifiers.Any(SyntaxKind.ConstKeyword) &&
                    member is ConstructorDeclarationSyntax or BaseFieldDeclarationSyntax or PropertyDeclarationSyntax { Initializer: not null })
                    .Cast<SyntaxNode>().Prepend(type.ParameterList).Prepend(type.BaseList).OfType<SyntaxNode>())
                .Select(node => string.Concat(node.DescendantTokens().Select(token => token.Text)))), StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="old"/> declares a method with attributes (or a partial method, whose attributes can live
    /// on another part) that has no matching overload in <paramref name="current"/>.
    /// Used to avoid building a merge-base compilation unless a removed generated method could be a <c>[ModuleInitializer]</c>.
    /// </summary>
    internal static bool HasRemovedAttributedMethod(SyntaxNode old, SyntaxNode current)
    {
        var currentMethods = current.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Parent is TypeDeclarationSyntax)
            .ToLookup(method => TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText, StringComparer.Ordinal);
        foreach (var method in old.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Parent is TypeDeclarationSyntax &&
                     (method.AttributeLists.Count > 0 || method.Modifiers.Any(SyntaxKind.PartialKeyword))))
        {
            var key = TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText;
            if (!currentMethods[key].Any(candidate => candidate.ParameterList.IsEquivalentTo(method.ParameterList) &&
                    (candidate.TypeParameterList?.Parameters.Count ?? 0) == (method.TypeParameterList?.Parameters.Count ?? 0)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Records the methods of a generated file whose new output dropped a statement of the old one, and the registrations that it
    /// kept. Give an empty root for a file that only the new output has.
    /// </summary>
    internal void RecordDropped(SyntaxNode old, SyntaxNode current, SemanticModel? oldModel = null, CancellationToken token = default)
    {
        var methods = current.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Parent is TypeDeclarationSyntax)
            .GroupBy(method => TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        // Overloads count under one key, and each keeps its own registrations, which sit at other positions of the file.
        var matched = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var paired = new HashSet<MethodDeclarationSyntax>();
        HashSet<string>? oldAliases = null;
        foreach (var method in old.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Parent is TypeDeclarationSyntax))
        {
            var key = TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText;
            // Compare an overload with the one that has the same parameters and type parameters. When that is not one declaration,
            // such as with two declarations in partial types, what one kept can be what the other added.
            var counterparts = methods.GetValueOrDefault(key)?.Where(candidate => candidate.ParameterList.IsEquivalentTo(method.ParameterList) &&
                (candidate.TypeParameterList?.Parameters.Count ?? 0) == (method.TypeParameterList?.Parameters.Count ?? 0)).ToArray() ?? [];
            if (counterparts.Length > 0)
            {
                if (!matched.TryGetValue(key, out var all))
                {
                    matched.Add(key, all = new(StringComparer.Ordinal));
                }

                if (counterparts.Length > 1 || !paired.Add(counterparts[0]))
                {
                    ambiguous.Add(key);
                }

                all.UnionWith(Matched(key, method, counterparts[0]));
            }
            else
            {
                // This key lost a declaration: if another overload or partial declaration shares it,
                // it can no longer narrow as registration-only.
                ambiguous.Add(key);
                Touched.Kept[key] = new(StringComparer.Ordinal);
                Touched.DroppedTypes.Remove(key);
                Touched.Dropped.Add(key);

                // Only a removed or renamed [ModuleInitializer] runs automatically at startup without being
                // called by its name or declaring type; removing a regular helper method (such as MessagePack's
                // ThrowNullValueForNonNullableMember when a type loses its last non-nullable property) cannot
                // drop registrations of unrelated initializers (#8206).
                // A method that C# calls without naming it (Deconstruct, GetEnumerator, GetAwaiter, Add, ...) leaves no name to find where
                // code now binds to another one, so like a [ModuleInitializer] it may have changed anything.
                if (IsModuleInitializer(method) || PatternMembers.Contains(method.Identifier.ValueText))
                {
                    Touched.MayHaveDropped = true;
                }

                _removedGenerated.Add((TypeChanges.Key(method.Parent!), method.Identifier.ValueText));
                if (method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true)
                {
                    var space = string.Join(".", method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse()
                        .Select(declaration => string.Concat(declaration.Name.DescendantTokens().Select(token => token.Text))));
                    _removedExtensions.Add((method.Identifier.ValueText, space, TypeChanges.Key(method.Parent!)));
                }
            }
        }

        foreach (var (key, kept) in matched)
        {
            if (ambiguous.Contains(key))
            {
                // Which declaration dropped a branch cannot be told apart, so keep the drop as a signal on the whole key.
                if (Touched.DroppedTypes.Remove(key))
                {
                    Touched.Dropped.Add(key);
                }

                Keep(key, new(StringComparer.Ordinal));
            }
            else
            {
                Keep(key, kept);
            }
        }

        RecordAdded(old, current);

        // Output whose using directives changed, such as an alias that names another factory now, can bind its statements to
        // other code while they read the same, and ResolveImports does not look at generated output.
        if (!Usings(old).SequenceEqual(Usings(current), StringComparer.Ordinal))
        {
            foreach (var key in methods.Keys)
            {
                Touched.Kept[key] = new(StringComparer.Ordinal);
                if (Touched.DroppedTypes.Remove(key))
                {
                    Touched.Dropped.Add(key);
                }
            }
        }

        bool IsModuleInitializer(MethodDeclarationSyntax method)
        {
            var isPartial = method.Modifiers.Any(SyntaxKind.PartialKeyword);
            if (method.AttributeLists.Count == 0 && !isPartial)
            {
                return false;
            }

            if (oldModel != null)
            {
                var symbol = oldModel.GetDeclaredSymbol(method, token);
                return symbol == null || symbol.GetAttributes().Any(attribute =>
                    attribute.AttributeClass is null or IErrorTypeSymbol ||
                    attribute.AttributeClass.ToDisplayString() == "System.Runtime.CompilerServices.ModuleInitializerAttribute");
            }

            if (method.AttributeLists.Count == 0)
            {
                return false;
            }

            oldAliases ??= old.DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Select(directive => directive.Alias?.Name.Identifier.ValueText)
                .OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var attribute in method.AttributeLists.SelectMany(list => list.Attributes))
            {
                var name = attribute.Name.DescendantTokens().LastOrDefault(t => t.IsKind(SyntaxKind.IdentifierToken)).ValueText;
                if (name is "ModuleInitializer" or "ModuleInitializerAttribute" ||
                    oldAliases.Contains(name) || oldAliases.Contains(name + "Attribute"))
                {
                    return true;
                }
            }

            return false;
        }

        static IEnumerable<string> Usings(SyntaxNode root) => root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<UsingDirectiveSyntax>().Select(directive => string.Join(" ", directive.DescendantTokens().Select(token => token.Text)));
    }

    // What the declarations of changed generated files changed, by path, until ResolveChanges reads it for the same project.
    private readonly Dictionary<string, TypeChanges?> _generatedChanges = new(StringComparer.Ordinal);

    /// <summary>
    /// Compares the declarations of a generated file with those of the merge base output. Unlike a source file, both trees come from a
    /// compilation, which parsed them with its preprocessor symbols, so a directive such as #if NET9_0_OR_GREATER cannot hide code.
    /// </summary>
    internal void CompareGenerated(string path, SyntaxTree? old, SyntaxTree current, CancellationToken token = default)
    {
        _generatedChanges[path] = old?.Options is CSharpParseOptions before && current.Options is CSharpParseOptions after &&
            before.LanguageVersion == after.LanguageVersion && before.PreprocessorSymbolNames.SequenceEqual(after.PreprocessorSymbolNames, StringComparer.Ordinal) &&
            Directives(old.GetCompilationUnitRoot(token)).SequenceEqual(Directives(current.GetCompilationUnitRoot(token)), StringComparer.Ordinal) &&
            TypeChanges.Compare(old.GetCompilationUnitRoot(token), current.GetCompilationUnitRoot(token)) is { } changes &&
            // A changed using directive, such as an alias for another type, binds unchanged code to other code.
            changes.AddedImports.Count + changes.RemovedImports.Count == 0
                ? changes
                : null;

        // A directive that the comparison of tokens does not see, such as #nullable disable, and the declaration it is in front of: its
        // text or its place can change what the declarations mean, such as the nullability that reflection reports.
        static IEnumerable<string> Directives(CompilationUnitSyntax root) => root.DescendantTrivia().Where(trivia => trivia.IsDirective)
            .Select(trivia => string.Join(" ", trivia.GetStructure()!.DescendantTokens().Select(token => token.Text)) + " @ " +
                string.Join("/", trivia.Token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Reverse().Select(Declaration) ?? []) + " " + trivia.Token.Text +
                // Which of the tokens of the innermost declaration it stands in front of, such as one of the two string of (string, string).
                " #" + Position(trivia.Token).ToString(System.Globalization.CultureInfo.InvariantCulture));

        static int Position(SyntaxToken token) => token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault() is { } member
            ? member.DescendantTokens().TakeWhile(candidate => candidate != token).Count()
            : 0;

        // A declaration by its header: everything but its code and the declarations inside it, which tells apart overloads, operator checked +,
        // explicit implementations such as I1.this[int] and I2.this[int], and C from C<T>.
        static string Declaration(MemberDeclarationSyntax member) => member.Kind() + ":" + string.Join(" ", member.DescendantTokens(node => node == member ||
            node is not (BlockSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax or AccessorListSyntax or MemberDeclarationSyntax)).Select(token => token.Text));
    }

    /// <summary>
    /// The types and the members that a changed generated file changed, or null when only the whole file can count as changed.
    /// Removes what <see cref="CompareGenerated"/> recorded for it: another project can generate a file at the same path.
    /// </summary>
    internal (HashSet<string> Types, HashSet<string> Members)? TakeGeneratedChanges(string path)
    {
        if (!_generatedChanges.Remove(path, out var changes) || changes == null)
        {
            return null;
        }

        var types = changes.Types.Concat(changes.NestedTypes).ToHashSet(StringComparer.Ordinal);
        var members = changes.Bodies.Select(pair => TypeChanges.Key(pair.After.Parent!) + "::" + pair.After.Identifier.ValueText)
            .Concat(changes.ChangedMembers).ToHashSet(StringComparer.Ordinal);
        if (changes.TopLevelStatements != null)
        {
            members.Add(TopLevelEntryPoint);
        }
        Touched.MembersChanged.UnionWith(changes.MembersChanged);
        Touched.InterfaceMembersAdded.UnionWith(changes.InterfaceMembersAdded);
        RecordDeclarations(changes);
        return (types, members);
    }

    private void RecordDeclarations(TypeChanges changes)
    {
        // A method that chooses by type counts branch by branch, and the edit can also have dropped a branch.
        Touched.Dropped.UnionWith(changes.Redeclared.SelectMany(pair => pair.Value.Select(type => type + "::" + pair.Key)));
        Touched.MayLoseMvcTypes |= changes.ChangesHeaders;
        foreach (var (method, types) in changes.Redeclared)
        {
            RecordRedeclared(method, types);
        }
    }

    private void RecordRedeclared(string method, IEnumerable<string> types)
    {
        if (!Touched.Redeclared.TryGetValue(method, out var all))
        {
            Touched.Redeclared.Add(method, all = new(StringComparer.Ordinal));
        }

        all.UnionWith(types);
    }

    // What an edit of a method body does to the types that the compiler writes for the method.
    private void RecordWrittenTypes(string key, MethodDeclarationSyntax old, MethodDeclarationSyntax current)
    {
        if (TypeChanges.WritesTypes(old, current) is { } writes)
        {
            Touched.KeepsTypes[key] = writes || Touched.KeepsTypes.GetValueOrDefault(key);
        }
        else
        {
            Touched.AddsOrRemoves = true;
        }
    }

    /// <summary>
    /// A method that only the new version has, such as in a file that the edit added, registers nothing that the merge base did.
    /// Another declaration with its key, as in another project, keeps nothing either: their registrations share keys.
    /// </summary>
    private void RecordAdded(SyntaxNode old, SyntaxNode current)
    {
        var before = old.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Parent is TypeDeclarationSyntax)
            .ToLookup(method => TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText, StringComparer.Ordinal);
        var bases = old.DescendantNodes().OfType<TypeDeclarationSyntax>().ToLookup(TypeChanges.Key, BaseList, StringComparer.Ordinal);
        foreach (var method in current.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Parent is TypeDeclarationSyntax))
        {
            var key = TypeChanges.Key(method.Parent!) + "::" + method.Identifier.ValueText;
            // Or one whose type, or a type around it, has another base list now: a name such as Create can bind to an inherited
            // member of another type while the statements read the same.
            if (!before[key].Any(earlier => earlier.ParameterList.IsEquivalentTo(method.ParameterList)) ||
                method.Ancestors().OfType<TypeDeclarationSyntax>().Any(type => !bases[TypeChanges.Key(type)].Contains(BaseList(type), StringComparer.Ordinal)))
            {
                Touched.Kept[key] = new(StringComparer.Ordinal);
                if (Touched.DroppedTypes.Remove(key))
                {
                    Touched.Dropped.Add(key);
                }
            }
        }

        static string BaseList(TypeDeclarationSyntax type) => type.BaseList is { } list ? string.Join(" ", list.DescendantTokens().Select(token => token.Text)) : "";
    }

    // #region only names a part of the file for an editor.
    private static SyntaxTrivia? UnsupportedDirective(SyntaxNode node) => node.ContainsDirectives
        ? node.DescendantTrivia().Where(trivia => trivia.IsDirective && !trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) &&
            !trivia.IsKind(SyntaxKind.NullableDirectiveTrivia) && !trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) &&
            !trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia)).Cast<SyntaxTrivia?>().FirstOrDefault()
        : null;

    private static bool UnsupportedDirectives(SyntaxNode node) => UnsupportedDirective(node) != null;

    private static IEnumerable<string> NullableDirectives(SyntaxNode node) => node.DescendantTrivia()
        .Where(trivia => trivia.IsKind(SyntaxKind.NullableDirectiveTrivia)).Select(trivia => trivia.ToString().Trim());

    // Roslyn ignores the closing quotes of an interpolated raw string, but their indentation is cut from every line of its text.
    private static bool AreEquivalent(SyntaxNode old, SyntaxNode current) => SyntaxFactory.AreEquivalent(old, current) &&
        RawStringEnds(old).SequenceEqual(RawStringEnds(current));

    private static IEnumerable<string> RawStringEnds(SyntaxNode node) => node.DescendantTokens()
        .Where(token => token.IsKind(SyntaxKind.InterpolatedRawStringEndToken)).Select(token => token.Text.TrimStart('\r', '\n'));

    /// <summary>
    /// Records edited, added and removed methods between two versions of a file. A missing version
    /// is an added or deleted file. Returns false when the difference reaches outside those members.
    /// </summary>
    internal bool Compare(string? before, string? after, bool canCompareTypes = false)
    {
        var oldRoot = CSharpSyntaxTree.ParseText(before ?? "").GetRoot();
        var root = CSharpSyntaxTree.ParseText(after ?? "").GetRoot();
        if (root.ContainsDiagnostics || oldRoot.ContainsDiagnostics || UnsupportedDirectives(root) || UnsupportedDirectives(oldRoot))
        {
            return false;
        }

        // Only comments and whitespace changed. Code that #if leaves out is trivia too, so this comes after the directives.
        // #nullable changes the nullability that metadata and reflection report.
        if (before != null && after != null && AreEquivalent(oldRoot, root) && NullableDirectives(oldRoot).SequenceEqual(NullableDirectives(root)))
        {
            _file.OnlyTrivia = true;
            return true;
        }

        if (root.DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.TypeParameterList != null) ||
            oldRoot.DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.TypeParameterList != null))
        {
            return false;
        }

        if ((before == null || after == null) && !OnlyTypes(before == null ? root : oldRoot))
        {
            return false;
        }

        var oldTypes = Index<TypeDeclarationSyntax>(oldRoot, TypeIdentity);
        var types = Index<TypeDeclarationSyntax>(root, TypeIdentity);
        var oldMethods = Index<MethodDeclarationSyntax>(oldRoot, MethodIdentity);
        var methods = Index<MethodDeclarationSyntax>(root, MethodIdentity);
        if (oldTypes == null || types == null || oldMethods == null || methods == null)
        {
            return false;
        }

        // Only the outermost added or removed type is cut, so its members go with it.
        var removedTypes = oldTypes.Where(t => !types.ContainsKey(t.Key) && !Within(t.Value, types)).Select(t => t.Value).ToArray();
        var addedTypes = types.Where(t => !oldTypes.ContainsKey(t.Key) && !Within(t.Value, oldTypes)).Select(t => t.Value).ToArray();
        var removed = oldMethods.Where(m => !methods.ContainsKey(m.Key)).Select(m => m.Value).ToArray();
        var added = methods.Where(m => !oldMethods.ContainsKey(m.Key)).Select(m => m.Value).ToArray();
        // Static imports and extension lookup can rebind unchanged calls to another type.
        // The import may live in another file, and the current graph has lost the old edge.
        if (removed.Any(m => m.Modifiers.Any(SyntaxKind.StaticKeyword) || m.Parent is ExtensionBlockDeclarationSyntax))
        {
            return false;
        }

        // Reflection on a type also finds the types nested in it. Only the type comparison records those.
        if (canCompareTypes && removedTypes.Concat(addedTypes).Any(t => t.Parent is TypeDeclarationSyntax))
        {
            return false;
        }

        // Adding or removing a type can redirect calls. Only strip declarations whose
        // explicit members are all accounted for by the method index.
        if (removedTypes.Any(t => !MethodOnlyType(t)) || addedTypes.Any(t => !MethodOnlyType(t)) ||
            removed.Any(m => !RemovableMethod(m)))
        {
            return false;
        }

        var matched = methods.Where(m => oldMethods.ContainsKey(m.Key)).ToArray();
        var oldShape = Strip(oldRoot, removedTypes, removed, matched.Select(m => oldMethods[m.Key]));
        var shape = Strip(root, addedTypes, added, matched.Select(m => m.Value));
        // An added or deleted file holds nothing but the types already cut.
        if (before != null && after != null && !AreEquivalent(oldShape, shape))
        {
            return false;
        }

        foreach (var (identity, method) in matched)
        {
            if (!AreEquivalent(oldMethods[identity], method))
            {
                Record(method);
                RecordRemoved(oldMethods[identity], [method]);
                RecordDropped(Containers(method) + "::" + method.Identifier.ValueText, oldMethods[identity], method);
                RecordWrittenTypes(Containers(method) + "::" + method.Identifier.ValueText, oldMethods[identity], method);
            }
        }

        Touched.AddsOrRemoves |= addedTypes.Length + removedTypes.Length + added.Length + removed.Length > 0;
        Touched.MayLoseMvcTypes |= removedTypes.Length > 0;
        _mayRebind = null;
        foreach (var type in addedTypes.Concat(removedTypes))
        {
            _changedNames.Add(type.Identifier.ValueText);
            _file.Names.Add(type.Identifier.ValueText);
            _file.Unscoped.Add(type.Identifier.ValueText);
        }

        foreach (var method in removed)
        {
            _removedNames.Add(method.Identifier.ValueText);
            RecordRedeclared(method.Identifier.ValueText, [TypeChanges.Key(method.Parent!)]);
            Record(method);
            RecordRemoved(method, []);
        }

        foreach (var method in added)
        {
            Record(method);
        }

        return true;

        void Record(MethodDeclarationSyntax method)
        {
            var key = Containers(method) + "::" + method.Identifier.ValueText;
            Changed.Add(key);
            _file.Changed.Add(key);
        }

        // An added or deleted file may only declare types: no assembly attributes, global usings or top-level code.
        static bool OnlyTypes(SyntaxNode node) => node is CompilationUnitSyntax unit && unit.AttributeLists.Count == 0 &&
            unit.Usings.All(u => u.GlobalKeyword.RawKind == 0) &&
            unit.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                .OfType<MemberDeclarationSyntax>().All(m => m is BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax);

        static bool Within(SyntaxNode node, Dictionary<string, TypeDeclarationSyntax> other) =>
            node.Ancestors().OfType<TypeDeclarationSyntax>().Any(parent => !other.ContainsKey(TypeIdentity(parent)));

        static SyntaxNode Strip(SyntaxNode root, IEnumerable<SyntaxNode> types, IEnumerable<SyntaxNode> members,
            IEnumerable<MethodDeclarationSyntax> bodies)
        {
            var cut = types.Concat(members.Where(m => !types.Any(t => t.Contains(m)))).ToHashSet();
            var keep = bodies.Where(b => !cut.Any(c => c.Contains(b))).ToHashSet();
            var trimmed = root.ReplaceNodes(keep, static (_, method) =>
                method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(default));
            // Find the cut nodes again by position in the trimmed tree: bodies only shrink inside kept methods.
            var cutKinds = cut.Select(c => (c.Kind(), Identity(c))).ToHashSet();
            var targets = trimmed.DescendantNodes().Where(n => n is TypeDeclarationSyntax or MethodDeclarationSyntax &&
                cutKinds.Contains((n.Kind(), Identity(n)))).ToArray();
            return targets.Length == 0 ? trimmed : trimmed.RemoveNodes(targets, SyntaxRemoveOptions.KeepNoTrivia)!;
        }

        static string Identity(SyntaxNode node) => node switch
        {
            MethodDeclarationSyntax method => MethodIdentity(method),
            TypeDeclarationSyntax type => TypeIdentity(type),
            _ => ""
        };
    }

    private static Dictionary<string, T>? Index<T>(SyntaxNode root, Func<T, string> identity) where T : SyntaxNode
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var node in root.DescendantNodes().OfType<T>())
        {
            if (!result.TryAdd(identity(node), node))
            {
                return null;
            }
        }

        return result;
    }

    private static string Containers(SyntaxNode node) => string.Join(".", node.Ancestors().Reverse().Select(n => n switch
    {
        BaseNamespaceDeclarationSyntax ns => string.Concat(ns.Name.DescendantTokens().Select(t => t.ValueText)),
        TypeDeclarationSyntax type => type.Identifier.ValueText,
        _ => null
    }).Where(n => n != null));

    private static string TypeIdentity(TypeDeclarationSyntax type) => Containers(type) + "/" + type.Keyword.ValueText + " " + type.Identifier.ValueText;

    private static string MethodIdentity(MethodDeclarationSyntax method) => Containers(method) + "::" + method.Identifier.ValueText +
        "`" + (method.TypeParameterList?.Parameters.Count ?? 0) + "(" + string.Join(",", method.ParameterList.Parameters.Select(p =>
            p.Modifiers.ToString() + " " + p.Type?.ToString())) + ")" + (method.ExplicitInterfaceSpecifier?.ToString() ?? "");

    private static bool HasAttribute(MemberDeclarationSyntax member, string name) => member.AttributeLists.SelectMany(l => l.Attributes)
        .Any(a => (a.Name is QualifiedNameSyntax q ? q.Right.Identifier.ValueText : a.Name is AliasQualifiedNameSyntax alias
            ? alias.Name.Identifier.ValueText : a.Name.ToString()) is var simple && (simple == name || simple == name + "Attribute"));

    private static bool MethodOnlyType(TypeDeclarationSyntax type) =>
        type is ClassDeclarationSyntax { ParameterList: null, BaseList: null } &&
        !type.Modifiers.Any(SyntaxKind.PartialKeyword) &&
        type.Members.All(member => member is MethodDeclarationSyntax);

    // Keep project selection for removals that can affect implicit calls or dispatch.
    private static bool RemovableMethod(MethodDeclarationSyntax method)
    {
        if (method.ExplicitInterfaceSpecifier != null || method.Modifiers.Any(m => m.ValueText is "override" or "virtual" or "abstract" or "extern" or "partial"))
        {
            return false;
        }

        // Removing even a test method can expose an inherited overload. Another partial
        // declaration may supply the base list outside the changed file.
        if (method.Parent is TypeDeclarationSyntax type &&
            (type.BaseList != null || type.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            return false;
        }

        return HasAttribute(method, "Test") ||
            method.AttributeLists.Count == 0 && !PatternMembers.Contains(method.Identifier.ValueText);
    }

    // Entries hold, per assembly, the keys of members that run without an explicit call in the
    // indexed source: hooks, constructors of types the framework creates, dispatch targets,
    // members named by attributes ("name:"), and every member of types attributes name ("type:").
    // "unbound:" marks members with a call bound only at run time, such as a dynamic call.
    internal sealed record CallIndex(Dictionary<string, HashSet<string>> Calls, HashSet<string> Uncertain,
        Dictionary<string, HashSet<string>> Entries, HashSet<string> Static, HashSet<string> ExtensionNames,
        HashSet<string> ReferencedNames);

    internal CallIndex Snapshot() => new(_calls, _uncertain, _entries, _static, _extensionNames, _referencedNames);

    internal void Merge(CallIndex index)
    {
        foreach (var (key, targets) in index.Calls)
        {
            Calls(key).UnionWith(targets);
        }

        foreach (var (assembly, entries) in index.Entries)
        {
            Entries(assembly).UnionWith(entries);
        }

        _uncertain.UnionWith(index.Uncertain);
        _static.UnionWith(index.Static);
        _staticNames = null;
        _usersOfStaticState = null;
        _extensionNames.UnionWith(index.ExtensionNames);
        _referencedNames.UnionWith(index.ReferencedNames);
        _mayRebind = null;
        _callers = null;
        _unbound.Clear();
    }

    private HashSet<string> Calls(string key)
    {
        if (!_calls.TryGetValue(key, out var calls))
        {
            _calls.Add(key, calls = []);
        }

        return calls;
    }

    private HashSet<string> Entries(string assembly)
    {
        if (!_entries.TryGetValue(assembly, out var entries))
        {
            _entries.Add(assembly, entries = new(StringComparer.Ordinal));
        }

        return entries;
    }

    private static bool InTUnit(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString() == "TUnit.Core";

    private static bool Is(INamedTypeSymbol? attribute, params string[] names)
    {
        for (var current = attribute; current != null; current = current.BaseType)
        {
            if (InTUnit(current) && names.Contains(current.Name))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool Test(INamedTypeSymbol? attribute) => Is(attribute, "TestAttribute");

    internal static bool Hook(INamedTypeSymbol? attribute) =>
        Is(attribute, "BeforeAttribute", "AfterAttribute", "BeforeEveryAttribute", "AfterEveryAttribute");

    internal static bool DataSource(INamedTypeSymbol? attribute) =>
        Is(attribute, "ClassConstructorAttribute", "ClassDataSourceAttribute", "MethodDataSourceAttribute") ||
        attribute?.AllInterfaces.Any(i => i.ContainingNamespace.ToDisplayString().StartsWith("TUnit.Core", StringComparison.Ordinal) &&
            (i.Name is "IDataSourceAttribute" or "IClassConstructor" || i.Name.EndsWith("EventReceiver", StringComparison.Ordinal))) == true;

    // The generated registrar calls external framework code in every suite. Treating it as an
    // unresolved user hook would disable semantic selection for every application change.
    private static bool IsGeneratedRegistrar(ISymbol member) =>
        member is IMethodSymbol { Name: "Initialize", ContainingType: { Name: "TUnitInfrastructure", IsFileLocal: true } type } &&
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
            a.ConstructorArguments is [{ Value: "TUnit" }, _]);

    internal void Index(SemanticModel model, CancellationToken token = default)
    {
        _mayRebind = null;
        var root = model.SyntaxTree.GetRoot(token);
        // Resolve aliases, inherited attributes and custom data sources with the
        // same compilation as the tests. Generated syntax trees participate too.
        var entries = Entries(model.Compilation.AssemblyName!);
        foreach (var node in root.DescendantNodes())
        {
            // Include aliases, signatures and patterns outside executable expressions.
            // A matching name is sufficient to keep the project, even if it binds elsewhere now.
            if (node is SimpleNameSyntax name)
            {
                _referencedNames.Add(name.Identifier.ValueText);
            }

            if (node is not AttributeSyntax attribute)
            {
                continue;
            }

            var type = model.GetTypeInfo(attribute, token).Type as INamedTypeSymbol;
            if (type != null)
            {
                // Attribute syntax can omit the Attribute suffix.
                _referencedNames.Add(type.Name);
            }

            var bearer = attribute.Parent?.Parent is { } declaration ? model.GetDeclaredSymbol(declaration, token) : null;
            if (bearer is { ContainingType: not null })
            {
                if (type?.ToDisplayString() == "System.Runtime.CompilerServices.ModuleInitializerAttribute" && !IsGeneratedRegistrar(bearer))
                {
                    // Keep these separate from test hooks so only startup code propagates to consumers.
                    Entries("module:" + model.Compilation.AssemblyName).Add(Key(bearer));
                    entries.Add(Key(bearer));
                }
                else if (Hook(type) || DataSource(type) && bearer is IPropertySymbol)
                {
                    entries.Add(Key(bearer));
                    if (Hook(type))
                    {
                        Entries("hook:" + model.Compilation.AssemblyName).Add(Key(bearer));
                    }
                }
            }

            // The framework creates attributes declared in source and calls their members.
            if (type is { } source && source.Locations.Any(l => l.IsInSource))
            {
                entries.Add("type:" + source.OriginalDefinition.ToDisplayString(KeyFormat));
            }

            foreach (var argument in type?.TypeArguments ?? [])
            {
                entries.Add("type:" + argument.OriginalDefinition.ToDisplayString(KeyFormat));
            }

            foreach (var expression in attribute.ArgumentList?.Arguments.Select(a => a.Expression) ?? [])
            {
                switch (expression)
                {
                    case LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal:
                        entries.Add("name:" + literal.Token.ValueText);
                        break;
                    case TypeOfExpressionSyntax typeOf when model.GetTypeInfo(typeOf.Type, token).Type is { } named:
                        entries.Add("type:" + named.OriginalDefinition.ToDisplayString(KeyFormat));
                        break;
                    default:
                        // nameof(...), constants and other expressions name a member by value.
                        if (model.GetConstantValue(expression, token) is { HasValue: true, Value: string value })
                        {
                            entries.Add("name:" + value);
                        }

                        break;
                }
            }
        }

        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration, token) is not INamedTypeSymbol owner)
            {
                continue;
            }

            var prefix = owner.OriginalDefinition.ToDisplayString(KeyFormat) + "::";
            foreach (var constructor in owner.InstanceConstructors)
            {
                // Instantiating a type can run its static constructor, even when
                // the compiler supplies the instance constructor.
                Calls(Key(constructor)).Add(prefix + ".cctor");
                Calls(prefix + ".cctor");
                Calls(Key(constructor)).Add(prefix + ".initializers");
                Calls(prefix + ".initializers");
                // System.Attribute's constructor runs no user code.
                if (owner.BaseType is { SpecialType: not SpecialType.System_Object } parent && parent.ToDisplayString() != "System.Attribute")
                {
                    _uncertain.Add(Key(constructor));
                    // Constructor initializers are not expressions. Link every base constructor instead.
                    foreach (var baseConstructor in parent.InstanceConstructors.Where(c => c.Locations.Any(l => l.IsInSource)))
                    {
                        Calls(Key(constructor)).Add(Key(baseConstructor));
                    }
                }
            }

            foreach (var member in owner.GetMembers())
            {
                if (member is IMethodSymbol { MethodKind: MethodKind.Destructor } or { IsVirtual: true } or { IsAbstract: true } or { IsOverride: true } ||
                    member is IMethodSymbol { ExplicitInterfaceImplementations.Length: > 0 } or IPropertySymbol { ExplicitInterfaceImplementations.Length: > 0 } ||
                    owner.AllInterfaces.SelectMany(i => i.GetMembers(member.Name)).Any(candidate =>
                        SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(candidate), member)))
                {
                    entries.Add(Key(member));
                }

                // Access can trigger type initialization even when the field has no inline initializer.
                if (member is IFieldSymbol { IsStatic: true, IsConst: false, IsImplicitlyDeclared: false })
                {
                    Calls(Key(member)).Add(prefix + ".cctor");
                    Calls(prefix + ".cctor");
                }

                if (member is IFieldSymbol { IsStatic: true, IsConst: false, IsReadOnly: false, IsImplicitlyDeclared: false } or
                    IPropertySymbol { IsStatic: true, SetMethod: not null })
                {
                    _static.Add(Key(member));
                    _static.Add("type:" + owner.OriginalDefinition.ToDisplayString(KeyFormat));
                }
            }

            // The framework creates test classes. Their constructors, initializers and those of
            // their source base classes run for each test.
            if (owner.GetMembers().OfType<IMethodSymbol>().Any(m => m.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString() == "TUnit.Core.TestAttribute")))
            {
                for (var type = owner; type != null && type.Locations.Any(l => l.IsInSource); type = type.BaseType)
                {
                    var name = type.OriginalDefinition.ToDisplayString(KeyFormat) + "::";
                    entries.Add(name + ".ctor");
                    entries.Add(name + ".cctor");
                    entries.Add(name + ".initializers");
                }
            }
        }

        foreach (var member in root.DescendantNodes().Where(m => m is BaseMethodDeclarationSyntax
                     or BasePropertyDeclarationSyntax or AccessorDeclarationSyntax or PrimaryConstructorBaseTypeSyntax
                     or VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax, Initializer: not null }))
        {
            token.ThrowIfCancellationRequested();
            // Primary base arguments execute in the instance constructor but live in the type's base list.
            // All constructor overloads share one key.
            var declared = member is PrimaryConstructorBaseTypeSyntax { Parent.Parent: TypeDeclarationSyntax declaration }
                ? model.GetDeclaredSymbol(declaration, token)?.InstanceConstructors.FirstOrDefault()
                : model.GetDeclaredSymbol(member, token);
            if (declared is not { ContainingType: { } type } symbol)
            {
                continue;
            }

            var key = Key(symbol);
            var calls = Calls(key);
            var ownerKey = type.OriginalDefinition.ToDisplayString(KeyFormat) + "::";
            if (symbol is IFieldSymbol or IPropertySymbol && member is VariableDeclaratorSyntax or PropertyDeclarationSyntax { Initializer: not null })
            {
                Calls(ownerKey + (symbol.IsStatic ? ".cctor" : ".initializers")).Add(key);
            }

            if (symbol.IsStatic && symbol is not IMethodSymbol { MethodKind: MethodKind.StaticConstructor })
            {
                Calls(ownerKey + ".cctor");
                calls.Add(ownerKey + ".cctor");
            }

            if (symbol is IMethodSymbol method)
            {
                if (method.OverriddenMethod is { } parent)
                {
                    Calls(Key(parent)).Add(key);
                }

                foreach (var contract in type.AllInterfaces)
                {
                    foreach (var candidate in contract.GetMembers(method.Name))
                    {
                        if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(candidate), method))
                        {
                            Calls(Key(candidate)).Add(key);
                        }
                    }
                }
            }

            IndexBody(member, key, calls);
        }

        // Top-level statements compile to Program.<Main>$; index them like a static method body so
        // static-state detection, extension names and process-leaving checks cover them too (#8207).
        if (root is CompilationUnitSyntax topLevelUnit && topLevelUnit.Members.Any(SyntaxKind.GlobalStatement) &&
            model.GetDeclaredSymbol(topLevelUnit, token) is { ContainingType: { } programType } topLevelMain)
        {
            var key = Key(topLevelMain);
            var calls = Calls(key);
            var ownerKey = programType.OriginalDefinition.ToDisplayString(KeyFormat) + "::";
            Calls(ownerKey + ".cctor");
            calls.Add(ownerKey + ".cctor");
            foreach (var statement in topLevelUnit.Members.OfType<GlobalStatementSyntax>())
            {
                token.ThrowIfCancellationRequested();
                IndexBody(statement, key, calls);
            }
        }

        void IndexBody(SyntaxNode body, string key, HashSet<string> calls)
        {
            // Disposal, enumeration and awaiters can invoke user code without
            // a corresponding explicit invocation in the syntax tree.
            if (body.DescendantNodes().Any(n => n is UsingStatementSyntax or CommonForEachStatementSyntax
                or AwaitExpressionSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }))
            {
                _uncertain.Add(key);
            }

            foreach (var node in body.DescendantNodes(n => n is not AttributeListSyntax))
            {
                // List patterns read the size and may index or slice without an explicit access.
                if (node is ListPatternSyntax && model.GetOperation(node, token) is IListPatternOperation list)
                {
                    Track(list.LengthSymbol, false);
                    Track(list.IndexerSymbol, false);
                }
                else if (node is SlicePatternSyntax && model.GetOperation(node, token) is ISlicePatternOperation slice)
                {
                    Track(slice.SliceSymbol, false);
                }

                // Collection spreads can read the source size before enumerating it.
                // Look up both names on the receiver so inherited properties participate.
                if (node is SpreadElementSyntax spread && model.GetTypeInfo(spread.Expression, token).Type is { } receiver)
                {
                    TrackSize("Length");
                    TrackSize("Count");

                    void TrackSize(string name)
                    {
                        foreach (var candidate in model.LookupSymbols(spread.SpanStart, receiver, name))
                        {
                            if (candidate is IPropertySymbol { IsStatic: false, Type.SpecialType: SpecialType.System_Int32 })
                            {
                                Track(candidate, false);
                            }
                        }
                    }
                }

                if (node is CommonForEachStatementSyntax loop)
                {
                    var info = model.GetForEachStatementInfo(loop);
                    Track(info.CurrentConversion.MethodSymbol, false);
                    Track(info.ElementConversion.MethodSymbol, false);
                    if (loop is ForEachVariableStatementSyntax deconstruction)
                    {
                        TrackDeconstruction(model.GetDeconstructionInfo(deconstruction));
                    }
                }

                if (node is not ExpressionSyntax expression)
                {
                    continue;
                }

                // GetSymbolInfo returns the source expression's symbol, omitting
                // user-defined conversions inserted by the compiler.
                var conversion = model.GetConversion(expression, token);
                if (conversion.IsInterpolatedStringHandler)
                {
                    // The compiler constructs the target handler. All constructor overloads share one key.
                    var handler = model.GetTypeInfo(expression, token).ConvertedType as INamedTypeSymbol;
                    Track(handler?.InstanceConstructors.FirstOrDefault(), true);
                }
                else if (conversion.MethodSymbol is { } methodSymbol)
                {
                    if (methodSymbol.Locations.Any(l => l.IsInSource))
                    {
                        calls.Add(Key(methodSymbol));
                    }
                    else
                    {
                        _uncertain.Add(key);
                    }
                }

                if (expression is AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } assignment)
                {
                    TrackDeconstruction(model.GetDeconstructionInfo(assignment));
                }

                // A collection expression can invoke a constructor or builder even when empty.
                // Arrays and spans have no construction method. A type parameter can bind at runtime.
                if (expression is CollectionExpressionSyntax &&
                    model.GetOperation(expression, token) is ICollectionExpressionOperation collection)
                {
                    Track(collection.ConstructMethod, collection.Type is ITypeParameterSymbol);
                }

                // Each collection element implicitly calls Add, including multi-argument elements.
                if (expression.Parent is InitializerExpressionSyntax initializer &&
                    initializer.IsKind(SyntaxKind.CollectionInitializerExpression))
                {
                    Track(model.GetCollectionInitializerSymbolInfo(expression, token).Symbol, true);
                }

                var requiresBinding = expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or
                    ElementAccessExpressionSyntax or ElementBindingExpressionSyntax;
                if (!requiresBinding && expression is not (SimpleNameSyntax or BinaryExpressionSyntax or
                    PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax))
                {
                    continue;
                }

                // Index and Range can lower to a size read plus an integer indexer or Slice call.
                var elementOperation = expression is ElementAccessExpressionSyntax or ElementBindingExpressionSyntax
                    ? model.GetOperation(expression, token)
                    : null;
                if (elementOperation is IImplicitIndexerReferenceOperation access)
                {
                    Track(access.LengthSymbol, true);
                    Track(access.IndexerSymbol, true);
                    continue;
                }

                var target = model.GetSymbolInfo(expression, token).Symbol;
                // A method group can be stored and invoked later, so its target can run without an explicit call.
                if (expression is SimpleNameSyntax identifier && target is IMethodSymbol { MethodKind: MethodKind.Ordinary } group &&
                    !IsInvoked(identifier) && group.Locations.Any(l => l.IsInSource))
                {
                    entries.Add(Key(group.ReducedFrom ?? group));
                }

                // nameof(...) calls nothing, and array and string element access binds no symbol and calls
                // nothing, so a missing symbol for either is not a run-time call. An escaped identifier can
                // name a member or value, and a dynamic or unresolved access can still bind at run time, so
                // only the operator and the array operation qualify.
                if (requiresBinding && target == null &&
                    (elementOperation is IArrayElementReferenceOperation ||
                     model.GetOperation(expression, token) is INameOfOperation))
                {
                    requiresBinding = false;
                }

                Track(target, requiresBinding);
            }

            void TrackDeconstruction(DeconstructionInfo info)
            {
                // Leaf conversions run after Deconstruct without a separate source expression.
                Track(info.Method, false);
                Track(info.Conversion?.MethodSymbol, false);

                foreach (var nested in info.Nested)
                {
                    TrackDeconstruction(nested);
                }
            }

            void Track(ISymbol? referenced, bool requiresBinding)
            {
                if (referenced is IMethodSymbol { ReducedFrom: { } extension })
                {
                    referenced = extension;
                }

                if (referenced is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
                {
                    _referencedNames.Add(constructor.ContainingType.Name);
                }

                if (referenced is IMethodSymbol { IsExtensionMethod: true } or IMethodSymbol { ContainingType.IsExtension: true })
                {
                    _extensionNames.Add(referenced.Name);
                }

                if (referenced is IFieldSymbol { IsConst: false } field && field.Locations.Any(l => l.IsInSource))
                {
                    calls.Add(Key(field));
                }
                else if (referenced is IMethodSymbol or IPropertySymbol)
                {
                    if (referenced.IsAbstract || referenced.IsVirtual || referenced.IsOverride ||
                        referenced.ContainingType?.TypeKind == TypeKind.Interface ||
                        referenced is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke or MethodKind.LocalFunction })
                    {
                        _uncertain.Add(key);
                    }

                    if (referenced.Locations.Any(l => l.IsInSource))
                    {
                        calls.Add(Key(referenced));
                    }
                    else if (referenced is not IMethodSymbol { MethodKind: MethodKind.BuiltinOperator })
                    {
                        // External methods can invoke callbacks or dispatch through a container.
                        _uncertain.Add(key);
                        if (LeavesProcess(referenced))
                        {
                            Entries("process:" + model.Compilation.AssemblyName).Add(key);
                        }
                    }
                }
                else if (requiresBinding)
                {
                    // Dynamic and unresolved calls can bind to any member at run time.
                    _uncertain.Add(key);
                    entries.Add("unbound:" + key);
                }
            }
        }

        static bool IsInvoked(SimpleNameSyntax identifier) => identifier.Parent switch
        {
            InvocationExpressionSyntax invocation => invocation.Expression == identifier,
            MemberAccessExpressionSyntax access when access.Name == identifier => access.Parent is InvocationExpressionSyntax call && call.Expression == access,
            MemberBindingExpressionSyntax binding => binding.Parent is InvocationExpressionSyntax,
            _ => false
        };
    }

    // A recording cannot see application code that runs in another process.
    private static bool LeavesProcess(ISymbol symbol) => symbol.ContainingType is { } type &&
        (type.ToDisplayString() is "System.Diagnostics.Process" or "System.Diagnostics.ProcessStartInfo" ||
            type.ContainingNamespace.ToDisplayString() is var space && (space.StartsWith("Aspire.", StringComparison.Ordinal) ||
                space.StartsWith("DotNet.Testcontainers", StringComparison.Ordinal) || space.StartsWith("Testcontainers", StringComparison.Ordinal)));

    internal bool MayLeaveProcess(ProjectInfo project) => project.Assemblies.Any(assembly => _entries.ContainsKey("process:" + assembly));

    // Syntax ValueText and reflection manifest names omit C# keyword escapes.
    internal static readonly SymbolDisplayFormat KeyFormat = SymbolDisplayFormat.CSharpErrorMessageFormat
        .RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    internal static string Key(ISymbol symbol) => symbol.ContainingType.OriginalDefinition.ToDisplayString(KeyFormat) + "::" + MemberName(symbol.Name);

    private static string TypeOf(string key) => key[..Math.Max(0, key.IndexOf("::", StringComparison.Ordinal))];

    private static string MemberOf(string key) => key[(TypeOf(key).Length + 2)..];

    /// <summary>
    /// Whether a changed, added or removed member may run through code that nothing in the
    /// indexed source calls explicitly: hooks, constructors of types the framework creates,
    /// virtual or interface dispatch, stored method groups, data sources, members attributes
    /// name, or methods the compiler calls through a pattern. Also true when a change touches
    /// static mutable state, which other tests can observe. Entries come from the project's
    /// own assemblies, where these callbacks are declared.
    /// </summary>
    /// <param name="confined">
    /// True when every change is in the project's own C# files. Otherwise application code changed:
    /// a framework or library can call it without a visible call, so every entry that might reach a
    /// change through an unresolved call also counts.
    /// </param>
    /// <param name="projects">All projects, to find the module initializers of dependencies.</param>
    /// <param name="recordedHooks">
    /// Whether a complete recording shows that no hook shared by several tests ran the change. Then an unresolved call
    /// in a hook does not count. The recording credits hooks that run per test to their own test.
    /// </param>
    internal bool SetupMayReachChange(ProjectInfo project, bool confined = true,
        IReadOnlyDictionary<string, ProjectInfo>? projects = null, bool recordedHooks = false)
    {
        if (!Precise)
        {
            return true;
        }

        var entries = new HashSet<string>(StringComparer.Ordinal);
        var indexed = false;
        foreach (var assembly in project.Assemblies)
        {
            if (_entries.TryGetValue(assembly, out var found))
            {
                entries.UnionWith(found);
                indexed = true;
            }
        }

        if (!indexed)
        {
            return true;
        }

        // Even a call that cannot be followed has nothing to reach. An added or removed type leaves Changed empty but still counts.
        if (Changed.Count == 0 && _analyzerFiles.Count == 0 && _files.All(pair => pair.Key.Length == 0 || pair.Value.OnlyTrivia))
        {
            return false;
        }

        if (projects != null && !confined)
        {
            // Loading any dependency may run its module initializer before the first explicit call.
            var visited = new HashSet<string>(Repository.PathsComparer) { project.Path };
            var pendingReferences = new Stack<string>(project.References);
            while (pendingReferences.TryPop(out var path))
            {
                if (!visited.Add(path) || !projects.TryGetValue(path, out var dependency))
                {
                    continue;
                }

                foreach (var assembly in dependency.Assemblies)
                {
                    if (_entries.TryGetValue("module:" + assembly, out var startup))
                    {
                        entries.UnionWith(startup);
                    }
                }

                foreach (var reference in dependency.References)
                {
                    pendingReferences.Push(reference);
                }
            }
        }

        if (Changed.Any(key => Entry(key) || _static.Contains("type:" + TypeOf(key))) ||
            Changed.Any(key => _calls.TryGetValue(key, out var calls) && calls.Overlaps(_static)))
        {
            return true;
        }

        if (_callers == null)
        {
            _callers = [];
            foreach (var (caller, targets) in _calls)
            {
                foreach (var target in targets)
                {
                    if (!_callers.TryGetValue(target, out var list))
                    {
                        _callers.Add(target, list = []);
                    }

                    list.Add(caller);
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(Changed);
        while (pending.TryPop(out var current))
        {
            // TUnit's generated sources call every test and the hooks and data sources that
            // attributes declare. Those members are entries already, so the walk stops there.
            if (!seen.Add(current) || current.StartsWith("TUnit.Generated.", StringComparison.Ordinal))
            {
                continue;
            }

            if (Entry(current))
            {
                return true;
            }

            foreach (var caller in _callers.GetValueOrDefault(current) ?? [])
            {
                pending.Push(caller);
            }
        }

        return !confined && EntryMayReachChange();

        bool EntryMayReachChange()
        {
            // Members that may reach a change: callers of changed members, of uncertain members and
            // of unindexed callees such as plain fields, matching the unknowns of ReachesChange.
            var tainted = new HashSet<string>(Changed.Concat(_uncertain), StringComparer.Ordinal);
            foreach (var targets in _calls.Values)
            {
                tainted.UnionWith(targets.Where(t => !_calls.ContainsKey(t)));
            }

            var queue = new Queue<string>(tainted);
            while (queue.TryDequeue(out var current))
            {
                foreach (var caller in _callers!.GetValueOrDefault(current) ?? [])
                {
                    if (tainted.Add(caller))
                    {
                        queue.Enqueue(caller);
                    }
                }
            }

            // An entry missing from the index is unknown too.
            var hooks = recordedHooks ? project.Assemblies.SelectMany(a => _entries.GetValueOrDefault("hook:" + a) ?? []).ToHashSet(StringComparer.Ordinal) : [];
            return _calls.Keys.Any(key => !key.StartsWith("TUnit.Generated.", StringComparison.Ordinal) &&
                    tainted.Contains(key) && Declared(key) && !hooks.Contains(key)) ||
                entries.Any(e => !e.StartsWith("type:", StringComparison.Ordinal) && !e.StartsWith("name:", StringComparison.Ordinal) &&
                    !e.StartsWith("unbound:", StringComparison.Ordinal) && !_calls.ContainsKey(e));
        }

        // An entry the project declares: hooks, constructors, dispatch targets and members attributes name.
        bool Declared(string key)
        {
            var name = key[(TypeOf(key).Length + 2)..];
            return entries.Contains(key) || entries.Contains("type:" + TypeOf(key)) || entries.Contains("name:" + name);
        }

        bool Entry(string key)
        {
            var name = key[(TypeOf(key).Length + 2)..];
            return entries.Contains(key) || entries.Contains("type:" + TypeOf(key)) || entries.Contains("name:" + name) ||
                PatternMembers.Contains(name);
        }
    }

    /// <summary>
    /// Whether a test's explicit calls reach a changed member, or a call in the project's own code
    /// that binds only at run time. Use only when <see cref="SetupMayReachChange"/> is false: then
    /// nothing else in the project can reach a change, and other assemblies cannot name its members
    /// except by reflection or dynamic binding.
    /// </summary>
    internal bool CallsReachChange(string method, ProjectInfo project)
    {
        // An unindexed test is unknown. Missing callees are plain fields, which make no calls.
        if (!_calls.ContainsKey(method))
        {
            return true;
        }

        if (!_unbound.TryGetValue(project.Path, out var unbound))
        {
            _unbound[project.Path] = unbound = project.Assemblies.SelectMany(a => _entries.GetValueOrDefault(a) ?? [])
                .Where(e => e.StartsWith("unbound:", StringComparison.Ordinal)).Select(e => e[8..]).ToHashSet(StringComparer.Ordinal);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(method);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current))
            {
                continue;
            }

            if (Changed.Contains(current) || unbound.Contains(current))
            {
                return true;
            }

            foreach (var call in _calls.GetValueOrDefault(current) ?? [])
            {
                pending.Push(call);
            }
        }

        return false;
    }

    // Explicit interface implementations include the interface in metadata.
    // Match the simple identifier used by Compare, preserving .ctor and .cctor.
    internal static string MemberName(string name)
    {
        var separator = name.LastIndexOf('.');
        return separator > 0 ? name[(separator + 1)..] : name;
    }

    public bool? ReachesChange(string method) => ReachesChange(method, out _);

    /// <param name="method">The test's call key.</param>
    /// <param name="unresolved">The first member found whose calls cannot all be followed.</param>
    internal bool? ReachesChange(string method, out string? unresolved)
    {
        unresolved = null;
        if (_calls.Count == 0)
        {
            return null;
        }

        // Nothing to reach: the edit only moved lines that no call passes on.
        if (Changed.Count == 0 && !_typeLevel)
        {
            return false;
        }

        var seen = new HashSet<string>();
        var pending = new Stack<string>();
        pending.Push(method);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current))
            {
                continue;
            }

            if (Changed.Contains(current))
            {
                return true;
            }

            if (!_calls.TryGetValue(current, out var calls) ||
                (calls.Count == 0 && current == method) || _uncertain.Contains(current))
            {
                unresolved ??= current;
            }

            if (calls != null)
            {
                foreach (var call in calls)
                {
                    pending.Push(call);
                }
            }
        }

        return unresolved != null ? null : false;
    }
}
