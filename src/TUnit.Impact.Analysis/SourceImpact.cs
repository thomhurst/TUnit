using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TUnit.ImpactAnalysis;

// Use symbols for body edits and for added or removed members and types. Signature edits,
// directives, generic types, risky removals and unsupported languages retain the enclosing
// project selection.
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
    // A type added or removed in another file can change how an unchanged name binds.
    private readonly HashSet<string> _changedTypeNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _referencedNames = new(StringComparer.Ordinal);
    private bool? _mayRebind;
    // Full paths of projects without a complete index. Their dependents keep project-level selection.
    internal HashSet<string> Unresolved { get; } = new(Repository.PathsComparer);
    // The last names of expressions that an edit removed. The index of the current sources cannot bind them.
    private readonly HashSet<string> _removedReferences = new(StringComparer.Ordinal);
    private HashSet<string>? _staticNames;
    // Only with --reachable.
    internal Reachability? Reach { get; set; }

    /// <summary>
    /// Whether <see cref="Reach"/> can judge the change. It needs every changed member in the index, except removed
    /// ones. A change that uses static mutable state can affect tests that never run it.
    /// </summary>
    internal bool CanFollowTests => Reach != null && Precise &&
        !_removedReferences.Overlaps(_staticNames ??= _static.Where(key => !key.StartsWith("type:", StringComparison.Ordinal))
            .Select(key => key[(TypeOf(key).Length + 2)..]).ToHashSet(StringComparer.Ordinal)) && Changed.All(key =>
        (Reach.Contains(key) || _removedNames.Contains(key[(TypeOf(key).Length + 2)..])) && !_static.Contains("type:" + TypeOf(key)) &&
        (!_calls.TryGetValue(key, out var calls) || !calls.Overlaps(_static)));

    public bool Precise => Changed.Count > 0 && !(_mayRebind ??=
        _removedNames.Overlaps(_extensionNames) || _changedTypeNames.Overlaps(_referencedNames));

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

    internal static async Task<SourceImpact> ReadAsync(Repository repository, string[]? changes = null)
    {
        var impact = new SourceImpact();
        changes ??= repository.Changes;
        if (changes.Length == 0 || changes.Any(f => !f.EndsWith(".cs", StringComparison.Ordinal)))
        {
            return impact;
        }

        HashSet<string> existing;
        try
        {
            existing = (await Repository.GitAsync(repository.Root, ["ls-tree", "-z", "--name-only", repository.MergeBase, "--", .. changes]))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        }
        catch (InvalidOperationException)
        {
            return impact;
        }

        foreach (var file in changes)
        {
            string? original = null;
            if (existing.Contains(file))
            {
                try
                {
                    original = await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{file}");
                }
                catch (InvalidOperationException)
                {
                    return new SourceImpact();
                }
            }

            var current = File.Exists(file) ? await File.ReadAllTextAsync(file) : null;
            if (original == null && current == null || !impact.Compare(original, current))
            {
                return new SourceImpact();
            }
        }

        return impact;
    }

    /// <summary>
    /// Records edited, added and removed methods between two versions of a file. A missing version
    /// is an added or deleted file. Returns false when the difference reaches outside those members.
    /// </summary>
    internal bool Compare(string? before, string? after)
    {
        var oldRoot = CSharpSyntaxTree.ParseText(before ?? "").GetRoot();
        var root = CSharpSyntaxTree.ParseText(after ?? "").GetRoot();
        if (root.DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.TypeParameterList != null) ||
            oldRoot.DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.TypeParameterList != null) ||
            root.ContainsDiagnostics || oldRoot.ContainsDiagnostics || UnsupportedDirectives(root) || UnsupportedDirectives(oldRoot))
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
        if (before != null && after != null && !SyntaxFactory.AreEquivalent(oldShape, shape))
        {
            return false;
        }

        foreach (var (identity, method) in matched)
        {
            if (!SyntaxFactory.AreEquivalent(oldMethods[identity], method))
            {
                Record(method);
                RecordRemoved(oldMethods[identity], method);
            }
        }

        _mayRebind = null;
        foreach (var type in addedTypes.Concat(removedTypes))
        {
            _changedTypeNames.Add(type.Identifier.ValueText);
        }

        foreach (var method in removed)
        {
            _removedNames.Add(method.Identifier.ValueText);
            Record(method);
            RecordRemoved(method, null);
        }

        foreach (var method in added)
        {
            Record(method);
        }

        return true;

        void Record(MethodDeclarationSyntax method) =>
            Changed.Add(Containers(method) + "::" + method.Identifier.ValueText);

        // Compare whole expressions: A.Value can disappear while B.Value stays.
        void RecordRemoved(MethodDeclarationSyntax old, MethodDeclarationSyntax? current)
        {
            var kept = current == null ? [] : References(current).Select(name => name.Text).ToHashSet(StringComparer.Ordinal);
            _removedReferences.UnionWith(References(old).Where(name => !kept.Contains(name.Text)).Select(name => name.Name));
        }

        static IEnumerable<(string Text, string Name)> References(MethodDeclarationSyntax method) =>
            method.DescendantNodes().OfType<IdentifierNameSyntax>().Select(name =>
                ((name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access.WithoutTrivia() : (SyntaxNode)name).ToString(),
                    name.Identifier.ValueText));

        static bool UnsupportedDirectives(SyntaxNode node) => node.ContainsDirectives &&
            node.DescendantTrivia().Any(trivia => trivia.IsDirective &&
                !trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) && !trivia.IsKind(SyntaxKind.NullableDirectiveTrivia));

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

            // Disposal, enumeration and awaiters can invoke user code without
            // a corresponding explicit invocation in the syntax tree.
            if (member.DescendantNodes().Any(n => n is UsingStatementSyntax or CommonForEachStatementSyntax
                or AwaitExpressionSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }))
            {
                _uncertain.Add(key);
            }

            foreach (var node in member.DescendantNodes(n => n is not AttributeListSyntax))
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

    // Syntax ValueText and reflection manifest names omit C# keyword escapes.
    internal static readonly SymbolDisplayFormat KeyFormat = SymbolDisplayFormat.CSharpErrorMessageFormat
        .RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    internal static string Key(ISymbol symbol) => symbol.ContainingType.OriginalDefinition.ToDisplayString(KeyFormat) + "::" + MemberName(symbol.Name);

    private static string TypeOf(string key) => key[..Math.Max(0, key.IndexOf("::", StringComparison.Ordinal))];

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
    internal bool SetupMayReachChange(ProjectInfo project, bool confined = true,
        IReadOnlyDictionary<string, ProjectInfo>? projects = null)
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
            return _calls.Keys.Any(key => !key.StartsWith("TUnit.Generated.", StringComparison.Ordinal) &&
                    tainted.Contains(key) && Declared(key)) ||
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
