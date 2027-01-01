using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Mocks.SourceGenerator.Extensions;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Discovery;

/// <summary>
/// Per-compilation memo for the discovery transforms.
/// <para>
/// Every <c>Mock.Of&lt;T&gt;()</c> / <c>T.Mock()</c> call site is transformed on its own, and each
/// transform used to walk the full member surface and the transitive interface closure of its
/// target. A type mocked at a hundred call sites was modelled a hundred times per compilation, and
/// the transforms run again for every site on every edit. The models only depend on the target
/// symbol, the mocking mode and the consuming compilation (member accessibility and
/// InternalsVisibleTo via <see cref="Compilation.Assembly"/>, namespace conflicts via the
/// compilation's own declarations), so within one compilation the first call site's result is
/// reused by all others.
/// </para>
/// <para>
/// The cache is keyed on the <see cref="Compilation"/> instance and never outlives it, so there is
/// no cross-compilation state to invalidate: a new compilation (any edit) starts empty.
/// </para>
/// <para>
/// Values are computed before <c>GetOrAdd</c> runs, so two transforms that miss on the same key
/// at the same time can both build a model and one of them is discarded. The computation is pure,
/// so the outcome is the same either way; downstream consumers rely on value equality, not on
/// reference identity. A cancelled computation throws before storing, so it is never memoized.
/// </para>
/// </summary>
internal sealed class MockDiscoveryCache
{
    private static readonly ConditionalWeakTable<Compilation, MockDiscoveryCache> Caches = new();
    private static readonly ConditionalWeakTable<Compilation, MockDiscoveryCache>.CreateValueCallback Create = static _ => new MockDiscoveryCache();

