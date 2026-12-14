using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TUnit.Cli;

// Use a symbol only for a body edit. Signatures, directives, added/deleted methods,
// ambiguous bindings and unsupported languages retain the enclosing project selection.
internal sealed class SourceImpact
{
    public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _calls = [];
    private readonly HashSet<string> _uncertain = [];
    public bool Precise { get; private set; }

    internal static async Task<SourceImpact> ReadAsync(Repository repository, string[]? changes = null)
    {
        var impact = new SourceImpact();
        changes ??= repository.Changes;
        if (changes.Length == 0 || changes.Any(f => !f.EndsWith(".cs", StringComparison.Ordinal) || !File.Exists(f)))
        {
            return impact;
        }

        foreach (var file in changes)
        {
            string original;
            try
            {
                original = await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{file}");
            }
            catch (InvalidOperationException)
            {
                return impact;
            }

            if (!impact.Compare(original, await File.ReadAllTextAsync(file)))
            {
                return new SourceImpact();
            }
        }

        impact.Precise = impact.Changed.Count > 0;
        return impact;
    }

    internal bool Compare(string before, string after)
    {
        var oldRoot = CSharpSyntaxTree.ParseText(before).GetRoot();
        var root = CSharpSyntaxTree.ParseText(after).GetRoot();
        if (root.DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.TypeParameterList != null) ||
            root.ContainsDiagnostics || oldRoot.ContainsDiagnostics || UnsupportedDirectives(root) || UnsupportedDirectives(oldRoot))
        {
            return false;
        }

