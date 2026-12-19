using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Portable path/reference normalization, per-file declaration surface extraction for symbol-level
/// invalidation (#8201), and cached MSBuild design-time workspace specs for fast warm runs (#8196, #8202).
/// </summary>
internal static class WorkspaceCache
{
    internal const int IndexSchemaVersion = 14;
    internal const int SnapshotSchemaVersion = 2;

    private static readonly ConcurrentDictionary<(string Path, long Ticks, long Length), string> ReferenceStampCache = new();
    private static readonly ConcurrentDictionary<string, Assembly> LoadedAnalyzers = new(Repository.PathsComparer);

    /// <summary>
    /// Converts a file path into a checkout-independent key: repository-relative with forward slashes for files
    /// under <paramref name="root"/>, or normalized forward-slash paths for generated trees.
    /// </summary>
    internal static string NormalizePath(string path, string root)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "";
        }

        if (!Path.IsPathRooted(path))
        {
            return path.Replace('\\', '/');
        }

        if (!WorkspaceAnalysis.IsExternalProject(root, path))
        {
            return Path.GetRelativePath(root, path).Replace('\\', '/');
        }

        return path.Replace('\\', '/');
    }

    internal static string ResolvePath(string normalized, string root) =>
        Path.IsPathRooted(normalized) ? normalized : Path.GetFullPath(normalized, root);

    /// <summary>
    /// Normalizes a Roslyn source-generated syntax tree path to its workspace-independent
    /// <c>&lt;GeneratorAssembly&gt;/&lt;GeneratorType&gt;/&lt;HintName&gt;</c> form so generated trees match
    /// identically between MSBuildWorkspace (which may prefix <c>obj/&lt;Config&gt;/&lt;TFM&gt;/</c>) and AdhocWorkspace.
    /// </summary>
    internal static string NormalizeGeneratedPath(string path, string? hintName, string root)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "";
        }

        var normalized = path.Replace('\\', '/');
        if (!string.IsNullOrEmpty(hintName))
        {
            var normHint = hintName.Replace('\\', '/').TrimStart('/');
            var suffix = "/" + normHint;
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
            {
                var prefix = normalized[..^suffix.Length].Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (prefix.Length >= 2)
                {
                    return $"{prefix[^2]}/{prefix[^1]}/{normHint}";
                }
            }
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3)
        {
            return $"{parts[^3]}/{parts[^2]}/{parts[^1]}";
        }

        return NormalizePath(path, root);
    }

    /// <summary>
    /// Computes a checkout-independent, timestamp-independent stamp for an assembly or analyzer file.
    /// Uses the PE module's MVID + filename so identical NuGet/SDK assemblies on different CI runners hash identically (#8200).
    /// </summary>
    internal static string PortableAssemblyStamp(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return Path.GetFileName(filePath) + "\0missing";
            }

            var cacheKey = (info.FullName, info.LastWriteTimeUtc.Ticks, info.Length);
            return ReferenceStampCache.GetOrAdd(cacheKey, static key =>
            {
                var fileName = Path.GetFileName(key.Path);
                try
                {
                    using var stream = new FileStream(key.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var pe = new PEReader(stream);
                    if (pe.HasMetadata)
                    {
                        var reader = pe.GetMetadataReader();
                        var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
                        return $"{fileName}\0{mvid:N}";
                    }
                }
                catch (Exception error) when (error is IOException or BadImageFormatException or InvalidOperationException or UnauthorizedAccessException)
                {
                    // Fall back to content hash below.
                }

                try
                {
                    using var stream = new FileStream(key.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return $"{fileName}\0{Convert.ToHexString(SHA256.HashData(stream))}";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    return $"{fileName}\0{key.Ticks}\0{key.Length}";
                }
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Path.GetFileName(filePath) + "\0err";
        }
    }

    /// <summary>Fast raw content SHA-256 of a file on disk.</summary>
    internal static string RawFileSha256(string fullPath)
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// The SHA-256 of a file's bytes, or <c>null</c> when the file is gone or no longer holds <paramref name="indexed"/>, the text
    /// that was parsed from it. Hashing and comparing the same bytes keeps a later edit from pairing a new hash with an old index.
    /// </summary>
    internal static string? RawFileSha256IfMatches(string fullPath, SourceText indexed)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var onDisk = SourceText.From(bytes, bytes.Length, indexed.Encoding ?? System.Text.Encoding.UTF8);
        return onDisk.ContentEquals(indexed) ? Convert.ToHexString(SHA256.HashData(bytes)) : null;
    }

    /// <summary>
    /// Portable stable cache filename for one project compilation (path-relative, checkout-independent).
    /// </summary>
    internal static string ProjectSymbolFile(string cacheDir, string normalizedProjectPath, string assemblyName,
        string? targetFramework, string configuration, string? runtime)
    {
        var key = CacheFile.Digest(string.Join("\0",
            IndexSchemaVersion,
            normalizedProjectPath,
            assemblyName,
            targetFramework ?? "",
            configuration,
            runtime ?? ""))[..32];
        return Path.Combine(cacheDir, $"symbols-{key}.bin");
    }

    /// <summary>
    /// Per-file declaration surface summary used for symbol-level invalidation across dependent projects (#8201).
    /// </summary>
    internal sealed record FileSurface(
        string SurfaceHash,
        bool ProjectWide,
        Dictionary<string, string> Declarations,
        Dictionary<string, string> SimpleNames,
        Dictionary<string, string> TypeHeaders,
        HashSet<string> UnscopedDeclarations,
        // Interfaces declared in the file, by type key, with the simple names in their base lists. A member added to or removed
        // from an interface changes what its implementers implement without changing any name that they reference but its own.
        Dictionary<string, string[]>? InterfaceBases = null,
        // Constants and enum values, by declaration key, with the simple names in their initializers. A constant that another
        // constant initializes keeps its tokens when the other's value changes, but callers inline the new value.
        Dictionary<string, string[]>? ConstantInputs = null,
        // Classes declared in the file, by type key, with the simple names in their base lists, and their instance methods,
        // properties and events. Adding, removing or redeclaring one can change which member a derived class uses to implement
        // an interface or override, without changing any name that the derived class references but the class's own.
        Dictionary<string, string[]>? ClassBases = null,
        HashSet<string>? InstanceMembers = null,
        // Using aliases declared in the file, local or global, by alias name, with the simple name of the type they name. A base
        // list or initializer can name a changed type through an alias.
        Dictionary<string, string[]>? Aliases = null,
        // Public or explicitly implemented static methods, properties and events of classes, by declaration key, and the simple
        // names of static abstract or virtual interface members declared in the file. A static member fills a static abstract
        // interface slot for derived classes too, but only a member whose name an interface declares can.
        HashSet<string>? StaticMembers = null,
        HashSet<string>? StaticSlots = null,
        // Global using aliases declared in the file that name ResourceManager. They apply to every file of the project, so a
        // manager declared through one in another file is still recognized when that file is extracted alone from a warm cache.
        HashSet<string>? GlobalManagerAliases = null,
        // Partial types declared in the file, by type key, that declare a ResourceManager field or property. Another part of such a
        // type, in any file, can retarget the manager with a target-typed construction that never spells ResourceManager.
        HashSet<string>? ManagerHolders = null)
    {
        /// <summary>
        /// Whether the file's dependency maps were recorded. A surface without them cannot say which of its declarations change
        /// with a changed name that they do not spell, so a non-empty diff rebinds the whole project.
        /// </summary>
        internal bool HasDependencyMaps => ConstantInputs != null && InterfaceBases != null && ClassBases != null && Aliases != null && StaticSlots != null;
    }

    internal sealed record SurfaceDiff(bool ProjectWide, HashSet<string> ChangedNames, HashSet<string> ChangedBaseTypes)
    {
        internal static readonly SurfaceDiff Empty = new(false, new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        internal static readonly SurfaceDiff Full = new(true, new(StringComparer.Ordinal), new(StringComparer.Ordinal));

        internal bool HasChanges => ProjectWide || ChangedNames.Count > 0 || ChangedBaseTypes.Count > 0;
    }

    private const string ResourceManagerName = "ResourceManager";

    /// <summary>
    /// The global using aliases that name ResourceManager anywhere in a project's trees. Every file's surface is extracted with
    /// them, so a manager declared through an alias from another file is recognized, cold or warm.
    /// </summary>
    internal static HashSet<string> ProjectManagerAliases(IEnumerable<SyntaxTree> trees, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in trees)
        {
            if (tree.GetRoot(token) is CompilationUnitSyntax unit)
            {
                foreach (var directive in unit.Usings)
                {
                    if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && directive.Alias is { } alias && directive.NamespaceOrType is { } target &&
                        TypeChanges.BaseName(target).Split('`')[0] == ResourceManagerName)
                    {
                        names.Add(alias.Name.Identifier.ValueText);
                    }
                }
            }
        }

        return names;
    }

    /// <summary>
    /// The global using aliases that name ResourceManager, as recorded by a project's file surfaces.
    /// </summary>
    internal static HashSet<string> ProjectManagerAliases(IEnumerable<FileSurface> surfaces) =>
        surfaces.SelectMany(surface => surface.GlobalManagerAliases ?? []).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The partial types, by type key, of which some part anywhere in a project's trees declares a ResourceManager field or
    /// property. Only another part of such a type can retarget a manager without spelling ResourceManager.
    /// </summary>
    internal static HashSet<string> ProjectManagerHolders(IEnumerable<SyntaxTree> trees, IReadOnlySet<string> projectManagerAliases, CancellationToken token)
    {
        var holders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in trees)
        {
            var root = tree.GetRoot(token);
            var managerNames = new HashSet<string>(projectManagerAliases, StringComparer.Ordinal) { ResourceManagerName };
            foreach (var directive in root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>())
            {
                if (directive.Alias is { } alias && directive.NamespaceOrType is { } target && TypeChanges.BaseName(target).Split('`')[0] == ResourceManagerName)
                {
                    managerNames.Add(alias.Name.Identifier.ValueText);
                }
            }

            foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl.Modifiers.Any(SyntaxKind.PartialKeyword) && DeclaresManager(typeDecl, managerNames))
                {
                    holders.Add(TypeChanges.Key(typeDecl));
                }
            }
        }

        return holders;
    }

    /// <summary>
    /// The partial types that declare a ResourceManager field or property, as recorded by a project's file surfaces.
    /// </summary>
    internal static HashSet<string> ProjectManagerHolders(IEnumerable<FileSurface> surfaces) =>
        surfaces.SelectMany(surface => surface.ManagerHolders ?? []).ToHashSet(StringComparer.Ordinal);

    private static bool DeclaresManager(TypeDeclarationSyntax typeDecl, IReadOnlySet<string> managerNames) =>
        typeDecl.Members.Any(member => member switch
        {
            BaseFieldDeclarationSyntax field => managerNames.Contains(TypeChanges.BaseName(field.Declaration.Type)),
            PropertyDeclarationSyntax property => managerNames.Contains(TypeChanges.BaseName(property.Type)),
            _ => false
        });

    /// <summary>
    /// Extracts the surface of a file that the compilation holds as one or more trees. Several trees for one path are compared
    /// as a whole (any change rebinds the project), but their dependency maps are kept so that an unchanged file still expands
    /// a scoped diff.
    /// </summary>
    internal static FileSurface ExtractSurface(IReadOnlyList<SyntaxTree> trees, string surfaceHash, CancellationToken token,
        IReadOnlySet<string>? projectManagerAliases = null, IReadOnlySet<string>? projectManagerHolders = null)
    {
        if (trees.Count == 1)
        {
            return ExtractSurface(trees[0], surfaceHash, token, projectManagerAliases, projectManagerHolders);
        }

        var parts = trees.Select(tree => ExtractSurface(tree, surfaceHash, token, projectManagerAliases, projectManagerHolders)).ToArray();
        // Expand names a dependent declaration by its simple name.
        var simpleNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, name) in parts.SelectMany(p => p.SimpleNames))
        {
            simpleNames.TryAdd(key, name);
        }

        // Each part folds its managers' digests into its own hash; keep them, so a body change to a manager is not skipped as unchanged.
        var combinedHash = surfaceHash + string.Concat(parts.Select(p => p.SurfaceHash[surfaceHash.Length..]));
        return new FileSurface(combinedHash, true, [], simpleNames, [], [],
            Merge(parts.Select(p => p.InterfaceBases!)), Merge(parts.Select(p => p.ConstantInputs!)), Merge(parts.Select(p => p.ClassBases!)),
            [], Merge(parts.Select(p => p.Aliases!)), [], parts.SelectMany(p => p.StaticSlots ?? []).ToHashSet(StringComparer.Ordinal),
            parts.SelectMany(p => p.GlobalManagerAliases ?? []).ToHashSet(StringComparer.Ordinal),
            parts.SelectMany(p => p.ManagerHolders ?? []).ToHashSet(StringComparer.Ordinal));

        static Dictionary<string, string[]> Merge(IEnumerable<Dictionary<string, string[]>> maps)
        {
            var merged = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var (key, values) in maps.SelectMany(map => map))
            {
                merged[key] = merged.TryGetValue(key, out var known) ? [.. known.Concat(values).Distinct(StringComparer.Ordinal)] : values;
            }

            return merged;
        }
    }

    /// <summary>
    /// Extracts the syntax-only declaration surface of a file (no SemanticModel required).
    /// </summary>
    internal static FileSurface ExtractSurface(SyntaxTree tree, string surfaceHash, CancellationToken token,
        IReadOnlySet<string>? projectManagerAliases = null, IReadOnlySet<string>? projectManagerHolders = null)
    {
        var root = tree.GetRoot(token);
        var declarations = new Dictionary<string, string>(StringComparer.Ordinal);
        var simpleNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var typeHeaders = new Dictionary<string, string>(StringComparer.Ordinal);
        var unscoped = new HashSet<string>(StringComparer.Ordinal);
        var interfaceBases = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var constantInputs = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var classBases = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var instanceMembers = new HashSet<string>(StringComparer.Ordinal);
        var staticMembers = new HashSet<string>(StringComparer.Ordinal);
        var staticSlots = new HashSet<string>(StringComparer.Ordinal);
        var managerDigests = new StringBuilder();
        var managerHolders = new HashSet<string>(StringComparer.Ordinal);

        var projectWide = root.ContainsDiagnostics;
        if (!projectWide && root.ContainsDirectives)
        {
            foreach (var trivia in root.DescendantTrivia())
            {
                // A nullable context changes annotations and warnings, never what a name binds to.
                if (trivia.IsDirective &&
                    !trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) &&
                    !trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia) &&
                    !trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) &&
                    !trivia.IsKind(SyntaxKind.NullableDirectiveTrivia))
                {
                    projectWide = true;
                    break;
                }
            }
        }

        if (!projectWide && root is CompilationUnitSyntax unit)
        {
            if (unit.Externs.Count > 0 ||
                unit.Usings.Any(u => u.GlobalKeyword.RawKind != 0) ||
                unit.Members.Any(SyntaxKind.GlobalStatement) ||
                unit.AttributeLists.Any(list => !IsVersionAttributeList(list)))
            {
                projectWide = true;
            }
        }

        // A project-wide file still records its dependency maps: when it is unchanged, a scoped diff from elsewhere can still
        // reach declarations in it whose own tokens do not spell the changed name. The maps describe the tree that was bound.
        var aliases = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var globalManagerAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directive in root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                     .OfType<UsingDirectiveSyntax>())
        {
            if (directive.Alias is { } alias && directive.NamespaceOrType is { } target &&
                TypeChanges.BaseName(target).Split('`')[0] is { Length: > 0 } targetName)
            {
                var name = alias.Name.Identifier.ValueText;
                aliases[name] = aliases.TryGetValue(name, out var known) ? [.. known.Append(targetName).Distinct(StringComparer.Ordinal)] : [targetName];
                if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && targetName == ResourceManagerName)
                {
                    globalManagerAliases.Add(name);
                }
            }
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var importsByScope = new Dictionary<SyntaxNode, string>();
        foreach (var node in root.DescendantNodes().Where(TypeChanges.IsType))
        {
            // A using alias or import can change what a declaration's unchanged tokens name, so it is part of every surface in its scope.
            var imports = Imports(node.Parent!, importsByScope);
            var typeKey = TypeChanges.Key(node);
            var typeSimpleName = node is DelegateDeclarationSyntax d ? d.Identifier.ValueText : ((BaseTypeDeclarationSyntax)node).Identifier.ValueText;
            var headerText = node switch
            {
                TypeDeclarationSyntax t => Tokens(t.WithMembers(default)),
                EnumDeclarationSyntax e => Tokens(e.WithMembers(default)),
                _ => Tokens(node)
            };
            var typeDeclKey = UniqueKey("T:" + typeKey, counts);
            typeHeaders[typeDeclKey] = CacheFile.Digest(imports + headerText)[..16];
            simpleNames[typeDeclKey] = typeSimpleName;
            if (node is InterfaceDeclarationSyntax contract)
            {
                interfaceBases[typeDeclKey] = contract.BaseList?.Types
                    .Select(parent => TypeChanges.BaseName(parent.Type).Split('`')[0])
                    .Where(name => name.Length > 0).ToArray() ?? [];
                foreach (var slot in contract.Members)
                {
                    if (slot.Modifiers.Any(SyntaxKind.StaticKeyword) &&
                        (slot.Modifiers.Any(SyntaxKind.AbstractKeyword) || slot.Modifiers.Any(SyntaxKind.VirtualKeyword)))
                    {
                        foreach (var slotName in SlotNames(slot))
                        {
                            staticSlots.Add(slotName);
                        }
                    }
                }
            }

            var isClass = node is ClassDeclarationSyntax || node is RecordDeclarationSyntax declaredRecord && !declaredRecord.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword);
            if (isClass)
            {
                classBases[typeDeclKey] = ((TypeDeclarationSyntax)node).BaseList?.Types
                    .Select(parent => TypeChanges.BaseName(parent.Type).Split('`')[0])
                    .Where(name => name.Length > 0).ToArray() ?? [];
            }

            if (node is DelegateDeclarationSyntax)
            {
                declarations[typeDeclKey] = CacheFile.Digest(imports + Tokens(node))[..16];
                continue;
            }

            if (node is EnumDeclarationSyntax enumDecl)
            {
                string? predecessor = null;
                foreach (var enumMember in enumDecl.Members)
                {
                    var key = UniqueKey($"M:{typeKey}::{enumMember.Identifier.ValueText}", counts);
                    var text = Tokens(enumMember);
                    if (enumMember.EqualsValue == null)
                    {
                        // An implicit value is its predecessor's plus one: it changes with the predecessor's value, and with which
                        // member precedes it, when a member is inserted, removed or moved before it. An initializer starts a new chain.
                        text += predecessor == null ? "\0first" : "\0after " + predecessor;
                        if (predecessor != null)
                        {
                            constantInputs[key] = [predecessor];
                        }
                    }
                    else
                    {
                        AddConstantInputs(key, enumMember.EqualsValue, constantInputs);
                    }

                    declarations[key] = CacheFile.Digest(imports + text)[..16];
                    simpleNames[key] = enumMember.Identifier.ValueText;
                    predecessor = enumMember.Identifier.ValueText;
                }

                continue;
            }

            if (node is TypeDeclarationSyntax typeDecl)
            {
                foreach (var member in typeDecl.Members)
                {
                    if (TypeChanges.IsType(member))
                    {
                        continue;
                    }

                    // A static class can neither be a base type nor implement an interface, so its static members fill no slot.
                    AddMemberSurface(typeKey, imports, member, declarations, simpleNames, unscoped, counts, constantInputs,
                        isClass ? instanceMembers : null, isClass && !typeDecl.Modifiers.Any(SyntaxKind.StaticKeyword) ? staticMembers : null);
                }

                if (AddResourceManagerSurface(typeDecl, typeKey, typeSimpleName, imports, aliases, projectManagerAliases, projectManagerHolders, managerHolders, declarations, simpleNames, counts, constantInputs) is { } managerDigest)
                {
                    managerDigests.Append(managerDigest);
                }
            }
        }

        // The surface hash covers declarations without bodies, but a manager's resource base comes from bodies too. Fold the manager
        // digests in, so a retargeted construction in a constructor or method is not skipped as an unchanged surface.
        if (managerDigests.Length > 0)
        {
            surfaceHash += "|R" + CacheFile.Digest(managerDigests.ToString())[..16];
        }

        return new FileSurface(surfaceHash, projectWide, declarations, simpleNames, typeHeaders, unscoped, interfaceBases, constantInputs,
            classBases, instanceMembers, aliases, staticMembers, staticSlots, globalManagerAliases, managerHolders);

        // A reader in another file records the resource base name that a ResourceManager field or property of this type holds, which
        // comes from constructions and assignments anywhere in the type (Reachability.ResolveResourceManagerBaseName), not from the
        // member's declaration tokens. Such a member's surface therefore includes the whole type, so retargeting its manager rebinds
        // the readers that name it. A partial type's other parts can assign it too, and readers usually qualify it with the type's
        // name, so a partial part that spells ResourceManager also changes the type's name. Types without managers stay narrow.
        static string? AddResourceManagerSurface(TypeDeclarationSyntax typeDecl, string typeKey, string typeSimpleName, string imports,
            Dictionary<string, string[]> aliases, IReadOnlySet<string>? projectManagerAliases, IReadOnlySet<string>? projectManagerHolders,
            HashSet<string> managerHolders, Dictionary<string, string> declarations,
            Dictionary<string, string> simpleNames, Dictionary<string, int> counts, Dictionary<string, string[]> constantInputs)
        {
            const string manager = ResourceManagerName;
            var managerNames = new HashSet<string>(StringComparer.Ordinal) { manager };
            // A global alias declared in another file of the project names ResourceManager here without this file spelling it.
            managerNames.UnionWith(projectManagerAliases ?? (IEnumerable<string>)[]);
            foreach (var (alias, targets) in aliases)
            {
                if (targets.Contains(manager, StringComparer.Ordinal))
                {
                    managerNames.Add(alias);
                }
            }

            var isPartial = typeDecl.Modifiers.Any(SyntaxKind.PartialKeyword);
            if (isPartial && DeclaresManager(typeDecl, managerNames))
            {
                managerHolders.Add(typeKey);
            }

            // Another part of a partial type can declare the manager while this part assigns it a target-typed construction, such as
            // Manager = new("Lib.One", ...) in a static constructor, without spelling ResourceManager here. Such a part is treated as
            // one that may retarget a manager, but only when some part of the type declares one: an assignment such as
            // _client = new(...) in a type without managers keeps its body edits narrow.
            var mayAssignManager = isPartial && projectManagerHolders != null && projectManagerHolders.Contains(typeKey) &&
                                   typeDecl.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                                       .Any(assignment => assignment.Right is ImplicitObjectCreationExpressionSyntax);
            if (!mayAssignManager && !typeDecl.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && managerNames.Contains(t.ValueText)))
            {
                return null;
            }

            var digest = CacheFile.Digest(imports + Tokens(typeDecl))[..16];
            var memberNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in typeDecl.Members)
            {
                switch (member)
                {
                    case BaseFieldDeclarationSyntax field when managerNames.Contains(TypeChanges.BaseName(field.Declaration.Type)):
                        memberNames.UnionWith(field.Declaration.Variables.Select(v => v.Identifier.ValueText));
                        break;
                    case PropertyDeclarationSyntax property when managerNames.Contains(TypeChanges.BaseName(property.Type)):
                        memberNames.Add(property.Identifier.ValueText);
                        break;
                }
            }

            // The names a construction or assignment of a manager reads, such as a constant holding the base name in another file. A
            // change to one changes the resource base without changing this type's tokens, so Expand marks the managers changed too.
            var inputs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in typeDecl.DescendantNodes())
            {
                var source = node switch
                {
                    ObjectCreationExpressionSyntax creation when managerNames.Contains(TypeChanges.BaseName(creation.Type)) => creation.ArgumentList,
                    ImplicitObjectCreationExpressionSyntax implicitCreation => implicitCreation.ArgumentList,
                    AssignmentExpressionSyntax assignment when assignment.Left.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault() is { } target &&
                                                               memberNames.Contains(target.Identifier.ValueText) => assignment.Right,
                    VariableDeclaratorSyntax variable when memberNames.Contains(variable.Identifier.ValueText) => variable.Initializer,
                    PropertyDeclarationSyntax property when memberNames.Contains(property.Identifier.ValueText) => (SyntaxNode?)property.Initializer ?? property.ExpressionBody,
                    _ => null
                };
                if (source != null)
                {
                    inputs.UnionWith(source.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Select(name => name.Identifier.ValueText));
                }
            }

            inputs.ExceptWith(memberNames);
            string[] inputNames = [.. inputs.Order(StringComparer.Ordinal)];
            foreach (var member in typeDecl.Members)
            {
                switch (member)
                {
                    case BaseFieldDeclarationSyntax field when managerNames.Contains(TypeChanges.BaseName(field.Declaration.Type)):
                        foreach (var variable in field.Declaration.Variables)
                        {
                            Add($"R:{typeKey}::{variable.Identifier.ValueText}", variable.Identifier.ValueText);
                        }

                        break;
                    case PropertyDeclarationSyntax property when managerNames.Contains(TypeChanges.BaseName(property.Type)):
                        Add($"R:{typeKey}::{property.Identifier.ValueText}", property.Identifier.ValueText);
                        break;
                }
            }

            if (typeDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                Add($"R:{typeKey}", typeSimpleName);
            }

            return digest;

            void Add(string baseKey, string name)
            {
                var key = UniqueKey(baseKey, counts);
                declarations[key] = digest;
                simpleNames[key] = name;
                if (inputNames.Length > 0)
                {
                    constantInputs[key] = inputNames;
                }
            }
        }

        static string UniqueKey(string baseKey, Dictionary<string, int> counts)
        {
            var n = counts.GetValueOrDefault(baseKey);
            counts[baseKey] = n + 1;
            return n == 0 ? baseKey : $"{baseKey}#{n}";
        }

        static string Imports(SyntaxNode scope, Dictionary<SyntaxNode, string> cache)
        {
            // Types nest inside types and namespaces; only namespaces and the compilation unit hold imports.
            while (scope is not (BaseNamespaceDeclarationSyntax or CompilationUnitSyntax))
            {
                scope = scope.Parent!;
            }

            if (cache.TryGetValue(scope, out var imports))
            {
                return imports;
            }

            var (externs, usings) = scope switch
            {
                BaseNamespaceDeclarationSyntax ns => (ns.Externs, ns.Usings),
                CompilationUnitSyntax cu => (cu.Externs, cu.Usings),
                _ => default
            };
            var outer = scope.Parent is { } parent ? Imports(parent, cache) : "";
            var own = scope is BaseNamespaceDeclarationSyntax nsName ? "namespace " + nsName.Name + " " : "";
            own += string.Join(" ", externs.Select(Tokens).Concat(usings.Select(Tokens)));
            imports = own.Length == 0 ? outer : outer + own + "\0";
            cache[scope] = imports;
            return imports;
        }

        static IEnumerable<string> SlotNames(MemberDeclarationSyntax member) => member switch
        {
            MethodDeclarationSyntax m => [m.Identifier.ValueText],
            PropertyDeclarationSyntax p => [p.Identifier.ValueText],
            EventDeclarationSyntax e => [e.Identifier.ValueText],
            EventFieldDeclarationSyntax f => f.Declaration.Variables.Select(v => v.Identifier.ValueText),
            _ => []
        };

        static void AddMemberSurface(string typeKey, string imports, MemberDeclarationSyntax member,
            Dictionary<string, string> declarations, Dictionary<string, string> simpleNames,
            HashSet<string> unscoped, Dictionary<string, int> counts, Dictionary<string, string[]> constantInputs,
            HashSet<string>? instanceMembers, HashSet<string>? staticMembers)
        {
            var isStatic = member.Modifiers.Any(SyntaxKind.StaticKeyword);
            var isInstance = instanceMembers != null && !isStatic;
            // A static member can fill a static abstract interface slot when it is public, or an explicit implementation.
            var fillsStaticSlot = staticMembers != null && isStatic && (member.Modifiers.Any(SyntaxKind.PublicKeyword) || member switch
            {
                MethodDeclarationSyntax m => m.ExplicitInterfaceSpecifier != null,
                BasePropertyDeclarationSyntax p => p.ExplicitInterfaceSpecifier != null,
                _ => false
            });
            switch (member)
            {
                case MethodDeclarationSyntax method:
                {
                    var name = method.Identifier.ValueText;
                    var stripped = method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(default);
                    var key = UniqueKey($"M:{typeKey}::{name}`{method.TypeParameterList?.Parameters.Count ?? 0}({method.ParameterList.Parameters.Count})", counts);
                    declarations[key] = CacheFile.Digest(imports + Tokens(stripped))[..16];
                    simpleNames[key] = name;
                    if (isInstance)
                    {
                        instanceMembers!.Add(key);
                    }
                    else if (fillsStaticSlot)
                    {
                        staticMembers!.Add(key);
                    }

                    if (SourceImpact.PatternMembers.Contains(name))
                    {
                        unscoped.Add(key);
                    }

                    break;
                }
                case ConstructorDeclarationSyntax ctor:
                {
                    var name = ctor.Modifiers.Any(SyntaxKind.StaticKeyword) ? ".cctor" : ".ctor";
                    var stripped = ctor.WithBody(null).WithExpressionBody(null).WithInitializer(null).WithSemicolonToken(default);
                    var key = UniqueKey($"M:{typeKey}::{name}({ctor.ParameterList.Parameters.Count})", counts);
                    declarations[key] = CacheFile.Digest(imports + Tokens(stripped))[..16];
                    // The declaring identifier, which callers name, also for a generic type whose key ends in its parameters.
                    simpleNames[key] = ctor.Identifier.ValueText;
                    break;
                }
                case PropertyDeclarationSyntax prop:
                {
                    var name = prop.Identifier.ValueText;
                    var stripped = prop.RemoveNodes(prop.DescendantNodes(n => n is not AttributeListSyntax)
                        .Where(n => n is BlockSyntax or ArrowExpressionClauseSyntax), SyntaxRemoveOptions.KeepNoTrivia)!;
                    var key = UniqueKey($"P:{typeKey}::{name}", counts);
                    declarations[key] = CacheFile.Digest(imports + Tokens(stripped))[..16];
                    simpleNames[key] = name;
                    if (isInstance)
                    {
                        instanceMembers!.Add(key);
                    }
                    else if (fillsStaticSlot)
                    {
                        staticMembers!.Add(key);
                    }
                    if (SourceImpact.PatternMembers.Contains(name))
                    {
                        unscoped.Add(key);
                    }

                    break;
                }
                case EventDeclarationSyntax ev:
                {
                    var name = ev.Identifier.ValueText;
                    var stripped = ev.RemoveNodes(ev.DescendantNodes(n => n is not AttributeListSyntax)
                        .Where(n => n is BlockSyntax or ArrowExpressionClauseSyntax), SyntaxRemoveOptions.KeepNoTrivia)!;
                    var key = UniqueKey($"E:{typeKey}::{name}", counts);
                    declarations[key] = CacheFile.Digest(imports + Tokens(stripped))[..16];
                    simpleNames[key] = name;
                    if (isInstance)
                    {
                        instanceMembers!.Add(key);
                    }
                    else if (fillsStaticSlot)
                    {
                        staticMembers!.Add(key);
                    }
                    break;
                }
                case BaseFieldDeclarationSyntax field:
                {
                    var isConst = field.Modifiers.Any(SyntaxKind.ConstKeyword);
                    foreach (var variable in field.Declaration.Variables)
                    {
                        var name = variable.Identifier.ValueText;
                        // For const fields include initializer value (inlined into callers); for non-const fields omit initializer body.
                        var text = isConst
                            ? Tokens(field)
                            : Tokens(field.ReplaceNodes(field.Declaration.Variables, static (_, v) => v.WithInitializer(null)));
                        var key = UniqueKey($"F:{typeKey}::{name}", counts);
                        declarations[key] = CacheFile.Digest(imports + text)[..16];
                        simpleNames[key] = name;
                        if (field is EventFieldDeclarationSyntax)
                        {
                            // A field-like event can implement an interface event too.
                            if (isInstance)
                            {
                                instanceMembers!.Add(key);
                            }
                            else if (fillsStaticSlot)
                            {
                                staticMembers!.Add(key);
                            }
                        }

                        if (isConst)
                        {
                            AddConstantInputs(key, variable.Initializer, constantInputs);
                        }
                    }

                    break;
                }
                case OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax or IndexerDeclarationSyntax
                    or DestructorDeclarationSyntax or ExtensionBlockDeclarationSyntax:
                {
                    var key = UniqueKey($"U:{typeKey}::{member.Kind()}", counts);
                    var stripped = member.RemoveNodes(member.DescendantNodes(n => n is not AttributeListSyntax)
                        .Where(n => n is BlockSyntax or ArrowExpressionClauseSyntax), SyntaxRemoveOptions.KeepNoTrivia)!;
                    declarations[key] = CacheFile.Digest(imports + Tokens(stripped))[..16];
                    simpleNames[key] = "";
                    unscoped.Add(key);
                    break;
                }
            }
        }

        static string Tokens(SyntaxNode node) => string.Join(" ", node.DescendantTokens().Select(t => t.Text));

        static void AddConstantInputs(string key, EqualsValueClauseSyntax? initializer, Dictionary<string, string[]> constantInputs)
        {
            var names = initializer?.Value.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Select(name => name.Identifier.ValueText)
                .Distinct(StringComparer.Ordinal).ToArray();
            if (names is { Length: > 0 })
            {
                constantInputs[key] = names;
            }
        }

        static bool IsVersionAttributeList(AttributeListSyntax list) =>
            list.Target?.Identifier.IsKind(SyntaxKind.AssemblyKeyword) == true &&
            list.Attributes.All(attribute => attribute.Name.DescendantTokens().Last().ValueText is
                "AssemblyInformationalVersionAttribute" or "AssemblyInformationalVersion" or
                "AssemblyFileVersionAttribute" or "AssemblyFileVersion" or
                "AssemblyVersionAttribute" or "AssemblyVersion" &&
                attribute.ArgumentList?.Arguments.All(argument => argument.Expression.IsKind(SyntaxKind.StringLiteralExpression)) == true);
    }

    /// <summary>
    /// Computes which symbol names and base-changed types changed between a project's cached file surfaces
    /// and its current file surfaces (#8201). Returns <see cref="SurfaceDiff.Full"/> when project-wide reindexing is needed.
    /// </summary>
    internal static SurfaceDiff DiffSurfaces(
        IReadOnlyDictionary<string, WorkspaceAnalysis.FileIndex> previous,
        IReadOnlyDictionary<string, FileSurface> current)
    {
        var changedNames = new HashSet<string>(StringComparer.Ordinal);
        var changedBaseTypes = new HashSet<string>(StringComparer.Ordinal);
        var changedInterfaces = new HashSet<string>(StringComparer.Ordinal);

        // Removed files
        foreach (var (path, prevFile) in previous)
        {
            if (current.ContainsKey(path))
            {
                continue;
            }

            if (prevFile.Surface is not { } oldSurface || oldSurface.ProjectWide || oldSurface.UnscopedDeclarations.Count > 0)
            {
                return SurfaceDiff.Full;
            }

            foreach (var (k, name) in oldSurface.SimpleNames)
            {
                if (name.Length > 0)
                {
                    changedNames.Add(name);
                }

                if (k.StartsWith("T:", StringComparison.Ordinal))
                {
                    changedBaseTypes.Add(StripUniqueSuffix(k[2..]));
                }
            }
        }

        // Added or modified files
        foreach (var (path, newSurface) in current)
        {
            if (!previous.TryGetValue(path, out var prevFile))
            {
                if (newSurface.ProjectWide || newSurface.UnscopedDeclarations.Count > 0)
                {
                    return SurfaceDiff.Full;
                }

                foreach (var (k, name) in newSurface.SimpleNames)
                {
                    if (name.Length > 0)
                    {
                        changedNames.Add(name);
                    }

                    if (k.StartsWith("T:", StringComparison.Ordinal))
                    {
                        changedBaseTypes.Add(StripUniqueSuffix(k[2..]));
                    }
                }

                continue;
            }

            if (prevFile.Surface is not { } oldSurface)
            {
                return SurfaceDiff.Full;
            }

            if (oldSurface.SurfaceHash == newSurface.SurfaceHash)
            {
                continue;
            }

            if (oldSurface.ProjectWide || newSurface.ProjectWide)
            {
                return SurfaceDiff.Full;
            }

            // Diff type headers (base list, constraints, modifiers, attributes, generic parameters)
            foreach (var (key, oldHash) in oldSurface.TypeHeaders)
            {
                if (!newSurface.TypeHeaders.TryGetValue(key, out var newHash) || newHash != oldHash)
                {
                    if (oldSurface.SimpleNames.TryGetValue(key, out var name) && name.Length > 0)
                    {
                        changedNames.Add(name);
                    }

                    changedBaseTypes.Add(StripUniqueSuffix(key[2..]));
                }
            }

            foreach (var (key, _) in newSurface.TypeHeaders)
            {
                if (!oldSurface.TypeHeaders.ContainsKey(key))
                {
                    if (newSurface.SimpleNames.TryGetValue(key, out var name) && name.Length > 0)
                    {
                        changedNames.Add(name);
                    }

                    changedBaseTypes.Add(StripUniqueSuffix(key[2..]));
                }
            }

            // Diff member declarations
            foreach (var (key, oldHash) in oldSurface.Declarations)
            {
                if (!newSurface.Declarations.TryGetValue(key, out var newHash) || newHash != oldHash)
                {
                    if (oldSurface.UnscopedDeclarations.Contains(key) || newSurface.UnscopedDeclarations.Contains(key))
                    {
                        return SurfaceDiff.Full;
                    }

                    if (oldSurface.SimpleNames.TryGetValue(key, out var name) && name.Length > 0)
                    {
                        changedNames.Add(name);
                    }

                    AddChangedInterface(key, oldSurface, newSurface, changedInterfaces);
                }
            }

            foreach (var (key, _) in newSurface.Declarations)
            {
                if (!oldSurface.Declarations.ContainsKey(key))
                {
                    if (newSurface.UnscopedDeclarations.Contains(key))
                    {
                        return SurfaceDiff.Full;
                    }

                    if (newSurface.SimpleNames.TryGetValue(key, out var name) && name.Length > 0)
                    {
                        changedNames.Add(name);
                    }

                    AddChangedInterface(key, oldSurface, newSurface, changedInterfaces);
                }
            }
        }

        changedNames.UnionWith(changedInterfaces);
        if (changedNames.Count == 0 && changedBaseTypes.Count == 0)
        {
            return new SurfaceDiff(false, changedNames, changedBaseTypes);
        }

        return Expand(new SurfaceDiff(false, changedNames, changedBaseTypes),
            current.Values.Concat(previous.Values.Select(file => file.Surface).OfType<FileSurface>()));

        static void AddChangedInterface(string memberKey, FileSurface before, FileSurface after, HashSet<string> changed)
        {
            // Member keys are "<kind>:<type key>::<member>".
            var start = memberKey.IndexOf(':') + 1;
            var end = memberKey.IndexOf("::", start, StringComparison.Ordinal);
            if (end < 0)
            {
                return;
            }

            var typeKey = "T:" + memberKey[start..end];
            foreach (var surface in (ReadOnlySpan<FileSurface>)[before, after])
            {
                // A class only when the member can implement an interface member or be overridden: an instance method, property or event,
                // or a public or explicitly implemented static one, which can fill a static abstract interface slot. The slot can be
                // declared in another project (#8203), so any such static member counts, not only names of slots this project declares.
                var affectsDerived = surface.InterfaceBases?.ContainsKey(typeKey) == true ||
                    surface.ClassBases?.ContainsKey(typeKey) == true &&
                    (surface.InstanceMembers?.Contains(memberKey) == true || surface.StaticMembers?.Contains(memberKey) == true);
                if (affectsDerived && surface.SimpleNames.TryGetValue(typeKey, out var name) && name.Length > 0)
                {
                    changed.Add(name);
                }
            }
        }

        static string StripUniqueSuffix(string key)
        {
            var hash = key.IndexOf('#');
            return hash >= 0 ? key[..hash] : key;
        }
    }

    /// <summary>
    /// Adds the declarations that change with a changed name although their own tokens do not: a constant or enum value whose
    /// initializer names it, since callers inline the evaluated value, and an interface or class that derives from a changed
    /// interface or class, whose interface implementations and overrides can change without it naming the changed member. Repeats until nothing more is added, and is applied to the
    /// names that a project's dependencies changed as well as its own.
    /// </summary>
    internal static SurfaceDiff Expand(SurfaceDiff diff, IEnumerable<FileSurface> surfaces)
    {
        if (diff.ProjectWide || diff.ChangedNames.Count == 0)
        {
            return diff;
        }

        var candidates = new List<(string Name, string[] Inputs)>();
        foreach (var surface in surfaces)
        {
            if (!surface.HasDependencyMaps)
            {
                // A surface recorded without its maps (an older cache entry) cannot say what else changes with these names.
                return SurfaceDiff.Full;
            }

            foreach (var (alias, targets) in surface.Aliases!)
            {
                candidates.Add((alias, targets));
            }

            foreach (var map in (ReadOnlySpan<Dictionary<string, string[]>?>)[surface.ConstantInputs, surface.InterfaceBases, surface.ClassBases])
            {
                foreach (var (key, inputs) in map ?? [])
                {
                    if (inputs.Length > 0 && surface.SimpleNames.TryGetValue(key, out var name) && name.Length > 0)
                    {
                        candidates.Add((name, inputs));
                    }
                }
            }
        }

        if (candidates.Count == 0)
        {
            return diff;
        }

        var names = new HashSet<string>(diff.ChangedNames, StringComparer.Ordinal);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (name, inputs) in candidates)
            {
                if (!names.Contains(name) && inputs.Any(names.Contains))
                {
                    names.Add(name);
                    grew = true;
                }
            }
        }

        return names.Count == diff.ChangedNames.Count ? diff : diff with { ChangedNames = names };
    }

    internal sealed record MetadataRefSpec(string Path, string[] Aliases, bool EmbedInteropTypes);
    internal sealed record ProjectRefSpec(string TargetSpecId, string[] Aliases, bool EmbedInteropTypes);

    internal sealed record ProjectSpec(
        string SpecId,
        string ProjectPath,
        bool IsExternal,
        string Name,
        string AssemblyName,
        string? TargetFramework,
        string OutputFilePath,
        int LanguageVersion,
        string[] PreprocessorSymbols,
        int DocumentationMode,
        int SourceCodeKind,
        Dictionary<string, string> ParseFeatures,
        int OutputKind,
        int OptimizationLevel,
        int WarningLevel,
        int NullableContextOptions,
        bool AllowUnsafe,
        bool CheckOverflow,
        int Platform,
        int GeneralDiagnosticOption,
        Dictionary<string, int> SpecificDiagnosticOptions,
        bool Deterministic,
        string? ModuleName,
        int MetadataImportOptions,
        string[] SourceFiles,
        string[] AdditionalFiles,
        string[] AnalyzerConfigFiles,
        MetadataRefSpec[] MetadataReferences,
        ProjectRefSpec[] ProjectReferences,
        string[] AnalyzerPaths,
        string[] ExternalAssemblyNames,
        bool HasAnyGenerator = false,
        bool HasTypeCollectorGenerator = false,
        // Signing gives the assembly the public key that an InternalsVisibleTo with PublicKey= grants access to.
        string? CryptoKeyFile = null,
        bool PublicSign = false,
        bool? DelaySign = null);

    internal sealed record ProjectSpecEntry(int Version, string InputDigest, ProjectSpec[] Targets);

    internal sealed record WorkspaceSnapshot(int Version, string InputDigest, ProjectSpec[] Projects);

    internal static string ProjectSpecFile(string cacheDir, string projectPath, string configuration, string? runtime)
    {
        var key = CacheFile.Digest(string.Join("\0", SnapshotSchemaVersion, projectPath, configuration, runtime ?? ""))[..24];
        return Path.Combine(cacheDir, $"spec-{key}.bin");
    }

    internal static string ComputeProjectInputDigest(ProjectInfo project, IReadOnlyDictionary<string, ProjectInfo> byPath,
        string root, string configuration, string? runtime, Dictionary<string, string> fileHashCache)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
        Add(SnapshotSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(typeof(WorkspaceAnalysis).Assembly.ManifestModule.ModuleVersionId.ToString());
        Add(root);
        Add(configuration);
        Add(runtime ?? "");
        Add(Environment.Version.ToString());

        var closure = new SortedSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([project.Path]);
        while (pending.TryPop(out var path))
        {
            if (!closure.Add(path) || !byPath.TryGetValue(path, out var current))
            {
                continue;
            }

            foreach (var r in current.References)
            {
                pending.Push(r);
            }
        }

        var importFiles = new SortedSet<string>(StringComparer.Ordinal);
        var assetFiles = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in closure)
        {
            Add(path);
            if (!byPath.TryGetValue(path, out var current))
            {
                continue;
            }

            importFiles.Add(path);
            importFiles.UnionWith(current.Imports);
            assetFiles.UnionWith(current.RestoreAssets);
            foreach (var s in current.Sources.Order(StringComparer.Ordinal))
            {
                Add("S:" + s);
            }

            foreach (var a in current.AnalyzerInputs.Order(StringComparer.Ordinal))
            {
                Add("A:" + a);
            }

            foreach (var r in current.References.Order(StringComparer.Ordinal))
            {
                Add("R:" + r);
            }
        }

        Add("ENV:" + EnvironmentDigest.Compute(importFiles));
        foreach (var file in importFiles.Concat(assetFiles))
        {
            Add("F:" + file);
            if (!fileHashCache.TryGetValue(file, out var digest))
            {
                var full = Path.GetFullPath(file, root);
                digest = File.Exists(full) ? RawFileSha256(full) : "-";
                fileHashCache[file] = digest;
            }

            Add(digest);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static string NormalizeConfigText(string text, string root)
    {
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(text))
        {
            return text;
        }

        var forward = root.Replace('\\', '/').TrimEnd('/');
        var backward = root.Replace('/', '\\').TrimEnd('\\');
        var result = text.Replace(forward, "<REPO>", Repository.PathComparison);
        if (backward != forward)
        {
            result = result.Replace(backward, "<REPO>", Repository.PathComparison);
        }

        return result;
    }

    /// <summary>
    /// Computes a fast digest of all MSBuild inputs that determine design-time build results
    /// (project files, imports, restore assets, environment variables, and file membership — NOT C# file contents).
    /// </summary>
    internal static string ComputeWorkspaceInputDigest(ProjectInfo[] candidates, ProjectInfo[] repository, string root,
        string configuration, string? runtime)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
        Add(SnapshotSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(typeof(WorkspaceAnalysis).Assembly.ManifestModule.ModuleVersionId.ToString());
        Add(root);
        Add(configuration);
        Add(runtime ?? "");
        Add(Environment.Version.ToString());

        var byPath = repository.ToDictionary(p => p.Path, Repository.PathsComparer);
        var closure = new SortedSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(candidates.Select(p => p.Path));
        while (pending.TryPop(out var path))
        {
            if (!closure.Add(path) || !byPath.TryGetValue(path, out var proj))
            {
                continue;
            }

            foreach (var r in proj.References)
            {
                pending.Push(r);
            }
        }

        var importFiles = new SortedSet<string>(StringComparer.Ordinal);
        var assetFiles = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in closure)
        {
            Add(path);
            if (!byPath.TryGetValue(path, out var proj))
            {
                continue;
            }

            importFiles.Add(path);
            importFiles.UnionWith(proj.Imports);
            assetFiles.UnionWith(proj.RestoreAssets);
            foreach (var s in proj.Sources.Order(StringComparer.Ordinal))
            {
                Add("S:" + s);
            }

            foreach (var a in proj.AnalyzerInputs.Order(StringComparer.Ordinal))
            {
                Add("A:" + a);
            }

            foreach (var r in proj.References.Order(StringComparer.Ordinal))
            {
                Add("R:" + r);
            }
        }

        Add("ENV:" + EnvironmentDigest.Compute(importFiles));
        foreach (var file in importFiles.Concat(assetFiles))
        {
            Add("F:" + file);
            var full = Path.GetFullPath(file, root);
            if (File.Exists(full))
            {
                hash.AppendData(SHA256.HashData(File.ReadAllBytes(full)));
            }
            else
            {
                Add("-");
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static ProjectSpec ExtractProjectSpec(Project project, CSharpCompilation compilation,
        Solution solution, ProjectDependencyGraph graph, string root, Dictionary<ProjectId, string> specIds)
    {
        var parse = (CSharpParseOptions)project.ParseOptions!;
        var opts = compilation.Options;
        var externalNames = graph.GetProjectsThatThisProjectTransitivelyDependsOn(project.Id)
            .Select(solution.GetProject)
            .Where(reference => reference?.FilePath is { } path && WorkspaceAnalysis.IsExternalProject(root, path))
            .Select(reference => reference!.AssemblyName)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var relProjPath = NormalizePath(project.FilePath ?? project.Name, root);
        var tfm = ExtractTargetFramework(project);

        var metadataRefs = project.MetadataReferences.OfType<PortableExecutableReference>()
            .Where(r => !string.IsNullOrEmpty(r.FilePath))
            .Select(r => new MetadataRefSpec(r.FilePath!, r.Properties.Aliases.ToArray(), r.Properties.EmbedInteropTypes))
            .ToList();

        var projectRefs = new List<ProjectRefSpec>();
        foreach (var r in project.ProjectReferences)
        {
            var target = solution.GetProject(r.ProjectId);
            if (target?.FilePath is { } targetPath && WorkspaceAnalysis.IsExternalProject(root, targetPath))
            {
                if (!string.IsNullOrEmpty(target.OutputFilePath) && File.Exists(target.OutputFilePath))
                {
                    metadataRefs.Add(new MetadataRefSpec(target.OutputFilePath, r.Aliases.ToArray(), r.EmbedInteropTypes));
                }
            }
            else if (specIds.ContainsKey(r.ProjectId))
            {
                projectRefs.Add(new ProjectRefSpec(specIds[r.ProjectId], r.Aliases.ToArray(), r.EmbedInteropTypes));
            }
        }

        var analyzerPaths = project.AnalyzerReferences
            .Select(a => a.FullPath)
            .Where(p => !string.IsNullOrEmpty(p))
            .Cast<string>()
            .ToArray();

        var hasAnyGenerator = project.AnalyzerReferences.Any(r => r.GetGenerators(LanguageNames.CSharp).Length > 0);
        var hasCollector = project.AnalyzerReferences.Any(r => r.GetGenerators(LanguageNames.CSharp).Length > 0 &&
            !Reachability.NamesItsInputs(Path.Combine(r.FullPath is { } p ? Path.GetFileNameWithoutExtension(p) : r.Display, "Generator", "File.g.cs")));

        return new ProjectSpec(
            specIds[project.Id],
            relProjPath,
            project.FilePath is { } loc && WorkspaceAnalysis.IsExternalProject(root, loc),
            project.Name,
            compilation.AssemblyName ?? project.AssemblyName,
            tfm,
            NormalizePath(project.OutputFilePath ?? "", root),
            (int)parse.LanguageVersion,
            parse.PreprocessorSymbolNames.Order(StringComparer.Ordinal).ToArray(),
            (int)parse.DocumentationMode,
            (int)parse.Kind,
            parse.Features.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            (int)opts.OutputKind,
            (int)opts.OptimizationLevel,
            opts.WarningLevel,
            (int)opts.NullableContextOptions,
            opts.AllowUnsafe,
            opts.CheckOverflow,
            (int)opts.Platform,
            (int)opts.GeneralDiagnosticOption,
            opts.SpecificDiagnosticOptions.ToDictionary(kv => kv.Key, kv => (int)kv.Value, StringComparer.Ordinal),
            opts.Deterministic,
            opts.ModuleName,
            (int)opts.MetadataImportOptions,
            project.Documents.Where(d => !string.IsNullOrEmpty(d.FilePath)).Select(d => NormalizePath(d.FilePath!, root)).ToArray(),
            project.AdditionalDocuments.Where(d => !string.IsNullOrEmpty(d.FilePath)).Select(d => NormalizePath(d.FilePath!, root)).ToArray(),
            project.AnalyzerConfigDocuments.Where(d => !string.IsNullOrEmpty(d.FilePath)).Select(d => NormalizePath(d.FilePath!, root)).ToArray(),
            metadataRefs.ToArray(),
            projectRefs.ToArray(),
            analyzerPaths,
            externalNames,
            hasAnyGenerator,
            hasCollector,
            string.IsNullOrEmpty(opts.CryptoKeyFile) ? null : NormalizePath(SigningKeyPath(opts.CryptoKeyFile, project.FilePath), root),
            opts.PublicSign,
            opts.DelaySign);
    }

    /// <summary>
    /// The full path of a compilation's signing key file, which MSBuild can give relative to the project.
    /// </summary>
    internal static string SigningKeyPath(string keyFile, string? projectPath) =>
        Path.IsPathRooted(keyFile) || projectPath == null ? keyFile : Path.GetFullPath(keyFile, Path.GetDirectoryName(projectPath)!);

    /// <summary>
    /// The compilation-key entry of a signing key file: its contents decide the public key that InternalsVisibleTo matches.
    /// </summary>
    internal static (string NormalizedPath, string ContentHash) SigningKeyEntry(string fullPath, string root) =>
        ("key:" + NormalizePath(fullPath, root), File.Exists(fullPath) ? RawFileSha256(fullPath) : "missing");

    internal static string? ExtractTargetFramework(Project project)
    {
        // Multi-targeted MSBuildWorkspace projects carry "Name (net10.0)".
        var open = project.Name.LastIndexOf('(');
        if (open > 0 && project.Name.EndsWith(')'))
        {
            return project.Name[(open + 1)..^1];
        }

        // Fall back to preprocessor symbol or output path directory.
        return project.OutputFilePath is { Length: > 0 } output
            ? Path.GetFileName(Path.GetDirectoryName(output))
            : null;
    }

    internal static bool IsSnapshotUsable(WorkspaceSnapshot snapshot, string root)
    {
        if (snapshot.Version != SnapshotSchemaVersion || snapshot.Projects.Length == 0)
        {
            return false;
        }

        foreach (var spec in snapshot.Projects)
        {
            if (spec.IsExternal)
            {
                if (!File.Exists(spec.ProjectPath))
                {
                    return false;
                }

                continue;
            }

            foreach (var file in spec.SourceFiles)
            {
                if (!File.Exists(ResolvePath(file, root)))
                {
                    return false;
                }
            }

            foreach (var file in spec.AdditionalFiles)
            {
                if (!File.Exists(ResolvePath(file, root)))
                {
                    return false;
                }
            }

            foreach (var file in spec.AnalyzerConfigFiles)
            {
                if (!File.Exists(ResolvePath(file, root)))
                {
                    return false;
                }
            }

            foreach (var r in spec.MetadataReferences)
            {
                if (!File.Exists(r.Path))
                {
                    return false;
                }
            }

            foreach (var a in spec.AnalyzerPaths)
            {
                if (!File.Exists(a))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Creates an in-memory Roslyn <see cref="Project"/> inside <paramref name="workspace"/> from a cached
    /// <see cref="ProjectSpec"/> without invoking MSBuild (#8196, #8202).
    /// When <paramref name="cachedGeneratedTrees"/> is supplied and <paramref name="attachAnalyzers"/> is false,
    /// skips running source generators and injects the cached generated trees directly (#8202).
    /// </summary>
    internal static ProjectId EnsureAdhocProject(
        AdhocWorkspace workspace,
        ProjectSpec spec,
        IReadOnlyDictionary<string, ProjectSpec> allSpecs,
        Dictionary<string, ProjectId> addedIds,
        string root,
        bool attachAnalyzers,
        IReadOnlyDictionary<string, (string FilePath, string Text)[]>? cachedGeneratedBySpec,
        IAnalyzerAssemblyLoader analyzerLoader)
    {
        if (addedIds.TryGetValue(spec.SpecId, out var existingId))
        {
            return existingId;
        }

        // Add transitive project references first.
        var projRefs = new List<ProjectReference>();
        foreach (var pr in spec.ProjectReferences)
        {
            if (allSpecs.TryGetValue(pr.TargetSpecId, out var depSpec))
            {
                // Dependencies only need their own analyzers if we do not have cached generated trees for them.
                var depAttachAnalyzers = cachedGeneratedBySpec == null || !cachedGeneratedBySpec.ContainsKey(depSpec.SpecId);
                var depId = EnsureAdhocProject(workspace, depSpec, allSpecs, addedIds, root, depAttachAnalyzers, cachedGeneratedBySpec, analyzerLoader);
                projRefs.Add(new ProjectReference(depId, pr.Aliases.ToImmutableArray(), pr.EmbedInteropTypes));
            }
        }

        var id = ProjectId.CreateNewId(spec.Name);
        var parseOptions = new CSharpParseOptions(
            languageVersion: (LanguageVersion)spec.LanguageVersion,
            documentationMode: (DocumentationMode)spec.DocumentationMode,
            kind: (SourceCodeKind)spec.SourceCodeKind,
            preprocessorSymbols: spec.PreprocessorSymbols)
            .WithFeatures(spec.ParseFeatures);

        var compilationOptions = new CSharpCompilationOptions(
            outputKind: (OutputKind)spec.OutputKind,
            moduleName: spec.ModuleName,
            optimizationLevel: (OptimizationLevel)spec.OptimizationLevel,
            checkOverflow: spec.CheckOverflow,
            allowUnsafe: spec.AllowUnsafe,
            platform: (Platform)spec.Platform,
            generalDiagnosticOption: (ReportDiagnostic)spec.GeneralDiagnosticOption,
            warningLevel: spec.WarningLevel,
            specificDiagnosticOptions: spec.SpecificDiagnosticOptions.Select(kv => new KeyValuePair<string, ReportDiagnostic>(kv.Key, (ReportDiagnostic)kv.Value)),
            deterministic: spec.Deterministic,
            metadataImportOptions: (MetadataImportOptions)spec.MetadataImportOptions,
            nullableContextOptions: (NullableContextOptions)spec.NullableContextOptions,
            cryptoKeyFile: spec.CryptoKeyFile == null ? null : ResolvePath(spec.CryptoKeyFile, root),
            delaySign: spec.DelaySign,
            publicSign: spec.PublicSign);
        if (spec.CryptoKeyFile != null)
        {
            // Roslyn reads the key file through this provider, as MSBuildWorkspace sets up.
            compilationOptions = compilationOptions.WithStrongNameProvider(new DesktopStrongNameProvider());
        }

        var metadataRefs = spec.MetadataReferences
            .Select(r => MetadataReference.CreateFromFile(r.Path,
                new MetadataReferenceProperties(MetadataImageKind.Assembly, r.Aliases.ToImmutableArray(), r.EmbedInteropTypes)))
            .ToArray();

        var documents = new List<DocumentInfo>();
        foreach (var src in spec.SourceFiles)
        {
            var full = ResolvePath(src, root);
            var bytes = File.ReadAllBytes(full);
            var text = SourceText.From(bytes, bytes.Length, Encoding.UTF8, canBeEmbedded: false);
            documents.Add(DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(full),
                loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Default, full)), filePath: full));
        }

        AnalyzerReference[] analyzers;
        if (attachAnalyzers)
        {
            analyzers = spec.AnalyzerPaths.Select(p => (AnalyzerReference)new AnalyzerFileReference(p, analyzerLoader)).ToArray();
        }
        else
        {
            analyzers = [];
            if (cachedGeneratedBySpec != null && cachedGeneratedBySpec.TryGetValue(spec.SpecId, out var genTrees))
            {
                foreach (var (genPath, genText) in genTrees)
                {
                    var text = SourceText.From(genText, Encoding.UTF8);
                    documents.Add(DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(genPath),
                        loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Default, genPath)), filePath: genPath));
                }
            }
        }

        var additionalDocs = spec.AdditionalFiles.Select(f =>
        {
            var full = ResolvePath(f, root);
            var bytes = File.ReadAllBytes(full);
            var text = SourceText.From(bytes, bytes.Length, Encoding.UTF8);
            return DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(full),
                loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Default, full)), filePath: full);
        }).ToArray();

        var configDocs = spec.AnalyzerConfigFiles.Select(f =>
        {
            var full = ResolvePath(f, root);
            var bytes = File.ReadAllBytes(full);
            var text = SourceText.From(bytes, bytes.Length, Encoding.UTF8);
            return DocumentInfo.Create(DocumentId.CreateNewId(id), Path.GetFileName(full),
                loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Default, full)), filePath: full);
        }).ToArray();

        var fullProjPath = spec.IsExternal ? spec.ProjectPath : ResolvePath(spec.ProjectPath, root);
        var fullOutputPath = string.IsNullOrEmpty(spec.OutputFilePath) ? null : ResolvePath(spec.OutputFilePath, root);

        var projectInfo = Microsoft.CodeAnalysis.ProjectInfo.Create(
            id,
            VersionStamp.Default,
            spec.Name,
            spec.AssemblyName,
            LanguageNames.CSharp,
            filePath: fullProjPath,
            outputFilePath: fullOutputPath,
            compilationOptions: compilationOptions,
            parseOptions: parseOptions,
            documents: documents,
            projectReferences: projRefs,
            metadataReferences: metadataRefs,
            analyzerReferences: analyzers,
            additionalDocuments: additionalDocs)
            .WithAnalyzerConfigDocuments(configDocs);

        workspace.AddProject(projectInfo);
        addedIds[spec.SpecId] = id;
        return id;
    }

    internal sealed class CachedAnalyzerAssemblyLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }

        public Assembly LoadFromPath(string fullPath) =>
            LoadedAnalyzers.GetOrAdd(fullPath, static path =>
            {
                var resolver = new AssemblyDependencyResolver(path);
                var alc = new AnalyzerLoadContext(resolver);
                return alc.LoadFromAssemblyPath(path);
            });

        private sealed class AnalyzerLoadContext(AssemblyDependencyResolver resolver) : AssemblyLoadContext(isCollectible: false)
        {
            protected override Assembly? Load(AssemblyName assemblyName)
            {
                // Share Roslyn and runtime assemblies with the default context so generators bind to the same ISourceGenerator/IIncrementalGenerator types.
                foreach (var loaded in Default.Assemblies)
                {
                    if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        return loaded;
                    }
                }

                return resolver.ResolveAssemblyToPath(assemblyName) is { } path ? LoadFromAssemblyPath(path) : null;
            }
        }
    }
}