    private int _mayReferenceGeneratedStaticExtensions = -1;
    private int _hasRefStructArg = -1;
    private Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol MockedType, IMethodSymbol Method)>>? _existingStaticExtensionMocks;
    private Dictionary<string, INamedTypeSymbol>? _existingMemberExtensionClasses;

    private MockDiscoveryCache()
    {
    }

    public static MockDiscoveryCache For(Compilation compilation) => Caches.GetValue(compilation, Create);

    /// <summary>Results of <c>BuildSingleTypeModel</c>; <see langword="null"/> means "not mockable".</summary>
    public ConcurrentDictionary<SingleTypeKey, MockTypeModel?> SingleTypeModels { get; } = new();

    /// <summary>A single-type model followed by its transitive auto-mock interface models.</summary>
    public ConcurrentDictionary<SingleTypeKey, ImmutableArray<MockTypeModel>> ModelsWithTransitiveDependencies { get; } = new();

    /// <summary>All models produced by one <c>Mock.Of&lt;T1, T2, ...&gt;()</c> combination.</summary>
    public ConcurrentDictionary<TypeListKey, ImmutableArray<MockTypeModel>> MultiTypeModels { get; } = new();

    /// <summary>
    /// How an argument-free <c>T.Mock()</c> relates to existing <c>*_MockStaticExtension</c>
    /// members, per mocked type and lookup scope (file and enclosing namespace declaration).
    /// </summary>
    public ConcurrentDictionary<StaticExtensionScopeKey, StaticExtensionProbe> StaticExtensionBindings { get; } = new();

    /// <summary>
    /// Whether the compilation can see any type named <c>*_MockStaticExtension</c>, in any
    /// namespace. A generator never sees its own output, so such a type can only be declared in
    /// source or come from a referenced assembly; when there is none, a <c>T.Mock()</c> call
    /// cannot already bind to one and the per-site binding check can be skipped.
    /// </summary>
    public bool MayReferenceGeneratedStaticExtensions(Compilation compilation)
    {
        var value = Volatile.Read(ref _mayReferenceGeneratedStaticExtensions);
        if (value < 0)
        {
            value = ScanForStaticExtensions(compilation) ? 1 : 0;
            Volatile.Write(ref _mayReferenceGeneratedStaticExtensions, value);
        }

        return value == 1;
    }

    /// <summary>
    /// Whether the referenced TUnit.Mocks declares <c>RefStructArg&lt;T&gt;</c>. Only its net10.0+ assets
    /// do, while a net9.0 project defines <c>NET9_0_OR_GREATER</c> and resolves the net8.0 one (#8173).
    /// </summary>
    public bool HasRefStructArg(Compilation compilation)
    {
        var value = Volatile.Read(ref _hasRefStructArg);
        if (value < 0)
        {
            value = compilation.GetNameableType("TUnit.Mocks.Arguments.RefStructArg`1") is not null ? 1 : 0;
            Volatile.Write(ref _hasRefStructArg, value);
        }

        return value == 1;
    }

    /// <summary>
    /// The <c>Mock</c> members of existing <c>TUnit.Mocks.*_MockStaticExtension</c> classes that
    /// produce mocks of <paramref name="type"/> and that this compilation can access. Only the
    /// <c>TUnit.Mocks</c> namespace is searched: generated extensions are declared there, so any
    /// call site that sees the extension this compilation generates also sees these.
    /// </summary>
    public IReadOnlyList<IMethodSymbol> GetExistingStaticExtensionMocks(INamedTypeSymbol type, Compilation compilation)
    {
        if (!MayReferenceGeneratedStaticExtensions(compilation))
        {
            return [];
        }

        var index = Volatile.Read(ref _existingStaticExtensionMocks);
        if (index is null)
        {
            // Pure computation over one compilation: a concurrent duplicate is equal and discarded.
            Interlocked.CompareExchange(ref _existingStaticExtensionMocks, IndexStaticExtensionMocks(compilation), null);
            index = _existingStaticExtensionMocks!;
        }

        if (!index.TryGetValue(type.OriginalDefinition, out var members))
        {
            return [];
        }

        // Entries are keyed by generic definition, but an extension generated for a closed type
        // (Box<int>) does not extend another instantiation (Box<string>): keep only those whose
        // receiver can be the requested type.
        List<IMethodSymbol>? applicable = null;
        foreach (var (mockedType, method) in members)
        {
            if (CanExtend(mockedType, type, compilation))
            {
                (applicable ??= []).Add(method);
            }
        }

        return applicable ?? (IReadOnlyList<IMethodSymbol>)[];
    }

    /// <summary>
    /// The accessible class named <paramref name="className"/> declared in
    /// <c>TUnit.Mocks.Generated</c>, if any — the namespace the setup/verify surface lives in, which
    /// is globally imported (see <c>MockImplBuilder.MemberSurfaceNamespace</c>), so an existing
    /// declaration is a call-site clash (CS0121) rather than dead code. The generator never sees
    /// its own output, so the class comes from this compilation's source or from a referenced
    /// assembly that mocks the same type; only <c>TUnit.Mocks</c> referencers are walked (same
    /// rationale as <see cref="ScanForStaticExtensions"/>). Whether that class may be reused
    /// instead of re-emitted is decided by <see cref="MockSurfaceReuse"/> on top of this lookup.
    /// </summary>
    public INamedTypeSymbol? TryGetMemberExtensionClass(string className, Compilation compilation)
    {
        var index = Volatile.Read(ref _existingMemberExtensionClasses);
        if (index is null)
        {
            // Pure computation over one compilation: a concurrent duplicate is equal and discarded.
            Interlocked.CompareExchange(ref _existingMemberExtensionClasses, IndexMemberExtensionClasses(compilation), null);
            index = _existingMemberExtensionClasses!;
        }

        return index.TryGetValue(className, out var type) ? type : null;
    }

    private static Dictionary<string, INamedTypeSymbol> IndexMemberExtensionClasses(Compilation compilation)
    {
        var index = new Dictionary<string, INamedTypeSymbol>(System.StringComparer.Ordinal);

        IndexMemberExtensionClasses(compilation.Assembly.GlobalNamespace, index, compilation);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            // The surface is only found at call sites through the global TUnit.Mocks.Generated
            // using, which does not reach an assembly referenced solely under extern aliases.
            if (ReferencesTUnitMocks(assembly) && IsReachableThroughGlobalAlias(assembly, compilation))
            {
                IndexMemberExtensionClasses(assembly.GlobalNamespace, index, compilation);
            }
        }

        return index;
    }

    private static bool IsReachableThroughGlobalAlias(IAssemblySymbol assembly, Compilation compilation)
        => compilation.GetMetadataReference(assembly)?.Properties.Aliases is not { IsDefaultOrEmpty: false } aliases
            || aliases.Contains(MetadataReferenceProperties.GlobalAlias);

    private static void IndexMemberExtensionClasses(INamespaceSymbol globalNamespace, Dictionary<string, INamedTypeSymbol> index, Compilation compilation)
    {
        // The surface namespace is fixed: every generated extension class is declared there.
        var current = globalNamespace;
        foreach (var segment in (ReadOnlySpan<string>)["TUnit", "Mocks", "Generated"])
        {
            current = current.GetMembers(segment).OfType<INamespaceSymbol>().FirstOrDefault();
            if (current is null)
            {
                return;
            }
        }

        foreach (var type in current.GetTypeMembers())
        {
            if ((!IsMemberExtensionName(type.Name) && !IsEventsExtensionName(type.Name))
                || !type.IsStatic
                || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            {
                continue;
            }

            index.TryAdd(type.Name, type);
        }
    }

    private static bool IsMemberExtensionName(string name)
        => name.EndsWith("_MockMemberExtensions", System.StringComparison.Ordinal);

    private static bool IsEventsExtensionName(string name)
        => name.EndsWith("_MockEventsExtensions", System.StringComparison.Ordinal);

    /// <summary>
    /// Whether an extension whose receiver is <paramref name="extended"/> applies to
    /// <paramref name="requested"/>. A type parameter of the extension (an open extension such as
    /// <c>extension&lt;T&gt;(IRepository&lt;T&gt;)</c>) stands for one type argument: every use of
    /// it in the receiver has to be the same type, and that type has to satisfy its constraints.
    /// Anything else has to be the same type. When in doubt the answer is no, so the generator
    /// emits its own overload instead of relying on one that might not apply.
    /// </summary>
    private static bool CanExtend(ITypeSymbol extended, ITypeSymbol requested, Compilation compilation)
    {
        Dictionary<ITypeParameterSymbol, ITypeSymbol>? substitutions = null;
        if (!TryInfer(extended, requested, ref substitutions))
        {
            return false;
        }

        if (substitutions is null)
        {
            return true;
        }

        foreach (var pair in substitutions)
        {
            if (!SatisfiesConstraints(pair.Key, pair.Value, substitutions, compilation))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryInfer(ITypeSymbol extended, ITypeSymbol requested, ref Dictionary<ITypeParameterSymbol, ITypeSymbol>? substitutions)
    {
        if (extended is ITypeParameterSymbol typeParameter)
        {
            substitutions ??= new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            if (substitutions.TryGetValue(typeParameter, out var bound))
            {
                // extension<T>(Pair<T, T>) extends Pair<int, int>, not Pair<int, string>.
                return SymbolEqualityComparer.Default.Equals(bound, requested);
            }

            substitutions[typeParameter] = requested;
            return true;
        }

        if (extended is INamedTypeSymbol { IsGenericType: true } extendedNamed
            && requested is INamedTypeSymbol { IsGenericType: true } requestedNamed
            && SymbolEqualityComparer.Default.Equals(extendedNamed.OriginalDefinition, requestedNamed.OriginalDefinition))
        {
            var extendedArguments = extendedNamed.TypeArguments;
            var requestedArguments = requestedNamed.TypeArguments;
            for (var i = 0; i < extendedArguments.Length; i++)
            {
                if (!TryInfer(extendedArguments[i], requestedArguments[i], ref substitutions))
                {
                    return false;
                }
            }

            // Arguments of an enclosing generic type are part of the receiver too.
            return extendedNamed.ContainingType is null
                || requestedNamed.ContainingType is null
                || TryInfer(extendedNamed.ContainingType, requestedNamed.ContainingType, ref substitutions);
        }

        if (extended is IArrayTypeSymbol extendedArray
            && requested is IArrayTypeSymbol requestedArray
            && extendedArray.Rank == requestedArray.Rank)
        {
            return TryInfer(extendedArray.ElementType, requestedArray.ElementType, ref substitutions);
        }

        return SymbolEqualityComparer.Default.Equals(extended, requested);
    }

    /// <summary>
    /// Whether <paramref name="argument"/> satisfies the constraints of
    /// <paramref name="typeParameter"/>, with the other inferred type arguments substituted into
    /// constraint types such as <c>IComparable&lt;T&gt;</c>.
    /// </summary>
    private static bool SatisfiesConstraints(
        ITypeParameterSymbol typeParameter,
        ITypeSymbol argument,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> substitutions,
        Compilation compilation)
    {
        // Pointers are never type arguments; a ref struct needs 'allows ref struct', which the
        // Roslyn version this generator builds against cannot read, so reject it to stay safe.
        if (argument is IPointerTypeSymbol or IFunctionPointerTypeSymbol || argument.IsRefLikeType)
        {
            return false;
        }

        if (typeParameter.HasValueTypeConstraint
            && (!argument.IsValueType || argument.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
        {
            return false;
        }

        if (typeParameter.HasReferenceTypeConstraint && !argument.IsReferenceType)
        {
            return false;
        }

        if (typeParameter.HasUnmanagedTypeConstraint && !argument.IsUnmanagedType)
        {
            return false;
        }

        if (typeParameter.HasConstructorConstraint && !HasPublicParameterlessConstructor(argument))
        {
            return false;
        }

        // notnull only produces nullable warnings, so it never makes an extension inapplicable.
        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            if (Substitute(constraint, substitutions, compilation) is not { } constraintType)
            {
                return false;
            }

            if (compilation is not CSharpCompilation csharp)
            {
                return false;
            }

            // A type argument satisfies a constraint type through an identity, implicit reference or
            // boxing conversion, or an implicit type parameter conversion; never a user-defined one.
            var conversion = csharp.ClassifyConversion(argument, constraintType);
            if (!(conversion.IsIdentity || conversion.IsReference && conversion.IsImplicit || conversion.IsBoxing && conversion.IsImplicit)
                && !(argument is ITypeParameterSymbol && conversion.IsImplicit))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasPublicParameterlessConstructor(ITypeSymbol type)
    {
        if (type.IsValueType)
        {
            return true;
        }

        return type switch
        {
            ITypeParameterSymbol typeParameter => typeParameter.HasConstructorConstraint || typeParameter.HasValueTypeConstraint,
            INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } named
                => named.InstanceConstructors.Any(static c => c.Parameters.IsEmpty && c.DeclaredAccessibility == Accessibility.Public),
            _ => false,
        };
    }

    /// <summary>
    /// <paramref name="type"/> with the inferred type arguments substituted, or <see langword="null"/>
    /// when it mentions a type parameter that was not inferred or a shape that is not handled.
    /// </summary>
    private static ITypeSymbol? Substitute(ITypeSymbol type, Dictionary<ITypeParameterSymbol, ITypeSymbol> substitutions, Compilation compilation)
    {
        switch (type)
        {
            case ITypeParameterSymbol typeParameter:
                return substitutions.TryGetValue(typeParameter, out var argument) ? argument : null;

            case IArrayTypeSymbol array:
                return Substitute(array.ElementType, substitutions, compilation) is { } element
                    ? compilation.CreateArrayTypeSymbol(element, array.Rank)
                    : null;

            case INamedTypeSymbol named:
                return SubstituteNamed(named, substitutions, compilation);

            default:
                return null;
        }
    }

    /// <summary>
    /// <see cref="Substitute"/> for a named type. IsGenericType is also true for a type nested in a
    /// generic type, such as <c>Outer&lt;T&gt;.Base</c>, so the containing type is substituted first
    /// and the nested type is looked up again in the result.
    /// </summary>
    private static INamedTypeSymbol? SubstituteNamed(INamedTypeSymbol named, Dictionary<ITypeParameterSymbol, ITypeSymbol> substitutions, Compilation compilation)
    {
        if (!named.IsGenericType)
        {
            return named;
        }

        var arguments = new ITypeSymbol[named.TypeArguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            if (Substitute(named.TypeArguments[i], substitutions, compilation) is not { } substituted)
            {
                return null;
            }

            arguments[i] = substituted;
        }

        INamedTypeSymbol definition;
        if (named.ContainingType is { IsGenericType: true } containingType)
        {
            if (SubstituteNamed(containingType, substitutions, compilation) is not { } containing)
            {
                return null;
            }

            // A nested type of a constructed type keeps its own type parameters open until constructed.
            var nested = containing.GetTypeMembers(named.Name, named.Arity);
            if (nested.Length != 1)
            {
                return null;
            }

            definition = nested[0];
        }
        else
        {
            definition = named.OriginalDefinition;
        }

        return arguments.Length == 0 ? definition : definition.Construct(arguments);
    }

    private static Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol MockedType, IMethodSymbol Method)>> IndexStaticExtensionMocks(Compilation compilation)
    {
        var index = new Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol MockedType, IMethodSymbol Method)>>(SymbolEqualityComparer.Default);

        var tunitMocks = compilation.GlobalNamespace.GetMembers("TUnit").OfType<INamespaceSymbol>()
            .SelectMany(static ns => ns.GetMembers("Mocks").OfType<INamespaceSymbol>())
            .FirstOrDefault();

        if (tunitMocks is null)
        {
            return index;
        }

        foreach (var extensionClass in tunitMocks.GetTypeMembers())
        {
            if (!extensionClass.IsStatic
                || !IsStaticExtensionName(extensionClass.Name)
                || !compilation.IsSymbolAccessibleWithin(extensionClass, compilation.Assembly))
            {
                continue;
            }

            // A C# 14 extension member is declared in an extension block nested in the class. The
            // class's own static methods are not extension members: in metadata they include the
            // blocks' implementation methods, which T.Mock(...) does not bind to directly.
            foreach (var block in extensionClass.GetTypeMembers())
            {
                AddMockMembers(index, block, compilation);
            }
        }

        return index;
    }

    private static void AddMockMembers(
        Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol MockedType, IMethodSymbol Method)>> index, INamedTypeSymbol container, Compilation compilation)
    {
        foreach (var member in container.GetMembers("Mock"))
        {
            if (member is not IMethodSymbol { IsStatic: true, IsExtensionMethod: false, IsGenericMethod: false } method
                || !compilation.IsSymbolAccessibleWithin(method, compilation.Assembly)
                || GetMockedType(method.ReturnType) is not { } mockedType)
            {
                continue;
            }

            var key = mockedType.OriginalDefinition;
            if (!index.TryGetValue(key, out var members))
            {
                index[key] = members = [];
            }

            members.Add((mockedType, method));
        }
    }

    /// <summary>
    /// The <c>T</c> of the <c>TUnit.Mocks.Mock&lt;T&gt;</c> a <c>Mock</c> member returns, either
    /// directly (class mocks) or as the base of a generated wrapper type (interface mocks).
    /// </summary>
    private static INamedTypeSymbol? GetMockedType(ITypeSymbol returnType)
    {
        for (var type = returnType as INamedTypeSymbol; type is not null; type = type.BaseType)
        {
            if (type is { Name: "Mock", Arity: 1, ContainingNamespace: { Name: "Mocks", ContainingNamespace: { Name: "TUnit", ContainingNamespace.IsGlobalNamespace: true } } })
            {
                return type.TypeArguments[0] as INamedTypeSymbol;
            }
        }

        return null;
    }

    private static bool ScanForStaticExtensions(Compilation compilation)
    {
        // Source declarations: answered from the declaration table, no symbols are created.
        if (compilation.ContainsSymbolsWithName(IsStaticExtensionName, SymbolFilter.Type))
        {
            return true;
        }

        // Referenced assemblies: an extension producing TUnit.Mocks mocks has to reference
        // TUnit.Mocks, so only those assemblies (a handful) are walked, across every namespace.
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (ReferencesTUnitMocks(assembly) && ContainsStaticExtension(assembly.GlobalNamespace))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStaticExtensionName(string name)
        => name.EndsWith("_MockStaticExtension", System.StringComparison.Ordinal);

    private static bool ReferencesTUnitMocks(IAssemblySymbol assembly)
    {
        if (assembly.Name == "TUnit.Mocks")
        {
            return true;
        }

        foreach (var module in assembly.Modules)
        {
            foreach (var reference in module.ReferencedAssemblies)
            {
                if (reference.Name == "TUnit.Mocks")
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsStaticExtension(INamespaceSymbol ns)
    {
        // Extension classes are top-level static classes, so nested types need no visit.
        foreach (var type in ns.GetTypeMembers())
        {
            if (IsStaticExtensionName(type.Name))
            {
                return true;
            }
        }

        foreach (var child in ns.GetNamespaceMembers())
        {
            if (ContainsStaticExtension(child))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Memo key for a single mocked type in one mocking mode.</summary>
internal readonly struct SingleTypeKey : System.IEquatable<SingleTypeKey>
{
    public SingleTypeKey(INamedTypeSymbol type, bool isPartialMock, bool isWrapMock)
    {
        Type = type;
        IsPartialMock = isPartialMock;
        IsWrapMock = isWrapMock;
    }

    public INamedTypeSymbol Type { get; }
    public bool IsPartialMock { get; }
    public bool IsWrapMock { get; }

    public bool Equals(SingleTypeKey other)
        => IsPartialMock == other.IsPartialMock
           && IsWrapMock == other.IsWrapMock
           && SymbolEqualityComparer.IncludeNullability.Equals(Type, other.Type);

    public override bool Equals(object? obj) => obj is SingleTypeKey other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = SymbolEqualityComparer.IncludeNullability.GetHashCode(Type);
            hash = hash * 31 + (IsPartialMock ? 1 : 0);
            hash = hash * 31 + (IsWrapMock ? 1 : 0);
            return hash;
        }
    }
}

/// <summary>
/// Result of binding an argument-free <c>T.Mock()</c> probe in one lookup scope.
/// </summary>
internal enum StaticExtensionProbe : byte
{
    /// <summary>The probe finds no <c>Mock</c> member at all, extension or otherwise.</summary>
    None,

    /// <summary>The probe binds to an existing <c>*_MockStaticExtension</c> member.</summary>
    Binds,

    /// <summary>An existing <c>*_MockStaticExtension</c> member is a candidate, but not the binding.</summary>
    Candidate,

    /// <summary>
    /// The probe binds to, or fails among, other <c>Mock</c> members only, such as a static
    /// method of the type itself. Those can hide extensions from the probe without hiding them
    /// from a call with arguments.
    /// </summary>
    OtherMember,
}

/// <summary>
/// Memo key for a <c>T.Mock()</c> binding: the mocked type, plus the syntax tree, the start of the
/// innermost enclosing namespace declaration (-1 for none), which fix the extern aliases, usings
/// and namespaces that extension lookup walks, and the start of the enclosing type declaration the
/// probe is bound at, which fixes what is accessible there (a private extension member declared in
/// one class is not accessible from its sibling).
/// </summary>
internal readonly struct StaticExtensionScopeKey : System.IEquatable<StaticExtensionScopeKey>
{
    public StaticExtensionScopeKey(INamedTypeSymbol type, SyntaxTree tree, int namespacePosition, int typeDeclarationPosition)
    {
        Type = type;
        Tree = tree;
        NamespacePosition = namespacePosition;
        TypeDeclarationPosition = typeDeclarationPosition;
    }

    public INamedTypeSymbol Type { get; }
    public SyntaxTree Tree { get; }
    public int NamespacePosition { get; }
    public int TypeDeclarationPosition { get; }

    public bool Equals(StaticExtensionScopeKey other)
        => TypeDeclarationPosition == other.TypeDeclarationPosition
           && NamespacePosition == other.NamespacePosition
           && ReferenceEquals(Tree, other.Tree)
           && SymbolEqualityComparer.Default.Equals(Type, other.Type);

    public override bool Equals(object? obj) => obj is StaticExtensionScopeKey other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = SymbolEqualityComparer.Default.GetHashCode(Type);
            hash = hash * 31 + RuntimeHelpers.GetHashCode(Tree);
            hash = hash * 31 + NamespacePosition;
            hash = hash * 31 + TypeDeclarationPosition;
            return hash;
        }
    }
}

/// <summary>Memo key for an ordered list of type arguments.</summary>
internal readonly struct TypeListKey : System.IEquatable<TypeListKey>
{
    public TypeListKey(ImmutableArray<ITypeSymbol> types) => Types = types;

    public ImmutableArray<ITypeSymbol> Types { get; }

    public bool Equals(TypeListKey other)
    {
        if (Types.Length != other.Types.Length)
        {
            return false;
        }

        for (var i = 0; i < Types.Length; i++)
        {
            if (!SymbolEqualityComparer.IncludeNullability.Equals(Types[i], other.Types[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is TypeListKey other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            foreach (var type in Types)
            {
                hash = hash * 31 + SymbolEqualityComparer.IncludeNullability.GetHashCode(type);
            }

            return hash;
        }
    }
}