        var oldMethods = oldRoot.DescendantNodes().OfType<MethodDeclarationSyntax>().ToArray();
        var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>().ToArray();
        static bool UnsupportedDirectives(SyntaxNode node) => node.ContainsDirectives &&
            node.DescendantTrivia().Any(trivia => trivia.IsDirective &&
                !trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) && !trivia.IsKind(SyntaxKind.NullableDirectiveTrivia));

        static SyntaxNode WithoutBodies(SyntaxNode node, MethodDeclarationSyntax[] declarations) =>
            node.ReplaceNodes(declarations, static (_, method) =>
                method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(default));

        if (oldMethods.Length != methods.Length ||
            !SyntaxFactory.AreEquivalent(WithoutBodies(oldRoot, oldMethods), WithoutBodies(root, methods)))
        {
            return false;
        }

        for (var i = 0; i < methods.Length; i++)
        {
            if (!SyntaxFactory.AreEquivalent(oldMethods[i], methods[i]))
            {
                var method = methods[i];
                var containers = method.Ancestors().Reverse().Select(n => n switch
                {
                    BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
                    TypeDeclarationSyntax type => type.Identifier.ValueText,
                    _ => null
                }).Where(n => n != null);
                Changed.Add(string.Join(".", containers) + "::" + method.Identifier.ValueText);
            }
        }

        return true;
    }

    private readonly HashSet<string> _shared = new(StringComparer.OrdinalIgnoreCase);
    internal bool HasSharedSetup(ProjectInfo project) => project.Assemblies.Overlaps(_shared);

    internal sealed record CallIndex(Dictionary<string, HashSet<string>> Calls, HashSet<string> Uncertain,
        HashSet<string> Shared);

    internal CallIndex Snapshot() => new(_calls, _uncertain, _shared);

    internal void Merge(CallIndex index)
    {
        foreach (var (key, targets) in index.Calls)
        {
            Calls(key).UnionWith(targets);
        }

        _uncertain.UnionWith(index.Uncertain);
        _shared.UnionWith(index.Shared);
    }

    private HashSet<string> Calls(string key)
    {
        if (!_calls.TryGetValue(key, out var calls))
        {
            _calls.Add(key, calls = []);
        }

        return calls;
    }

    private static bool SharedAttribute(INamedTypeSymbol? attribute)
    {
        // These built-in declarations only populate metadata. In particular, Impact
        // links inherit the discovery callback from PropertyAttribute.
        if (attribute?.ContainingNamespace.ToDisplayString() == "TUnit.Core" &&
            attribute.Name is "TestAttribute" or "CoversAttribute" or "CoversProjectAttribute" or "CoversFilesAttribute"
                or "CoversResourceAttribute" or "CoversComponentAttribute" or "AlwaysRunAttribute" or "PropertyAttribute")
        {
            return false;
        }

        for (var current = attribute; current != null; current = current.BaseType)
        {
            if (current.ContainingNamespace.ToDisplayString() == "TUnit.Core" &&
                current.Name is "BeforeAttribute" or "AfterAttribute" or "BeforeEveryAttribute" or "AfterEveryAttribute"
                    or "DependsOnAttribute" or "ClassConstructorAttribute" or "ClassDataSourceAttribute" or "MethodDataSourceAttribute")
            {
                return true;
            }

            if (current.AllInterfaces.Any(i => i.ContainingNamespace.ToDisplayString().StartsWith("TUnit.Core", StringComparison.Ordinal)
                && (i.Name is "IDataSourceAttribute" or "IClassConstructor" || i.Name.EndsWith("EventReceiver", StringComparison.Ordinal))))
            {
                return true;
            }
        }

        return false;
    }

    internal void Index(SemanticModel model, CancellationToken token = default)
    {
        var root = model.SyntaxTree.GetRoot(token);
        // Resolve aliases, inherited attributes and custom data sources with the
        // same compilation as the tests. Generated syntax trees participate too.
        var assembly = model.Compilation.AssemblyName!;
        if (!_shared.Contains(assembly) && root.DescendantNodes().OfType<AttributeSyntax>().Any(a =>
            SharedAttribute(model.GetTypeInfo(a, token).Type as INamedTypeSymbol)))
        {
            _shared.Add(assembly);
        }

        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration, token) is not INamedTypeSymbol owner)
            {
                continue;
            }

            var prefix = owner.OriginalDefinition.ToDisplayString() + "::";
            foreach (var constructor in owner.InstanceConstructors)
            {
                // Instantiating a type can run its static constructor, even when
                // the compiler supplies the instance constructor.
                Calls(Key(constructor)).Add(prefix + ".cctor");
                Calls(prefix + ".cctor");
                Calls(Key(constructor)).Add(prefix + ".initializers");
                Calls(prefix + ".initializers");
                if (owner.BaseType is { SpecialType: not SpecialType.System_Object })
                {
                    _uncertain.Add(Key(constructor));
                }
            }

            if (owner.GetMembers().OfType<IMethodSymbol>().Any(m => m.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString() == "TUnit.Core.TestAttribute")) &&
                (owner.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared) ||
                 owner.StaticConstructors.Any(c => !c.IsImplicitlyDeclared) ||
                 owner.BaseType is { SpecialType: not SpecialType.System_Object } ||
                 owner.AllInterfaces.Length != 0 || owner.GetMembers().Any(m => m is IFieldSymbol { IsConst: false, IsImplicitlyDeclared: false } ||
                     m is IPropertySymbol { IsImplicitlyDeclared: false })))
            {
                _shared.Add(assembly);
            }
        }

        foreach (var member in root.DescendantNodes().Where(m => m is BaseMethodDeclarationSyntax
                     or BasePropertyDeclarationSyntax or AccessorDeclarationSyntax
                     or VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax, Initializer: not null }))
        {
            token.ThrowIfCancellationRequested();
            if (model.GetDeclaredSymbol(member, token) is not { ContainingType: { } type } symbol)
            {
                continue;
            }

            var key = Key(symbol);
            var calls = Calls(key);
            var ownerKey = type.OriginalDefinition.ToDisplayString() + "::";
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

            foreach (var expression in member.DescendantNodes(n => n is not AttributeListSyntax).OfType<ExpressionSyntax>())
            {
                // GetSymbolInfo returns the source expression's symbol, omitting
                // user-defined conversions inserted by the compiler.
                if (model.GetConversion(expression, token).MethodSymbol is { } conversion)
                {
                    if (conversion.Locations.Any(l => l.IsInSource))
                    {
                        calls.Add(Key(conversion));
                    }
                    else
                    {
                        _uncertain.Add(key);
                    }
                }

                // Each collection element implicitly calls Add, including multi-argument elements.
                if (expression.Parent is InitializerExpressionSyntax initializer &&
                    initializer.IsKind(SyntaxKind.CollectionInitializerExpression))
                {
                    Track(model.GetCollectionInitializerSymbolInfo(expression, token).Symbol, true);
                }

                if (expression is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or
                    IdentifierNameSyntax or ElementAccessExpressionSyntax or BinaryExpressionSyntax or
                    PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax))
                {
                    continue;
                }

                Track(model.GetSymbolInfo(expression, token).Symbol,
                    expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax);
            }

            void Track(ISymbol? referenced, bool requiresBinding)
            {
                if (referenced is IMethodSymbol { ReducedFrom: { } extension })
                {
                    referenced = extension;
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
                    _uncertain.Add(key);
                }
            }
        }

        static string Key(ISymbol symbol) => symbol.ContainingType.OriginalDefinition.ToDisplayString() + "::" + MemberName(symbol.Name);
    }

    // Explicit interface implementations include the interface in metadata.
    // Match the simple identifier used by Compare, preserving .ctor and .cctor.
    internal static string MemberName(string name)
    {
        var separator = name.LastIndexOf('.');
        return separator > 0 ? name[(separator + 1)..] : name;
    }

    public bool? ReachesChange(string method)
    {
        if (_calls.Count == 0)
        {
            return null;
        }

        var seen = new HashSet<string>();
        var pending = new Stack<string>();
        pending.Push(method);
        var unknown = false;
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
                unknown = true;
            }

            if (calls != null)
            {
                foreach (var call in calls)
                {
                    pending.Push(call);
                }
            }
        }

        return unknown ? null : false;
    }
}
