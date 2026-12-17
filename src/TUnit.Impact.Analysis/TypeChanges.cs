using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Compares two versions of a file type by type, for edits that <see cref="SourceImpact.Compare"/> rejects. A changed
/// type affects the code that uses it. Some edits also affect code that does not use the type: those are rejected, or
/// report the names that can now bind elsewhere.
/// </summary>
internal sealed class TypeChanges
{
    /// <summary>A using directive that only one version has. Scope is the namespace that contains it.</summary>
    internal sealed record Import(string Scope, string? Alias, bool IsStatic, string Name);

    internal HashSet<string> Types { get; } = new(StringComparer.Ordinal);
    // Methods whose body is the only change in their type.
    internal List<(MethodDeclarationSyntax Before, MethodDeclarationSyntax After)> Bodies { get; } = [];
    // Changed members of the changed types. "Type::*" means every member.
    internal HashSet<string> Members { get; } = new(StringComparer.Ordinal);
    // Names that unchanged code elsewhere can bind differently now.
    internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);
    // Each changed or removed member, with the current members of the same signature.
    internal List<(SyntaxNode Before, SyntaxNode[] After)> Edits { get; } = [];
    // The base types that a type no longer lists, including those of a removed type. Each is the metadata name that it has
    // if it is in the namespace of that type, or empty when the syntax cannot tell.
    internal HashSet<string> RemovedBases { get; } = new(StringComparer.Ordinal);
    // Types that only the new version has, and base types that the edit added, as the type and the name of the base. Another
    // file can declare more of a partial type, so these leave it out.
    internal HashSet<string> AddedTypes { get; } = new(StringComparer.Ordinal);
    internal HashSet<(string Type, string Base)> AddedBases { get; } = [];
    internal List<Import> AddedImports { get; } = [];
    internal List<Import> RemovedImports { get; } = [];

    /// <summary>Returns null when the difference can reach code that names none of the changed types.</summary>
    internal static TypeChanges? Compare(CompilationUnitSyntax before, CompilationUnitSyntax after)
    {
        if (!Same(before.AttributeLists, after.AttributeLists) || !Same(before.Externs, after.Externs) ||
            !Same(GlobalUsings(before), GlobalUsings(after)) ||
            !Same(before.Members.OfType<GlobalStatementSyntax>(), after.Members.OfType<GlobalStatementSyntax>()))
        {
            return null;
        }

        var result = new TypeChanges();
        var oldTypes = Declarations(before);
        var types = Declarations(after);
        foreach (var (key, parts) in oldTypes)
        {
            if (!result.Add(key, parts, types.GetValueOrDefault(key) ?? []))
            {
                return null;
            }
        }

        foreach (var (key, parts) in types.Where(pair => !oldTypes.ContainsKey(pair.Key)))
        {
            if (!result.Add(key, [], parts))
            {
                return null;
            }
        }

        // Imports of an added or deleted file only affect its own types, which all count as changed.
        if (oldTypes.Count > 0 && types.Count > 0)
        {
            // Nothing tells which block of a repeated namespace lost or gained a directive.
            if ((HasRepeatedNamespace(before) || HasRepeatedNamespace(after)) && !Same(Usings(before), Usings(after)))
            {
                return null;
            }

            var oldImports = Imports(before);
            var imports = Imports(after);
            result.AddedImports.AddRange(imports.Except(oldImports));
            result.RemovedImports.AddRange(oldImports.Except(imports));
            if (result.AddedImports.Count + result.RemovedImports.Count > 0 && after.Members.Any(SyntaxKind.GlobalStatement))
            {
                return null;
            }
        }

        return result;

        static IEnumerable<SyntaxNode> Usings(CompilationUnitSyntax unit) => unit.DescendantNodes().Where(node => node is UsingDirectiveSyntax or BaseNamespaceDeclarationSyntax)
            .Select(node => node is BaseNamespaceDeclarationSyntax ns ? ns.Name : node);
        static bool HasRepeatedNamespace(CompilationUnitSyntax unit) => unit.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>()
            .GroupBy(Scope, StringComparer.Ordinal).Any(group => group.Skip(1).Any());
        static IEnumerable<UsingDirectiveSyntax> GlobalUsings(CompilationUnitSyntax unit) => unit.Usings.Where(u => u.GlobalKeyword.RawKind != 0);
        static bool Same(IEnumerable<SyntaxNode> left, IEnumerable<SyntaxNode> right) => left.Select(Text).SequenceEqual(right.Select(Text), StringComparer.Ordinal);
    }

    private bool Add(string key, SyntaxNode[] before, SyntaxNode[] after)
    {
        var old = before.Select(WithoutNestedTypes).ToArray();
        var current = after.Select(WithoutNestedTypes).ToArray();
        if (old.Select(Text).SequenceEqual(current.Select(Text), StringComparer.Ordinal))
        {
            return true;
        }

        if (old.Length == current.Length && old.Length > 0 && old.Zip(current).All(pair => Text(WithoutBodies(pair.First)) == Text(WithoutBodies(pair.Second))))
        {
            // The same shape lists the same methods in the same order. Take them from the original trees, which know their namespace.
            foreach (var (first, second) in before.Zip(after).SelectMany(pair => Methods(pair.First).Zip(Methods(pair.Second))).Where(pair => Text(pair.First) != Text(pair.Second)))
            {
                Bodies.Add((first, second));
            }

            return true;
        }

        Types.Add(key);
        if (before.Length == 0 || after.Length == 0)
        {
            // A name can bind to an added type, or to another type of that name after a removal.
            Names.Add(Name(before.Concat(after).First()));
            Members.Add(key + "::*");
        }

        if (after.Length == 0 && before[0].Parent is { } container && IsType(container))
        {
            // Reflection on the container no longer finds the nested type, and the index has no trace of it.
            Types.Add(Key(container));
        }

        // Entity Framework finds these by their interface, so no remaining code names a removed one.
        var bases = string.Join(" ", current.OfType<BaseTypeDeclarationSyntax>().Select(type => type.BaseList == null ? "" : Text(type.BaseList)));
        if (old.OfType<BaseTypeDeclarationSyntax>().Any(type => type.BaseList != null && Text(type.BaseList) is var list &&
                list.Contains("IEntityTypeConfiguration", StringComparison.Ordinal) && !bases.Contains(list, StringComparison.Ordinal)))
        {
            return false;
        }

        // One of these can have had that interface.
        var currentBases = Bases(current).Select(Text).ToHashSet(StringComparer.Ordinal);
        var oldBases = Bases(old).Select(Text).ToHashSet(StringComparer.Ordinal);
        if (!after.OfType<BaseTypeDeclarationSyntax>().Any(type => type.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            var kept = Bases(current).Where(type => oldBases.Contains(Text(type))).Select(BaseName).ToHashSet(StringComparer.Ordinal);
            AddedBases.UnionWith(Bases(current).Select(BaseName).Where(name => !kept.Contains(name)).Select(name => (key, name)));
            if (before.Length == 0)
            {
                AddedTypes.Add(key);
            }
        }

        // A namespace member wins over every import. A nested type can also find its base in the types around it.
        var scope = before.Length > 0 && before[0].Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax ? Scope(before[0]) : null;
        RemovedBases.UnionWith(Bases(old).Where(type => !currentBases.Contains(Text(type))).Select(type => scope == null || type is not SimpleNameSyntax name ? "" :
            (scope.Length > 0 ? scope + "." : "") + name.Identifier.ValueText + (name is GenericNameSyntax generic ? "`" + generic.TypeArgumentList.Arguments.Count : "")));

        if (!old.Select(Header).SequenceEqual(current.Select(Header), StringComparer.Ordinal))
        {
            Members.Add(key + "::*");
        }

        var oldMembers = MembersOf(old);
        var members = MembersOf(current);
        var texts = members.Select(Text).ToHashSet(StringComparer.Ordinal);
        var oldTexts = oldMembers.Select(Text).ToHashSet(StringComparer.Ordinal);
        var signatures = members.Select(member => Signature(member, true)).ToHashSet(StringComparer.Ordinal);
        var names = members.ToLookup(member => Signature(member, false), StringComparer.Ordinal);
        foreach (var member in oldMembers.Where(member => !texts.Contains(Text(member))))
        {
            // An unchanged sibling must not hide a reference that this member lost.
            Edits.Add((member, names[Signature(member, false)].ToArray()));
            AddKeys(key, member);
            // Nothing that remains leads to a hook that is gone. An implicit conversion can change the overload
            // of a call that never names the type.
            if (!signatures.Contains(Signature(member, true)) && (MayRunForEveryTest(member) ||
                    member is ConversionOperatorDeclarationSyntax { ImplicitOrExplicitKeyword.RawKind: (int)SyntaxKind.ImplicitKeyword }))
            {
                return false;
            }

            // using static and extension lookup reach these without the type.
            if (!names.Contains(Signature(member, false)))
            {
                Names.UnionWith(UnqualifiedNames(member));
            }
        }

        foreach (var member in members.Where(member => !oldTexts.Contains(Text(member))))
        {
            AddKeys(key, member);
        }

        return true;
    }

    /// <summary>Every type and delegate, with the parts of a partial type together.</summary>
    private static Dictionary<string, SyntaxNode[]> Declarations(SyntaxNode root) => root.DescendantNodes()
        .Where(IsType).GroupBy(Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

    // An extension block has no name of its own. It counts as a member of its class.
    internal static bool IsType(SyntaxNode node) => node is BaseTypeDeclarationSyntax and not ExtensionBlockDeclarationSyntax or DelegateDeclarationSyntax;

    /// <summary>The key that <see cref="SourceImpact.KeyFormat"/> gives the type.</summary>
    internal static string Key(SyntaxNode type) => string.Join(".", type.AncestorsAndSelf().Reverse().Select(node => node switch
    {
        BaseNamespaceDeclarationSyntax ns => string.Concat(ns.Name.DescendantTokens().Select(token => token.ValueText)),
        _ when IsType(node) => Name(node) + Parameters(node),
        _ => null
    }).Where(name => name != null));

    private static string Name(SyntaxNode type) => type is DelegateDeclarationSyntax d ? d.Identifier.ValueText : ((BaseTypeDeclarationSyntax)type).Identifier.ValueText;

    private static string Parameters(SyntaxNode type) =>
        (type is DelegateDeclarationSyntax d ? d.TypeParameterList : (type as TypeDeclarationSyntax)?.TypeParameterList) is { } list
            ? "<" + string.Join(", ", list.Parameters.Select(parameter => parameter.Identifier.ValueText)) + ">" : "";

    // Comments and white space do not matter, so compare tokens.
    private static string Text(SyntaxNode node) => string.Join(" ", node.DescendantTokens().Select(token => token.Text));

    private static SyntaxNode WithoutNestedTypes(SyntaxNode node) => node is TypeDeclarationSyntax type && type.Members.Any(IsType)
        ? type.RemoveNodes(type.Members.Where(IsType), SyntaxRemoveOptions.KeepNoTrivia)! : node;

    private static IEnumerable<MethodDeclarationSyntax> Methods(SyntaxNode node) =>
        node is TypeDeclarationSyntax type ? type.Members.OfType<MethodDeclarationSyntax>() : [];

    private static SyntaxNode WithoutBodies(SyntaxNode node) => node.ReplaceNodes(Methods(node), static (_, method) => WithoutBody(method));

    private static MethodDeclarationSyntax WithoutBody(MethodDeclarationSyntax method) =>
        method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(default);

    private static IEnumerable<TypeSyntax> Bases(SyntaxNode[] parts) =>
        parts.OfType<BaseTypeDeclarationSyntax>().SelectMany(part => part.BaseList?.Types.Select(type => type.Type) ?? []);

    /// <summary>The name of a base type as written, without its namespace but with its number of type arguments.</summary>
    internal static string BaseName(TypeSyntax type) => type.DescendantNodesAndSelf(node => node is not TypeArgumentListSyntax).OfType<SimpleNameSyntax>().LastOrDefault() is { } name
        ? name.Identifier.ValueText + (name is GenericNameSyntax generic ? "`" + generic.TypeArgumentList.Arguments.Count : "") : "";

    private static string Header(SyntaxNode node) => node switch
    {
        TypeDeclarationSyntax type => Text(type.WithMembers(default)),
        EnumDeclarationSyntax type => Text(type.WithMembers(default)),
        _ => Text(node)
    };

    private static SyntaxNode[] MembersOf(SyntaxNode[] parts) => parts.SelectMany(part => part switch
    {
        TypeDeclarationSyntax type => type.Members,
        EnumDeclarationSyntax type => type.Members,
        _ => Enumerable.Empty<SyntaxNode>()
    }).ToArray();

    // What other code can bind to, without the code and values behind it.
    private static string Signature(SyntaxNode member, bool attributes)
    {
        if (!attributes && member is MemberDeclarationSyntax { AttributeLists.Count: > 0 } declaration)
        {
            member = declaration.WithAttributeLists(default);
        }

        return Text(member switch
        {
            MethodDeclarationSyntax method => WithoutBody(method).WithParameterList(method.ParameterList.ReplaceNodes(
                // Another default value binds the same call.
                method.ParameterList.Parameters.Select(parameter => parameter.Default).OfType<EqualsValueClauseSyntax>(),
                static (clause, _) => clause.WithValue(SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression)))),
            BasePropertyDeclarationSyntax property => property.RemoveNodes(property.DescendantNodes(node => node is not AttributeListSyntax)
                .Where(node => node is BlockSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax), SyntaxRemoveOptions.KeepNoTrivia)!,
            BaseFieldDeclarationSyntax field => field.ReplaceNodes(field.Declaration.Variables, static (_, variable) => variable.WithInitializer(null)),
            EnumMemberDeclarationSyntax value => value.WithEqualsValue(null),
            _ => member
        });
    }

    // An alias, possibly from a global using in another file, can give a hook any name. Only known attributes are safe.
    private static bool MayRunForEveryTest(SyntaxNode member)
    {
        if (member is not MethodDeclarationSyntax { AttributeLists.Count: > 0 } method)
        {
            return false;
        }

        var aliases = method.SyntaxTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Select(directive => directive.Alias?.Name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        return method.AttributeLists.SelectMany(list => list.Attributes).Any(attribute =>
        {
            var name = attribute.Name.DescendantTokens().Last(token => token.IsKind(SyntaxKind.IdentifierToken)).ValueText;
            return aliases.Contains(name) || (name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name) switch
            {
                // These hooks run for the tests of their own class, which counts as changed.
                "Before" or "After" => attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression.DescendantTokens().Last().ValueText is not ("Test" or "Class"),
                "Test" or "Arguments" or "MethodDataSource" or "ClassDataSource" or "MatrixDataSource" or "Category" or "Property" or "Skip" or "Retry" or
                    "Repeat" or "Timeout" or "NotInParallel" or "DependsOn" or "DisplayName" or "Explicit" or "Obsolete" or "MethodImpl" or "Pure" or
                    "EditorBrowsable" or "DebuggerStepThrough" or "ExcludeFromCodeCoverage" or "UnconditionalSuppressMessage" or "SuppressMessage" or
                    "RequiresUnreferencedCode" or "RequiresDynamicCode" or "GenerateAssertion" or "Fact" or "Theory" or "HttpGet" or "HttpPost" or "HttpPut" or
                    "HttpDelete" or "HttpPatch" or "Route" or "Authorize" or "AllowAnonymous" => false,
                _ => true
            };
        });
    }

    private static IEnumerable<string> UnqualifiedNames(SyntaxNode member) => member switch
    {
        EnumMemberDeclarationSyntax value => [value.Identifier.ValueText],
        ExtensionBlockDeclarationSyntax block => block.Members.SelectMany(DeclaredNames),
        MemberDeclarationSyntax declaration when declaration.Modifiers.Any(SyntaxKind.StaticKeyword) || declaration.Modifiers.Any(SyntaxKind.ConstKeyword) =>
            DeclaredNames(declaration),
        _ => []
    };

    private static IEnumerable<string> DeclaredNames(SyntaxNode member) => member switch
    {
        MethodDeclarationSyntax method => [method.Identifier.ValueText],
        PropertyDeclarationSyntax property => [property.Identifier.ValueText],
        EventDeclarationSyntax @event => [@event.Identifier.ValueText],
        BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
        _ => []
    };

    private void AddKeys(string type, SyntaxNode member)
    {
        var initializers = member is MemberDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.StaticKeyword) ? ".cctor" : ".initializers";
        IEnumerable<string> keys = member switch
        {
            MethodDeclarationSyntax method => [method.Identifier.ValueText],
            ConstructorDeclarationSyntax constructor => [constructor.Modifiers.Any(SyntaxKind.StaticKeyword) ? ".cctor" : ".ctor"],
            PropertyDeclarationSyntax or EventDeclarationSyntax => DeclaredNames(member)
                .SelectMany(name => (string[])[name, "get_" + name, "set_" + name, "add_" + name, "remove_" + name]).Append(initializers),
            BaseFieldDeclarationSyntax => DeclaredNames(member).Append(initializers),
            EnumMemberDeclarationSyntax => [],
            _ => ["*"]
        };
        Members.UnionWith(keys.Select(key => type + "::" + key));
    }

    // The namespace that contains the node, with the node itself when that is a namespace.
    private static string Scope(SyntaxNode node) =>
        string.Join(".", node.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(ns => Text(ns.Name).Replace(" ", "")));

    private static HashSet<Import> Imports(CompilationUnitSyntax unit) => unit.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
        .OfType<UsingDirectiveSyntax>().Where(directive => directive.GlobalKeyword.RawKind == 0)
        .Select(directive => new Import(Scope(directive),
            directive.Alias?.Name.Identifier.ValueText, directive.StaticKeyword.RawKind != 0, Text(directive.NamespaceOrType))).ToHashSet();

    /// <summary>
    /// Finds the code that a changed using directive binds differently, with the symbols of the current version.
    /// Returns the syntax nodes, or null when the directive cannot be judged.
    /// </summary>
    internal static List<SyntaxNode>? FindRebound(SemanticModel model, IReadOnlyCollection<Import> added, IReadOnlyCollection<Import> removed, CancellationToken token)
    {
        var result = new List<SyntaxNode>();
        var root = (CompilationUnitSyntax)model.SyntaxTree.GetRoot(token);
        var nodes = root.DescendantNodes(node => node is not UsingDirectiveSyntax).ToArray();
        foreach (var (import, isAdded) in added.Select(import => (import, true)).Concat(removed.Select(import => (import, false))))
        {
            if (import.Alias is { } alias)
            {
                // An attribute can leave out the suffix of an alias too.
                result.AddRange(nodes.OfType<SimpleNameSyntax>().Where(name => name.Identifier.ValueText == alias ||
                    name.Parent is AttributeSyntax && name.Identifier.ValueText + "Attribute" == alias));
                continue;
            }

            // An extern alias names another assembly.
            if (import.Name.Replace("global ::", "").Contains("::", StringComparison.Ordinal))
            {
                return null;
            }

            INamespaceOrTypeSymbol? target = import.IsStatic ? FindType(model, root, import, isAdded, token) : FindNamespace(model.Compilation, import);
            if (target == null)
            {
                if (isAdded || import.IsStatic)
                {
                    return null;
                }

                // The namespace is gone, and with it every type it had. Names reports those.
                continue;
            }

            if (target is INamespaceSymbol && IsImportedAnyway(model.Compilation, root, target.ToDisplayString(), token))
            {
                continue;
            }

            var types = target is INamespaceSymbol ? target.GetTypeMembers() : [(INamedTypeSymbol)target];
            var extensions = types.Where(type => type.IsStatic || type.MightContainExtensionMethods).SelectMany(Extensions).ToHashSet(StringComparer.Ordinal);
            if (extensions.Any(name => name.StartsWith("op_", StringComparison.Ordinal)))
            {
                return null;
            }

            var names = (import.IsStatic ? target.GetMembers().Where(member => member.IsStatic || member is INamedTypeSymbol) : target.GetMembers().OfType<INamedTypeSymbol>())
                .Select(member => member.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                if (node is SimpleNameSyntax name ? IsRebound(name) : extensions.Overlaps(ImplicitNames(node)))
                {
                    result.Add(node);
                }
            }

            bool IsRebound(SimpleNameSyntax name)
            {
                var text = name.Identifier.ValueText;
                var isMember = name.Parent is MemberAccessExpressionSyntax access && access.Name == name || name.Parent is MemberBindingExpressionSyntax;
                var isQualified = isMember || name.Parent is QualifiedNameSyntax qualified && qualified.Right == name || name.Parent is AliasQualifiedNameSyntax;
                if (isMember ? !extensions.Contains(text) : isQualified || !names.Contains(text) &&
                        !(names.Contains(text + "Attribute") && name.FirstAncestorOrSelf<AttributeSyntax>()?.Name.Contains(name) == true))
                {
                    return false;
                }

                var symbol = model.GetSymbolInfo(name, token).Symbol;
                symbol = symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol;
                if (symbol == null)
                {
                    return true;
                }

                // Members, locals and instance methods win over every import.
                var isExtension = symbol is IMethodSymbol { IsExtensionMethod: true } || symbol.ContainingType?.IsExtension == true;
                if (isMember ? !isExtension : !import.IsStatic && symbol is not (INamedTypeSymbol or INamespaceSymbol or IMethodSymbol { MethodKind: MethodKind.Constructor }) ||
                    symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol)
                {
                    return false;
                }

                var owner = symbol is INamedTypeSymbol && !import.IsStatic ? symbol : symbol.ContainingType;
                while (owner?.ContainingType is { } outer && (!import.IsStatic || ((INamedTypeSymbol)owner).IsExtension))
                {
                    owner = outer;
                }

                var isFromTarget = SymbolEqualityComparer.Default.Equals(import.IsStatic ? owner : owner?.ContainingNamespace, target) ||
                    target is INamespaceSymbol && owner?.ContainingNamespace?.ToDisplayString() == target.ToDisplayString();
                return isFromTarget == isAdded;
            }
        }

        return result;
    }

    private static IEnumerable<string> Extensions(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IMethodSymbol>().Where(method => method.IsExtensionMethod).Select(method => method.Name)
            .Concat(type.GetTypeMembers().Where(nested => nested.IsExtension).SelectMany(nested => nested.GetMembers()).Select(member => member.Name));

    // Extension methods that the compiler calls without a name in the source.
    private static string[] ImplicitNames(SyntaxNode node) => node switch
    {
        AwaitExpressionSyntax => ["GetAwaiter"],
        CommonForEachStatementSyntax => ["GetEnumerator", "GetAsyncEnumerator", "Deconstruct", "GetAwaiter"],
        UsingStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } => ["GetAwaiter"],
        SpreadElementSyntax => ["GetEnumerator"],
        InitializerExpressionSyntax or CollectionExpressionSyntax => ["Add"],
        FixedStatementSyntax => ["GetPinnableReference"],
        TupleExpressionSyntax or ParenthesizedVariableDesignationSyntax or PositionalPatternClauseSyntax => ["Deconstruct"],
        QueryExpressionSyntax => ["Select", "SelectMany", "Where", "Join", "GroupJoin", "GroupBy", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Cast"],
        _ => []
    };

    private static INamespaceSymbol? FindNamespace(Compilation compilation, Import import)
    {
        var scope = import.Scope.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var name = import.Name.Replace(" ", "");
        if (name.StartsWith("global::", StringComparison.Ordinal))
        {
            name = name["global::".Length..];
            scope = [];
        }

        for (var length = scope.Length; length >= 0; length--)
        {
            INamespaceSymbol? current = compilation.GlobalNamespace;
            foreach (var part in scope.Take(length).Concat(name.Split('.')))
            {
                current = current?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part.TrimStart('@'));
            }

            if (current != null)
            {
                return current;
            }
        }

        return null;
    }

    private static INamedTypeSymbol? FindType(SemanticModel model, CompilationUnitSyntax root, Import import, bool isAdded, CancellationToken token) => isAdded
        ? root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(directive => directive.StaticKeyword.RawKind != 0 && Text(directive.NamespaceOrType) == import.Name)
            .Select(directive => model.GetSymbolInfo(directive.NamespaceOrType, token).Symbol).OfType<INamedTypeSymbol>().FirstOrDefault()
        : model.Compilation.GetTypeByMetadataName(import.Name.Replace(" ", "").Replace("global::", ""));

    // Through a global using, or because every declaration is inside the namespace.
    private static bool IsImportedAnyway(Compilation compilation, CompilationUnitSyntax root, string name, CancellationToken token) =>
        compilation.SyntaxTrees.Select(tree => tree.GetRoot(token)).OfType<CompilationUnitSyntax>().SelectMany(unit => unit.Usings)
            .Any(directive => directive.GlobalKeyword.RawKind != 0 && directive.Alias == null && directive.StaticKeyword.RawKind == 0 &&
                Text(directive.NamespaceOrType).Replace(" ", "").Replace("global::", "") == name) ||
        root.DescendantNodes().Where(IsType).All(type => Key(type).StartsWith(name + ".", StringComparison.Ordinal) &&
            type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any());
}
