using System.Runtime.CompilerServices;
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

    /// <summary>
    /// A base type that a type no longer lists. <see cref="Scopes"/> are the places where the compiler looks for
    /// <see cref="Name"/>, in its order: the namespaces that each one can find it in, and whether it imports namespaces, which
    /// code outside the repository can declare types in. Each namespace is a list of the namespaces that its name can mean, most
    /// specific first: a using directive inside a namespace block means the first of them that exists. Without scopes, the syntax
    /// cannot tell which type it was. The compilation of the project resolves the name in these scopes into <see cref="Resolved"/>.
    /// </summary>
    /// <param name="Resolved">The type of the repository that the compiler finds, by its metadata name. Null until then.</param>
    internal sealed record RemovedBase(string Name, IReadOnlyList<(string[][] Namespaces, bool Imported)> Scopes, string? Resolved = null)
    {
        internal static readonly RemovedBase Unknown = new("", []);

        /// <summary>The type that no longer lists the base, and the base as written, when known. Only for messages.</summary>
        internal string? Owner { get; init; }

        /// <inheritdoc cref="Owner"/>
        internal string? Written { get; init; }

        /// <summary>
        /// For a nested type, the types around it, innermost first. The compiler looks for the base in each of them and their
        /// bases before it looks in <see cref="Scopes"/>.
        /// </summary>
        internal IReadOnlyList<Container> Containers { get; init; } = [];

        /// <summary>Whether nothing tells which type the base was.</summary>
        internal bool IsUnknown => Scopes.Count == 0 && Resolved == null;

        /// <summary>This base, when nothing tells which type it was.</summary>
        internal RemovedBase AsUnknown() => this with { Scopes = [], Resolved = null, Containers = [] };

        /// <summary>The namespaces of a scope that this cannot list, such as one with a static import. The base is then unknown.</summary>
        internal static readonly string[][] Unresolvable = [[]];
    }

    /// <summary>A type around a nested type, as the merge base declared it.</summary>
    /// <param name="MetadataName">Its name for <see cref="Compilation.GetTypeByMetadataName"/>.</param>
    /// <param name="Nested">The types that the merge base declared in it, with the number of their type parameters, as in Name`1.</param>
    /// <param name="TypeParameters">The names of its type parameters.</param>
    internal sealed record Container(string MetadataName, IReadOnlySet<string> Nested, IReadOnlySet<string> TypeParameters);

    internal HashSet<string> Types { get; } = new(StringComparer.Ordinal);
    // Types whose member list changed without changing the type's own header or layout (#8198, #8199).
    internal HashSet<string> MembersChanged { get; } = new(StringComparer.Ordinal);
    // Interfaces that gained a member. Affects implementers of the interface (#8199).
    internal HashSet<string> InterfaceMembersAdded { get; } = new(StringComparer.Ordinal);
    // Specific members changed or added in a member-level edit (without marking the whole type in Types).
    internal HashSet<string> ChangedMembers { get; } = new(StringComparer.Ordinal);
    // Methods whose declaration changed while the type keeps one of that name, by name, with their types (#8324).
    internal Dictionary<string, HashSet<string>> Redeclared { get; } = new(StringComparer.Ordinal);
    // Whether an existing type is gone or has other bases, attributes or modifiers.
    internal bool ChangesHeaders { get; private set; }
    // Methods whose body is the only change in their type.
    internal List<(MethodDeclarationSyntax Before, MethodDeclarationSyntax After)> Bodies { get; } = [];
    // Top-level statements that changed between two versions of an executable entry point file (#8207).
    internal (GlobalStatementSyntax[] Before, GlobalStatementSyntax[] After)? TopLevelStatements { get; private set; }
    // Changed members of the changed types. "Type::*" means every member.
    internal HashSet<string> Members { get; } = new(StringComparer.Ordinal);
    // Names that unchanged code elsewhere can bind differently now.
    internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);
    // Those of the names that only static members other than extension methods have, with the metadata names of their types. Such
    // a member only binds through its type: by a name of the type or of a type derived from it, inside one of those, or through a
    // using static directive or an alias, which name the type too.
    internal Dictionary<string, HashSet<string>> Scopes { get; } = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unscoped = new(StringComparer.Ordinal);
    // Each changed or removed member, with the current members of the same signature.
    internal List<(SyntaxNode Before, SyntaxNode[] After)> Edits { get; } = [];
    // The base types that a type no longer lists, including those of a removed type.
    internal List<RemovedBase> RemovedBases { get; } = [];
    // Attributes of changed or removed members, as written. A global using alias in another file can make one of them a hook.
    internal HashSet<string> Attributes { get; } = new(StringComparer.Ordinal);
    // The simple names that removed bases start with. A global using alias in another file can stand for one of them.
    internal HashSet<string> BaseNames { get; } = new(StringComparer.Ordinal);
    // Why the versions cannot be compared, when Compare returns null.
    private string? _reason;
    // Types that only the new version has, and base types that the edit added, as the type and each name that the base is written
    // with. Another file can declare more of a partial type, so these leave it out.
    internal HashSet<string> AddedTypes { get; } = new(StringComparer.Ordinal);
    internal HashSet<(string Type, string Base)> AddedBases { get; } = [];
    internal List<Import> AddedImports { get; } = [];
    internal List<Import> RemovedImports { get; } = [];

    /// <summary>Returns null, and why, when the difference can reach code that names none of the changed types.</summary>
    internal static TypeChanges? Compare(CompilationUnitSyntax before, CompilationUnitSyntax after) => Compare(before, after, out _);

    /// <inheritdoc cref="Compare(CompilationUnitSyntax, CompilationUnitSyntax)"/>
    internal static TypeChanges? Compare(CompilationUnitSyntax before, CompilationUnitSyntax after, out string? reason)
    {
        var beforeGlobals = before.Members.OfType<GlobalStatementSyntax>().ToArray();
        var afterGlobals = after.Members.OfType<GlobalStatementSyntax>().ToArray();
        reason = !Same(before.AttributeLists, after.AttributeLists) ? "an assembly or module attribute changed"
            : !Same(before.Externs, after.Externs) ? "an extern alias changed"
            : !Same(GlobalUsings(before), GlobalUsings(after)) ? "a global using directive changed"
            : (beforeGlobals.Length == 0) != (afterGlobals.Length == 0) ? "top-level statements were added or removed"
            : null;
        if (reason != null)
        {
            return null;
        }

        var result = new TypeChanges();
        if (beforeGlobals.Length > 0 && !Same(beforeGlobals, afterGlobals))
        {
            result.TopLevelStatements = (beforeGlobals, afterGlobals);
        }

        var oldTypes = Declarations(before);
        var types = Declarations(after);
        foreach (var (key, parts) in oldTypes)
        {
            if (!result.Add(key, parts, types.GetValueOrDefault(key) ?? []))
            {
                reason = result._reason;
                return null;
            }
        }

        foreach (var (key, parts) in types.Where(pair => !oldTypes.ContainsKey(pair.Key)))
        {
            if (!result.Add(key, [], parts))
            {
                reason = result._reason;
                return null;
            }
        }

        // Imports of an added or deleted file only affect its own types and top-level statements, which all count as changed.
        if ((oldTypes.Count > 0 || beforeGlobals.Length > 0) && (types.Count > 0 || afterGlobals.Length > 0))
        {
            // Nothing tells which block of a repeated namespace lost or gained a directive.
            if ((HasRepeatedNamespace(before) || HasRepeatedNamespace(after)) && !Same(Usings(before), Usings(after)))
            {
                reason = "a using directive changed in a file that declares one namespace more than once";
                return null;
            }

            var oldImports = Imports(before);
            var imports = Imports(after);
            result.AddedImports.AddRange(imports.Except(oldImports));
            result.RemovedImports.AddRange(oldImports.Except(imports));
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

        var headerUnchanged = before.Length > 0 && after.Length > 0 &&
            old.Select(Header).SequenceEqual(current.Select(Header), StringComparer.Ordinal);
        ChangesHeaders |= before.Length > 0 && !headerUnchanged;
        var oldMembers = MembersOf(old);
        var members = MembersOf(current);
        var texts = members.Select(Text).ToHashSet(StringComparer.Ordinal);
        var oldTexts = oldMembers.Select(Text).ToHashSet(StringComparer.Ordinal);
        var removedOrEdited = oldMembers.Where(member => !texts.Contains(Text(member))).ToArray();
        var addedOrEdited = members.Where(member => !oldTexts.Contains(Text(member))).ToArray();

        // Pair methods whose only difference is their body so a type that both edits a method body
        // and adds a new member can still be narrowed at member level (#8198, #8199).
        var bodyOld = new HashSet<SyntaxNode>();
        var bodyNew = new HashSet<SyntaxNode>();
        var bodyPairs = new List<(MethodDeclarationSyntax Before, MethodDeclarationSyntax After)>();
        if (headerUnchanged && removedOrEdited.Length > 0 && addedOrEdited.Length > 0)
        {
            // Map original (with nested types / namespace) method nodes for matched body edits.
            var origOldMethods = before.SelectMany(Methods).GroupBy(m => Text(WithoutBody(m)), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
            var origNewMethods = after.SelectMany(Methods).GroupBy(m => Text(WithoutBody(m)), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
            var newByHeader = addedOrEdited.OfType<MethodDeclarationSyntax>()
                .GroupBy(m => Text(WithoutBody(m)), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
            foreach (var oldGroup in removedOrEdited.OfType<MethodDeclarationSyntax>().GroupBy(m => Text(WithoutBody(m)), StringComparer.Ordinal))
            {
                if (oldGroup.Count() == 1 && newByHeader.TryGetValue(oldGroup.Key, out var newMatches) && newMatches.Length == 1 &&
                    origOldMethods.TryGetValue(oldGroup.Key, out var origOld) && origOld.Length == 1 &&
                    origNewMethods.TryGetValue(oldGroup.Key, out var origNew) && origNew.Length == 1)
                {
                    bodyOld.Add(oldGroup.First());
                    bodyNew.Add(newMatches[0]);
                    bodyPairs.Add((origOld[0], origNew[0]));
                }
            }
        }

        var trulyOld = removedOrEdited.Where(m => !bodyOld.Contains(m)).ToArray();
        var trulyNew = addedOrEdited.Where(m => !bodyNew.Contains(m)).ToArray();

        var isInterface = headerUnchanged && after.All(part => part is InterfaceDeclarationSyntax);
        var isClassStructRecord = headerUnchanged && after.All(part => part is ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax);
        var isLayoutSensitive = isClassStructRecord && after.Any(IsLayoutSensitive);
        // Initializers run in declaration order, and a struct lays out its fields in it, so moving a retained member changes the type.
        var retainedInOrder = oldMembers.Select(Text).Where(texts.Contains)
            .SequenceEqual(members.Select(Text).Where(oldTexts.Contains), StringComparer.Ordinal);
        var canNarrowInterface = isInterface &&
            retainedInOrder &&
            trulyOld.All(IsNarrowableInterfaceMember) &&
            trulyNew.All(IsNarrowableInterfaceMember);
        var redeclared = isClassStructRecord ? Redeclarations(trulyOld, trulyNew) : [];
        var canNarrowAdditive = isClassStructRecord &&
            trulyOld.All(redeclared.ContainsKey) &&
            retainedInOrder &&
            trulyNew.All(m => IsNarrowableAddedMember(m, isLayoutSensitive));
        var memberLevelOnly = canNarrowInterface || canNarrowAdditive;

        if (!memberLevelOnly)
        {
            Types.Add(key);
        }
        else
        {
            MembersChanged.Add(key);
            Bodies.AddRange(bodyPairs);
        }

        if (before.Length == 0 || after.Length == 0)
        {
            // A name can bind to an added type, or to another type of that name after a removal.
            AddName(Name(before.Concat(after).First()));
            Members.Add(key + "::*");
        }

        // Entity Framework finds these by their interface, so no remaining code names a removed one.
        var bases = string.Join(" ", current.OfType<BaseTypeDeclarationSyntax>().Select(type => type.BaseList == null ? "" : Text(type.BaseList)));
        if (old.OfType<BaseTypeDeclarationSyntax>().Any(type => type.BaseList != null && Text(type.BaseList) is var list &&
                list.Contains("IEntityTypeConfiguration", StringComparison.Ordinal) && !bases.Contains(list, StringComparison.Ordinal)))
        {
            _reason = $"{key} no longer implements IEntityTypeConfiguration, which Entity Framework finds without a call";
            return false;
        }

        // One of these can have had that interface.
        var currentBases = Bases(current).Select(Text).ToHashSet(StringComparer.Ordinal);
        var oldBases = Bases(old).Select(Text).ToHashSet(StringComparer.Ordinal);
        if (!after.OfType<BaseTypeDeclarationSyntax>().Any(type => type.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            var kept = Bases(current).Where(type => oldBases.Contains(Text(type))).SelectMany(WrittenNames).ToHashSet(StringComparer.Ordinal);
            AddedBases.UnionWith(Bases(current).SelectMany(WrittenNames).Where(name => !kept.Contains(name)).Select(name => (key, name)));
            if (before.Length == 0)
            {
                AddedTypes.Add(key);
            }
        }

        // Each partial declaration has the imports of its own block.
        foreach (var (declaration, type) in before.Zip(old).SelectMany(pair => Bases([pair.Second]).Select(type => (pair.First, type)))
                     .Where(pair => !currentBases.Contains(Text(pair.type))))
        {
            RemovedBases.Add(Removed(declaration, type));
            if (type.DescendantNodesAndSelf(node => node is not TypeArgumentListSyntax).OfType<SimpleNameSyntax>().FirstOrDefault() is { } first)
            {
                BaseNames.Add(first.Identifier.ValueText);
            }
        }

        if (!old.Select(Header).SequenceEqual(current.Select(Header), StringComparer.Ordinal))
        {
            Members.Add(key + "::*");
        }

        // Members come from copies without nested types, which lose the using directives of the file.
        HashSet<string>? aliases = null;
        var signatures = members.Select(member => Signature(member, true)).ToHashSet(StringComparer.Ordinal);
        var names = members.ToLookup(member => Signature(member, false), StringComparer.Ordinal);
        foreach (var member in memberLevelOnly ? trulyOld : removedOrEdited)
        {
            var isRedeclared = memberLevelOnly && redeclared.ContainsKey(member);
            // An unchanged sibling must not hide a reference that this member lost.
            Edits.Add((member, isRedeclared ? [redeclared[member]] : names[Signature(member, false)].ToArray()));
            if (memberLevelOnly)
            {
                AddMemberLevelKeys(key, member);
            }
            else
            {
                AddKeys(key, member);
            }

            // Nothing that remains leads to a hook that is gone. An implicit conversion can change the overload
            // of a call that never names the type.
            if (!signatures.Contains(Signature(member, true)))
            {
                if (MayRunForEveryTest(member, aliases ??= Aliases(before[0])) is { } hook)
                {
                    _reason = $"{key}::{DeclaredNames(member).FirstOrDefault() ?? "member"} has an attribute that may be a hook ({hook})";
                    return false;
                }

                if (member is ConversionOperatorDeclarationSyntax { ImplicitOrExplicitKeyword.RawKind: (int)SyntaxKind.ImplicitKeyword })
                {
                    _reason = $"an implicit conversion of {key} changed, which calls that never name the type can use";
                    return false;
                }
            }

            // A call that ran it either calls the method of that name that the type still has, or binds to another type now, which the
            // index of the call tells.
            if (isRedeclared)
            {
                var name = ((MethodDeclarationSyntax)member).Identifier.ValueText;
                if (!Redeclared.TryGetValue(name, out var types))
                {
                    Redeclared.Add(name, types = new(StringComparer.Ordinal));
                }

                types.Add(key);
                continue;
            }

            // using static and extension lookup reach these without the type. No other type can bind to a private member,
            // and the code of this type and of the types nested in it counts as changed.
            if (!names.Contains(Signature(member, false)))
            {
                if (IsPrivate(member) && after.Concat(before).All(part => !((MemberDeclarationSyntax)part).Modifiers.Any(SyntaxKind.PartialKeyword)))
                {
                    NestedTypes.UnionWith(before.Concat(after).SelectMany(part => part.DescendantNodes().Where(IsType)).Select(Key));
                }
                else if (IsScoped(member, before.Concat(after).First()))
                {
                    foreach (var name in UnqualifiedNames(member))
                    {
                        AddName(name, MetadataName(before.Concat(after).First()));
                    }
                }
                else
                {
                    foreach (var name in UnqualifiedNames(member))
                    {
                        AddName(name);
                    }
                }
            }
        }

        if (canNarrowInterface && trulyNew.Length > 0)
        {
            var oldMemberNames = oldMembers.SelectMany(DeclaredNames).ToHashSet(StringComparer.Ordinal);
            var oldCounts = oldMembers.SelectMany(DeclaredNames).GroupBy(n => n, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var newCounts = members.SelectMany(DeclaredNames).GroupBy(n => n, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            if (trulyNew.SelectMany(DeclaredNames).Any(n => !oldMemberNames.Contains(n) || newCounts.GetValueOrDefault(n) > oldCounts.GetValueOrDefault(n)))
            {
                InterfaceMembersAdded.Add(key);
            }
        }

        foreach (var member in memberLevelOnly ? trulyNew : addedOrEdited)
        {
            if (memberLevelOnly)
            {
                AddMemberLevelKeys(key, member);
            }
            else
            {
                AddKeys(key, member);
            }
        }

        return true;
    }

    // The methods that only changed their declaration, with the current one. Left out are those whose declaration matters to code that
    // does not call them by name: overrides and what they override, extension methods, methods that C# calls and changed attributes.
    private static Dictionary<SyntaxNode, SyntaxNode> Redeclarations(SyntaxNode[] old, SyntaxNode[] current)
    {
        var after = current.OfType<MethodDeclarationSyntax>().ToLookup(method => method.Identifier.ValueText, StringComparer.Ordinal);
        return old.OfType<MethodDeclarationSyntax>().GroupBy(method => method.Identifier.ValueText, StringComparer.Ordinal)
            // With several, nothing tells which one became which.
            .Where(group => group.Count() == 1 && after[group.Key].Count() == 1 && CallsByName(group.Single()) && CallsByName(after[group.Key].Single()) &&
                Attributes(group.Single()).SequenceEqual(Attributes(after[group.Key].Single()), StringComparer.Ordinal))
            .ToDictionary(group => (SyntaxNode)group.Single(), group => (SyntaxNode)after[group.Key].Single());

        static bool CallsByName(MethodDeclarationSyntax method) => method.ExplicitInterfaceSpecifier == null &&
            !method.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.VirtualKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.OverrideKeyword or
                SyntaxKind.NewKeyword or SyntaxKind.PartialKeyword or SyntaxKind.ExternKeyword) &&
            method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) != true &&
            // A record writes the second one itself when the type has none that fits.
            !SourceImpact.PatternMembers.Contains(method.Identifier.ValueText) && method.Identifier.ValueText != "PrintMembers";

        static IEnumerable<string> Attributes(MethodDeclarationSyntax method) => WithoutBody(method).DescendantNodes().OfType<AttributeListSyntax>().Select(Text);
    }

    /// <summary>
    /// Whether the compiler writes types for a method, such as for its lambdas or as an iterator, or null when an edit of its body can
    /// change which ones. It does not see those for a params span, whose need depends on the types in the call, or for a dynamic value
    /// that another file declares.
    /// </summary>
    internal static bool? WritesTypes(MethodDeclarationSyntax before, MethodDeclarationSyntax after)
    {
        var (old, current) = (Written(before), Written(after));
        if (!old.Shapes.SequenceEqual(current.Shapes, StringComparer.Ordinal) || old.Captures || current.Captures ||
            // Static method groups get a type with a field for each target and delegate type. Neither shows in a name, also not whether
            // the method is static, so any change around one counts.
            !old.Groups.SequenceEqual(current.Groups, StringComparer.Ordinal) ||
            // Every operation on a dynamic value gets a type, and only its declaration, which can be anywhere in the file, names dynamic.
            NamesDynamic.GetValue(before.SyntaxTree, FindDynamic).Value || NamesDynamic.GetValue(after.SyntaxTree, FindDynamic).Value)
        {
            return null;
        }

        return current.Shapes.Length > 0 || after.Modifiers.Any(SyntaxKind.AsyncKeyword);

        static (string[] Shapes, string[] Groups, bool Captures) Written(MethodDeclarationSyntax method)
        {
            var nodes = method.DescendantNodes().ToArray();
            var functions = nodes.Where(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or QueryExpressionSyntax).ToArray();
            // What decides the type of a variable: the type that it names or, with var, the value that it gets.
            var declarations = nodes.Select<SyntaxNode, (string? Name, SyntaxNode Type)>(node => node switch
            {
                VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } variable =>
                    (variable.Identifier.ValueText, declaration.Type.IsVar && variable.Initializer != null ? variable.Initializer : declaration.Type),
                ForEachStatementSyntax loop => (loop.Identifier.ValueText, loop.Type.IsVar ? loop.Expression : loop.Type),
                SingleVariableDesignationSyntax variable => (variable.Identifier.ValueText, Whole(variable)),
                _ => default
            }).Where(variable => variable.Name != null).ToLookup(variable => variable.Name!, variable => variable.Type, StringComparer.Ordinal);
            var shapes = nodes.Where(node => node is LocalFunctionStatementSyntax or QueryExpressionSyntax or AnonymousObjectCreationExpressionSyntax or
                    LiteralExpressionSyntax { RawKind: (int)SyntaxKind.Utf8StringLiteralExpression }).Select(Text)
                // The type that these are converted to decides too: an expression tree needs no type for a lambda, and a span none for an array.
                .Concat(nodes.Where(node => node is AnonymousFunctionExpressionSyntax or CollectionExpressionSyntax or
                    InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ArrayInitializerExpression } or StackAllocArrayCreationExpressionSyntax or
                    ImplicitStackAllocArrayCreationExpressionSyntax).Select(Use))
                .Concat(nodes.Where(node => node is YieldStatementSyntax).Select(node => node.Kind().ToString()).Distinct())
                // The number of cases, and whether they cover every value, decide whether the compiler writes a hash or an exception for them.
                .Concat(nodes.Select(node => node switch
                {
                    SwitchStatementSyntax statement => "switch " + string.Join(" ", statement.Sections.SelectMany(section => section.Labels).Select(Text)),
                    SwitchExpressionSyntax expression => "switch " + string.Join(" ", expression.Arms.Select(arm => Text(arm.Pattern) + (arm.WhenClause is { } when ? Text(when) : ""))),
                    BinaryPatternSyntax { RawKind: (int)SyntaxKind.OrPattern, Parent: not BinaryPatternSyntax } pattern => Text(pattern),
                    _ => null
                }).OfType<string>()).ToArray();
            // A function that captures a variable gets a type for each scope that declares one, which an edit around it can move.
            var declared = nodes.Where(node => !functions.Any(function => function != node && function.Span.Contains(node.Span))).Select(node => node switch
            {
                ParameterSyntax parameter => parameter.Identifier.ValueText,
                VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
                SingleVariableDesignationSyntax variable => variable.Identifier.ValueText,
                ForEachStatementSyntax loop => loop.Identifier.ValueText,
                CatchDeclarationSyntax caught => caught.Identifier.ValueText,
                LocalFunctionStatementSyntax local => local.Identifier.ValueText,
                _ => null
            }).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var captures = functions.Any(function => function.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => declared.Contains(name.Identifier.ValueText)));
            // A static method that is handed on is kept in a type of its own. Any name that is not known to be a variable can be one.
            var variables = nodes.Select(node => (Name: node switch
            {
                ParameterSyntax parameter => parameter.Identifier.ValueText,
                VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
                SingleVariableDesignationSyntax variable => variable.Identifier.ValueText,
                ForEachStatementSyntax loop => loop.Identifier.ValueText,
                CatchDeclarationSyntax caught => caught.Identifier.ValueText,
                _ => null
            }, Scope: node)).Where(variable => variable.Name != null).ToLookup(variable => variable.Name!, variable => Scope(variable.Scope), StringComparer.Ordinal);
            var fields = (method.Parent as TypeDeclarationSyntax)?.Members.SelectMany(member => member switch
            {
                BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
                PropertyDeclarationSyntax property => [property.Identifier.ValueText],
                _ => []
            }).ToHashSet(StringComparer.Ordinal) ?? [];
            var groups = nodes.OfType<SimpleNameSyntax>().Where(name => name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                    ? IsHandedOn(access)
                    : IsHandedOn(name) && !fields.Contains(name.Identifier.ValueText) &&
                        !variables[name.Identifier.ValueText].Any(scope => scope.Span.Contains(name.Span)))
                .Select(Use).Order(StringComparer.Ordinal).ToArray();
            return (shapes, groups, captures);

            // The code around an expression, up to its statement, and the types of the variables in it. They decide which type it is
            // converted to, such as by the method that gets it.
            string Use(SyntaxNode node)
            {
                var parts = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var pending = new Queue<SyntaxNode>([Whole(node)]);
                while (pending.TryDequeue(out var current))
                {
                    parts.Add(Text(current));
                    foreach (var name in current.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                    {
                        if (seen.Add(name.Identifier.ValueText))
                        {
                            foreach (var type in declarations[name.Identifier.ValueText])
                            {
                                pending.Enqueue(type);
                            }
                        }
                    }
                }

                return string.Join(" : ", parts);
            }

            static SyntaxNode Whole(SyntaxNode node) =>
                node.AncestorsAndSelf().TakeWhile(current => current is not (StatementSyntax or ArrowExpressionClauseSyntax or MethodDeclarationSyntax)).Last();
        }

        // The code that can name a variable. One that is too small only keeps tests.
        static SyntaxNode Scope(SyntaxNode variable) => variable is ForEachStatementSyntax ? variable : variable.Ancestors().First(node => node is
            BlockSyntax or SwitchSectionSyntax or SwitchExpressionArmSyntax or ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or
            UsingStatementSyntax or FixedStatementSyntax or CatchClauseSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MethodDeclarationSyntax);

        static bool IsHandedOn(ExpressionSyntax value)
        {
            var isCast = false;
            while (value.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax or SwitchExpressionArmSyntax or
                    PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } ||
                value.Parent is ConditionalExpressionSyntax choice && choice.Condition != value ||
                value.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression })
            {
                if ((value.Parent is SwitchExpressionArmSyntax ? value.Parent.Parent : value.Parent) is not ExpressionSyntax outer)
                {
                    return false;
                }

                isCast |= outer is CastExpressionSyntax;
                value = outer;
            }

            // An operator can take a delegate, such as in handler + Run. Next to a literal, a name is a number, a text or a null check.
            if (value.Parent is BinaryExpressionSyntax operation)
            {
                return operation.Kind() is not (SyntaxKind.IsExpression or SyntaxKind.AsExpression or SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression) &&
                    (operation.Left == value ? operation.Right : operation.Left) is not LiteralExpressionSyntax;
            }

            // A cast makes a delegate that can be called at once.
            return isCast && value.Parent is (InvocationExpressionSyntax or MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax) ||
                value.Parent is AssignmentExpressionSyntax assignment && assignment.Right == value ||
                value.Parent is YieldStatementSyntax or ArgumentSyntax or EqualsValueClauseSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax or
                    InitializerExpressionSyntax;
        }
    }

    // Whether a file names dynamic, which one edit can ask for each of its methods.
    private static readonly ConditionalWeakTable<SyntaxTree, StrongBox<bool>> NamesDynamic = new();

    private static StrongBox<bool> FindDynamic(SyntaxTree tree) =>
        new(tree.GetRoot().DescendantNodes().Any(node => node is IdentifierNameSyntax { Identifier.ValueText: "dynamic" }));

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

    // The name of a declared type with the number of its type parameters, as in Name`1.
    private static string DeclaredName(SyntaxNode type) =>
        Name(type) + ((type is DelegateDeclarationSyntax d ? d.TypeParameterList : (type as TypeDeclarationSyntax)?.TypeParameterList) is { Parameters.Count: > 0 } list
            ? "`" + list.Parameters.Count : "");

    // The name that Compilation.GetTypeByMetadataName finds a declared type by: Namespace.Outer`1+Inner.
    private static string MetadataName(SyntaxNode type)
    {
        var space = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(block => Dotted(block.Name)));
        var types = string.Join("+", type.AncestorsAndSelf().Where(IsType).Reverse().Select(DeclaredName));
        return space.Length > 0 ? space + "." + types : types;
    }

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

    /// <summary>Whether a type gains or loses a base, other than a type that is new as a whole. A new part can belong to an existing type.</summary>
    internal static bool ChangesBases(SyntaxNode before, SyntaxNode after)
    {
        var (old, current) = (Declarations(before), Declarations(after));
        return current.Where(pair => pair.Value.OfType<BaseTypeDeclarationSyntax>().Any(type => type.Modifiers.Any(SyntaxKind.PartialKeyword)))
            .Select(pair => pair.Key).Concat(old.Keys).Any(key => !Listed(old, key).SetEquals(Listed(current, key)));

        static HashSet<string> Listed(Dictionary<string, SyntaxNode[]> types, string key) =>
            Bases(types.GetValueOrDefault(key) ?? []).Select(Text).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The same for a generated file, whose changed using directives nothing resolves: one can change what a base in the file names, and
    /// a global one what a base in another file names.
    /// </summary>
    internal static bool ChangesGeneratedBases(SyntaxNode before, SyntaxNode after)
    {
        return ChangesBases(before, after) || !Same(true) || Declarations(before).Values.Any(parts => Bases(parts).Any()) && !Same(false);

        bool Same(bool global) => Usings(before, global).SequenceEqual(Usings(after, global), StringComparer.Ordinal);

        static IEnumerable<string> Usings(SyntaxNode root, bool global) => root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<UsingDirectiveSyntax>().Where(directive => directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) == global).Select(Text);
    }

    /// <summary>The name of a base type as written, without its namespace but with its number of type arguments.</summary>
    internal static string BaseName(TypeSyntax type) => WrittenNames(type).LastOrDefault() ?? "";

    /// <summary>
    /// The names in a base type as written, with their number of type arguments. A new type can take the name of Outer in Outer.Base,
    /// which then names another base.
    /// </summary>
    internal static IEnumerable<string> WrittenNames(TypeSyntax type) => type.DescendantNodesAndSelf(node => node is not TypeArgumentListSyntax).OfType<SimpleNameSyntax>()
        .Select(name => name.Identifier.ValueText + (name is GenericNameSyntax generic ? "`" + generic.TypeArgumentList.Arguments.Count : ""));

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

    // Types nested in a type whose private static member changed. They can bind its name too.
    internal HashSet<string> NestedTypes { get; } = new(StringComparer.Ordinal);

    // Members without an accessibility modifier are private in a class, struct or record, and public in an interface. An
    // extension block has none, and its members have their own.
    private static bool IsPrivate(SyntaxNode member) => member is MemberDeclarationSyntax { Parent: ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax } declaration and
        not ExtensionBlockDeclarationSyntax &&
        (declaration.Modifiers.Any(SyntaxKind.PrivateKeyword) && !declaration.Modifiers.Any(SyntaxKind.ProtectedKeyword) ||
            !declaration.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.PrivateKeyword));

    /// <summary>
    /// Returns the attribute that can make the method run for every test: a hook or a module initializer. TUnit's hook
    /// attributes are sealed and only TUnit can derive from their base, so any other name is safe, unless an alias stands for
    /// one. An alias in this file is known here. A global alias in another file needs the compilation, so the other names are
    /// kept in <see cref="Attributes"/>.
    /// </summary>
    /// <param name="aliases">The aliases of the file that declared the member.</param>
    private string? MayRunForEveryTest(SyntaxNode member, IReadOnlySet<string> aliases)
    {
        if (member is not MethodDeclarationSyntax { AttributeLists.Count: > 0 } method)
        {
            return null;
        }

        foreach (var attribute in method.AttributeLists.SelectMany(list => list.Attributes))
        {
            var name = attribute.Name.DescendantTokens().Last(token => token.IsKind(SyntaxKind.IdentifierToken)).ValueText;
            var isHook = aliases.Contains(name) || aliases.Contains(name + "Attribute") ||
                (name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name) switch
                {
                    // These hooks run for the tests of their own class, which counts as changed.
                    "Before" or "After" => attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression.DescendantTokens().Last().ValueText is not ("Test" or "Class"),
                    "BeforeEvery" or "AfterEvery" or "ModuleInitializer" => true,
                    _ => false
                };
            if (isHook)
            {
                return name;
            }

            Attributes.Add(name);
        }

        return null;
    }

    /// <summary>A name as the compiler reads it: <c>@App.Data</c> is <c>App.Data</c>.</summary>
    internal static string Dotted(NameSyntax name) => name switch
    {
        QualifiedNameSyntax qualified => Dotted(qualified.Left) + "." + Dotted(qualified.Right),
        AliasQualifiedNameSyntax alias => alias.Alias.Identifier.ValueText + "::" + Dotted(alias.Name),
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => name.ToString()
    };

    private static HashSet<string> Aliases(SyntaxNode node) => node.SyntaxTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>()
        .Select(directive => directive.Alias?.Name.Identifier.ValueText).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private RemovedBase Removed(SyntaxNode type, TypeSyntax name)
    {
        var unknown = RemovedBase.Unknown with { Owner = Key(type), Written = Text(name).Replace(" ", "") };
        // A nested type can also find its base in the types around it and their bases. Those can only be judged as the merge base
        // declared them when the edit kept them, apart from the types nested in them.
        var containers = new List<Container>();
        foreach (var container in type.Ancestors().TakeWhile(node => node is not (BaseNamespaceDeclarationSyntax or CompilationUnitSyntax)))
        {
            if (container is not TypeDeclarationSyntax declaration || Members.Contains(Key(declaration) + "::*"))
            {
                return unknown;
            }

            var key = Key(declaration);
            containers.Add(new Container(
                MetadataName(declaration),
                type.SyntaxTree.GetRoot().DescendantNodes().Where(node => IsType(node) && node.Parent is TypeDeclarationSyntax parent && Key(parent) == key)
                    .Select(DeclaredName).ToHashSet(StringComparer.Ordinal),
                declaration.TypeParameterList?.Parameters.Select(parameter => parameter.Identifier.ValueText).ToHashSet(StringComparer.Ordinal) ?? []));
        }

        // The first part of a qualified name can be an alias, or a type that an imported namespace has.
        var parts = new List<string>();
        var rooted = false;
        for (NameSyntax? part = name as NameSyntax; part != null;)
        {
            switch (part)
            {
                case QualifiedNameSyntax qualified:
                    parts.Insert(0, MetadataPart(qualified.Right));
                    part = qualified.Left;
                    break;
                case AliasQualifiedNameSyntax { Alias.Identifier.ValueText: "global" } global:
                    parts.Insert(0, MetadataPart(global.Name));
                    rooted = true;
                    part = null;
                    break;
                case SimpleNameSyntax simple:
                    parts.Insert(0, MetadataPart(simple));
                    part = null;
                    break;
                default:
                    return unknown;
            }
        }

        if (parts.Count == 0)
        {
            return unknown;
        }

        var root = (CompilationUnitSyntax)type.SyntaxTree.GetRoot();
        if (!rooted && Aliases(root).Contains(parts[0].Split('`')[0]))
        {
            return unknown;
        }

        var full = string.Join(".", parts);
        if (rooted)
        {
            return new RemovedBase(full, [([[""]], false)]) { Owner = unknown.Owner, Written = unknown.Written };
        }

        // From the innermost namespace outwards: the types of each namespace, then the namespaces that its block imports.
        var scopes = new List<(string[][], bool)>();
        var blocks = type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().ToArray();
        for (var i = 0; i < blocks.Length; i++)
        {
            var outer = string.Join(".", blocks.Skip(i + 1).Reverse().Select(block => Dotted(block.Name)));
            var segments = Dotted(blocks[i].Name).Split('.');
            for (var length = segments.Length; length > 0; length--)
            {
                var space = string.Join(".", (outer.Length > 0 ? [outer] : Array.Empty<string>()).Concat(segments.Take(length)));
                scopes.Add(([[space]], false));
                if (length == segments.Length && blocks[i].Usings.Any(directive => directive.Alias == null))
                {
                    scopes.Add((Imported(blocks[i].Usings, space), true));
                }
            }
        }

        scopes.Add(([[""]], false));
        // Global using directives in other files, and those that the SDK adds, belong here too.
        scopes.Add((Imported(root.Usings, ""), true));
        // An import only finds types, so the first part of a qualified name that it finds is a type that the repository may not have.
        // Where an earlier namespace does not decide, the base is unknown.
        return new RemovedBase(full, parts.Count == 1 ? scopes : scopes.Select(scope => scope.Item2 ? (RemovedBase.Unresolvable, true) : scope).ToArray())
        {
            Owner = unknown.Owner,
            Written = unknown.Written,
            Containers = containers
        };

        static string MetadataPart(SimpleNameSyntax part) =>
            part.Identifier.ValueText + (part is GenericNameSyntax generic ? "`" + generic.TypeArgumentList.Arguments.Count : "");

        // A namespace in a using directive inside a namespace block can also be relative to that block, and then means the most
        // specific of those namespaces that exists.
        // A static import gives the nested types of a type, which this does not resolve, so the scope becomes unknown.
        static string[][] Imported(SyntaxList<UsingDirectiveSyntax> usings, string space) => usings.Any(directive => directive.Alias == null && directive.StaticKeyword.RawKind != 0)
            ? RemovedBase.Unresolvable : usings.Where(directive => directive.Alias == null)
            .Select(directive =>
            {
                var target = directive.NamespaceOrType is NameSyntax name ? Dotted(name) : Text(directive.NamespaceOrType).Replace(" ", "");
                if (target.StartsWith("global::", StringComparison.Ordinal))
                {
                    return new[] { target["global::".Length..] };
                }

                var prefixes = space.Split('.', StringSplitOptions.RemoveEmptyEntries);
                return Enumerable.Range(0, prefixes.Length + 1).Reverse().Select(length => string.Join(".", prefixes.Take(length).Append(target))).ToArray();
            }).ToArray();
    }

    private void AddName(string name, string? type = null)
    {
        Names.Add(name);
        if (type == null)
        {
            _unscoped.Add(name);
            Scopes.Remove(name);
        }
        else if (!_unscoped.Contains(name))
        {
            if (!Scopes.TryGetValue(name, out var types))
            {
                Scopes.Add(name, types = new(StringComparer.Ordinal));
            }

            types.Add(type);
        }
    }

    // A static member of a class, struct, record or enum that is not an extension method. A static member of an interface can bind
    // through a type parameter that the interface constrains, which need not name it in the same file.
    private static bool IsScoped(SyntaxNode member, SyntaxNode type) =>
        type is ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax or EnumDeclarationSyntax &&
        member switch
        {
            EnumMemberDeclarationSyntax => true,
            MethodDeclarationSyntax method => !method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) ?? true,
            PropertyDeclarationSyntax or EventDeclarationSyntax or BaseFieldDeclarationSyntax => true,
            _ => false
        };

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

    private static bool IsLayoutSensitive(SyntaxNode type) => type switch
    {
        StructDeclarationSyntax => true,
        RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: (int)SyntaxKind.StructKeyword } => true,
        TypeDeclarationSyntax declaration => declaration.AttributeLists.SelectMany(list => list.Attributes).Any(attr =>
            attr.Name.DescendantTokens().Last().ValueText is "StructLayout" or "StructLayoutAttribute"),
        _ => false
    };

    private static bool IsNarrowableInterfaceMember(SyntaxNode member) => member switch
    {
        MethodDeclarationSyntax method => !SourceImpact.PatternMembers.Contains(method.Identifier.ValueText),
        PropertyDeclarationSyntax property => !SourceImpact.PatternMembers.Contains(property.Identifier.ValueText),
        EventDeclarationSyntax or EventFieldDeclarationSyntax => true,
        _ => false
    };

    private static bool IsNarrowableAddedMember(SyntaxNode member, bool layoutSensitive)
    {
        if (member is MemberDeclarationSyntax decl && decl.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return false;
        }

        return member switch
        {
            MethodDeclarationSyntax method => !SourceImpact.PatternMembers.Contains(method.Identifier.ValueText),
            PropertyDeclarationSyntax property => !SourceImpact.PatternMembers.Contains(property.Identifier.ValueText) &&
                (!layoutSensitive || property.Modifiers.Any(SyntaxKind.StaticKeyword) || !IsAutoProperty(property)),
            EventDeclarationSyntax => true,
            EventFieldDeclarationSyntax ev => !layoutSensitive || ev.Modifiers.Any(SyntaxKind.StaticKeyword),
            FieldDeclarationSyntax field => field.Modifiers.Any(SyntaxKind.ConstKeyword) ||
                !layoutSensitive || field.Modifiers.Any(SyntaxKind.StaticKeyword),
            ConstructorDeclarationSyntax => true,
            _ => false
        };

        static bool IsAutoProperty(PropertyDeclarationSyntax property) =>
            property.ExpressionBody == null &&
            property.AccessorList?.Accessors.Any(a => a.Body == null && a.ExpressionBody == null) == true;
    }

    private void AddMemberLevelKeys(string type, SyntaxNode member)
    {
        IEnumerable<string> keys = member switch
        {
            MethodDeclarationSyntax method => [method.Identifier.ValueText],
            ConstructorDeclarationSyntax constructor => [constructor.Modifiers.Any(SyntaxKind.StaticKeyword) ? ".cctor" : ".ctor"],
            PropertyDeclarationSyntax property => property.Initializer != null
                ? DeclaredNames(property)
                    .SelectMany(name => (string[])[name, "get_" + name, "set_" + name])
                    .Concat(property.Modifiers.Any(SyntaxKind.StaticKeyword) ? [".cctor"] : [".initializers", ".ctor"])
                : DeclaredNames(property).SelectMany(name => (string[])[name, "get_" + name, "set_" + name]),
            EventDeclarationSyntax ev => DeclaredNames(ev).SelectMany(name => (string[])[name, "add_" + name, "remove_" + name]),
            EventFieldDeclarationSyntax ev => ev.Declaration.Variables.Any(v => v.Initializer != null)
                ? DeclaredNames(ev).SelectMany(name => (string[])[name, "add_" + name, "remove_" + name])
                    .Concat(ev.Modifiers.Any(SyntaxKind.StaticKeyword) ? [".cctor"] : [".initializers", ".ctor"])
                : DeclaredNames(ev).SelectMany(name => (string[])[name, "add_" + name, "remove_" + name]),
            FieldDeclarationSyntax field when field.Modifiers.Any(SyntaxKind.ConstKeyword) => DeclaredNames(field),
            FieldDeclarationSyntax field => DeclaredNames(field)
                .Concat(field.Modifiers.Any(SyntaxKind.StaticKeyword) ? [".cctor"] : [".initializers", ".ctor"]),
            _ => ["*"]
        };
        foreach (var k in keys)
        {
            var full = type + "::" + k;
            Members.Add(full);
            ChangedMembers.Add(full);
        }
    }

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
        !root.Members.Any(SyntaxKind.GlobalStatement) &&
        root.DescendantNodes().Where(IsType).ToArray() is { Length: > 0 } declared &&
        declared.All(type => Key(type).StartsWith(name + ".", StringComparison.Ordinal) &&
            type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any());
}
