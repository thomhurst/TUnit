using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Mocks.SourceGenerator.Extensions;
using TUnit.Mocks.SourceGenerator.Models;
using System.Collections.Immutable;
using System.Linq;

namespace TUnit.Mocks.SourceGenerator.Discovery;

internal static class MockTypeDiscovery
{
    /// <summary>
    /// Syntax predicate: quick check if a node might be a Mock.Of&lt;T&gt;(),
    /// MockRepository.Of&lt;T&gt;(), etc. Zero allocations - string comparison only.
    /// </summary>
    public static bool IsMockOfInvocation(SyntaxNode node, CancellationToken ct)
    {
        // Match: X.Of<T>() or X.Of<T>(behavior, args) etc.
        // where X can be "Mock" (static) or a MockRepository variable (instance).
        // Also match X.Wrap(instance) where T is inferred (IdentifierNameSyntax).
        if (node is not InvocationExpressionSyntax invocation)
            return false;

        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
            return false;

        // Generic name syntax: Mock.Of<T>(), Mock.Wrap<T>(instance)
        if (memberAccess.Name is GenericNameSyntax genericName)
        {
            var methodName = genericName.Identifier.ValueText;
            return methodName is "Of" or "OfDelegate" or "Wrap";
        }

        // Simple name syntax: Mock.Wrap(instance) with type inference
        if (memberAccess.Name is IdentifierNameSyntax identifierName)
        {
            return identifierName.Identifier.ValueText is "Wrap";
        }

        return false;
    }

    /// <summary>
    /// Semantic transform: resolve the type argument(s) and build MockTypeModel(s).
    /// For multi-interface calls (Mock.Of&lt;T1, T2&gt;()), returns both a single-type model
    /// (for setup/verify generation) and a multi-type model (for impl/factory generation).
    /// </summary>
    public static ImmutableArray<MockTypeModel> TransformToModels(GeneratorSyntaxContext context, CancellationToken ct)
    {
        using var aliasScope = ExternAliasQualification.Enter(context.SemanticModel.Compilation);
        var invocation = (InvocationExpressionSyntax)context.Node;

        var symbolInfo = context.SemanticModel.GetSymbolInfo(invocation, ct);

        // When the interface has static abstract members, CS8920 prevents normal symbol
        // resolution (OverloadResolutionFailure). Fall back to CandidateSymbols.
        IMethodSymbol? method = symbolInfo.Symbol as IMethodSymbol;
        if (method is null && symbolInfo.CandidateReason == CandidateReason.OverloadResolutionFailure)
        {
            method = symbolInfo.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
        }

        if (method is null)
            return ImmutableArray<MockTypeModel>.Empty;

        // Verify this is TUnit.Mocks.Mock.Of<T>() or TUnit.Mocks.MockRepository.Of<T>()
        var containingTypeName = method.ContainingType?.Name;
        if ((containingTypeName != "Mock" && containingTypeName != "MockRepository") ||
            !IsTUnitMocksNamespace(method.ContainingNamespace))
            return ImmutableArray<MockTypeModel>.Empty;

        var isDelegateMock = method.Name == "OfDelegate";
        var isWrapMock = method.Name == "Wrap";

        if (method.TypeArguments.Length == 0)
            return ImmutableArray<MockTypeModel>.Empty;

        var typeToMock = method.TypeArguments[0];
        if (typeToMock is not INamedTypeSymbol namedType)
            return ImmutableArray<MockTypeModel>.Empty;

        // Skip error types (unresolvable type arguments, e.g. referencing a generated bridge type)
        if (namedType.TypeKind == TypeKind.Error)
            return ImmutableArray<MockTypeModel>.Empty;

        // Get the compilation and assembly for accessibility checks and namespace conflict detection
        var compilation = context.SemanticModel.Compilation;
        var compilationAssembly = compilation.Assembly;

        // Delegate mocking
        if (isDelegateMock)
        {
            if (namedType.TypeKind != TypeKind.Delegate)
                return ImmutableArray<MockTypeModel>.Empty;

            var delegateModel = BuildDelegateTypeModel(namedType, compilation);
            return delegateModel is not null
                ? ImmutableArray.Create(delegateModel)
                : ImmutableArray<MockTypeModel>.Empty;
        }

        // Wrap mock: generates a wrapper around a real instance
        if (isWrapMock)
        {
            // Wrap only works with classes (not interfaces, not sealed, not structs)
            if (namedType.TypeKind != TypeKind.Class || namedType.IsSealed || namedType.IsValueType)
                return ImmutableArray<MockTypeModel>.Empty;

            var wrapModel = BuildSingleTypeModel(
                namedType,
                isPartialMock: true,
                compilationAssembly,
                compilation,
                isWrapMock: true,
                cancellationToken: ct);
            if (wrapModel is null)
                return ImmutableArray<MockTypeModel>.Empty;

            return ImmutableArray.Create(wrapModel);
        }

        // Can't mock sealed classes or structs (analyzers catch this, but skip generation)
        if (namedType.IsSealed)
            return ImmutableArray<MockTypeModel>.Empty;
        if (namedType.IsValueType)
            return ImmutableArray<MockTypeModel>.Empty;

        // Single-type mock: build one model + transitive interface return types
        // Partial mock behavior is determined by type kind — classes get partial mocks automatically.
        var isPartialMock = namedType.TypeKind == TypeKind.Class;

        if (method.TypeArguments.Length == 1)
        {
            return BuildModelWithTransitiveDependencies(
                NormalizeSingleMockType(namedType),
                isPartialMock,
                compilationAssembly,
                compilation,
                ct);
        }

        // Every Mock.Of<T1, T2, ...>() site naming the same combination produces the same models.
        var cache = MockDiscoveryCache.For(compilation).MultiTypeModels;
        var key = new TypeListKey(method.TypeArguments);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        return cache.GetOrAdd(key, BuildMultiTypeModels(
            namedType, method.TypeArguments, isPartialMock, compilationAssembly, compilation, ct));
    }

    private static ImmutableArray<MockTypeModel> BuildMultiTypeModels(
        INamedTypeSymbol namedType,
        ImmutableArray<ITypeSymbol> typeArguments,
        bool isPartialMock,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        CancellationToken ct)
    {
        // Multi-type mock: validate additional type args are all interfaces
        var additionalTypes = new List<INamedTypeSymbol>();
        for (int i = 1; i < typeArguments.Length; i++)
        {
            if (typeArguments[i] is not INamedTypeSymbol additionalType)
                return ImmutableArray<MockTypeModel>.Empty;
            if (additionalType.TypeKind != TypeKind.Interface)
                return ImmutableArray<MockTypeModel>.Empty;
            // The impl lists every additional interface in its base-type list, so one the
            // compilation can't implement takes the whole combo down with it (CS0535) — the same
            // reason BuildSingleTypeModel drops the primary. TM007 reports it at the call site.
            if (!InterfaceImplementability.CanBeImplemented(additionalType, compilation))
                return ImmutableArray<MockTypeModel>.Empty;
            additionalTypes.Add(additionalType);
        }

        // Build single-type model for primary type (generates setup/verify/raise)
        var singleTypeModel = BuildSingleTypeModel(
            namedType,
            isPartialMock,
            compilationAssembly,
            compilation,
            isWrapMock: false,
            cancellationToken: ct);
        if (singleTypeModel is null)
            return ImmutableArray<MockTypeModel>.Empty;

        // Transitive auto-mock factories over the primary AND additional interfaces — without
        // these, members returning user interfaces reference CreateAutoMock factories that are
        // never generated when only Mock.Of<T1,T2>() appears in the assembly.
        var visited = new HashSet<string>();
        var transitiveModels = DiscoverTransitiveInterfaceTypes(
            namedType, visited, compilationAssembly, compilation, ct);
        foreach (var additionalType in additionalTypes)
        {
            transitiveModels.AddRange(DiscoverTransitiveInterfaceTypes(
                additionalType, visited, compilationAssembly, compilation, ct));
        }

        // Build multi-type model (generates impl + factory)
        var allTypes = new[] { namedType }.Concat(additionalTypes).ToArray();
        var (methods, properties, events) = MemberDiscovery.DiscoverMembersFromMultipleTypes(allTypes, compilationAssembly, compilation);

        var additionalInterfaceNames = ImmutableArray.CreateBuilder<string>(additionalTypes.Count);
        foreach (var t in additionalTypes)
        {
            additionalInterfaceNames.Add(t.GetFullyQualifiedName());
        }

        var multiTypeModel = new MockTypeModel
        {
            FullyQualifiedName = namedType.GetFullyQualifiedName(),
            Name = namedType.Name,
            Namespace = namedType.ContainingNamespace?.ToDisplayString() ?? "",
            IsInterface = namedType.TypeKind == TypeKind.Interface,
            IsAbstract = namedType.IsAbstract,
            IsPartialMock = isPartialMock,
            Methods = methods,
            Properties = properties,
            Events = events,
            AllInterfaces = new EquatableArray<string>(
                namedType.AllInterfaces
                    .Select(i => i.GetFullyQualifiedName())
                    .ToImmutableArray()
            ),
            AdditionalInterfaceNames = new EquatableArray<string>(additionalInterfaceNames.MoveToImmutable()),
            Constructors = singleTypeModel.Constructors,
            HasStaticAbstractMembers = methods.Any(m => m.IsStaticAbstract) || properties.Any(p => p.IsStaticAbstract) || events.Any(e => e.IsStaticAbstract),
            // The secondary setup extensions surface additional-interface types in public
            // signatures, so the whole multi model must drop to internal if ANY type is.
            IsPublic = TypeAccessibility.IsEffectivelyPublic(namedType) && additionalTypes.All(TypeAccessibility.IsEffectivelyPublic),
            UseFallbackNamespace = singleTypeModel.UseFallbackNamespace
        };

        // Per additional interface: compute the standalone→union member-ID map (registered on the
        // engine by the factory) and build the pair model that generates the shared setup surface.
        // A reused primary surface carries the referenced assembly's member ids, so the union's
        // primary-part slots must be remapped to dispatch those same ids before the maps are
        // computed against them.
        multiTypeModel = MockSurfaceReuse.RemapUnionForReusedPrimary(multiTypeModel, singleTypeModel, compilation);
        var surfaceContext = SecondarySurfaceFactory.CreateContext(multiTypeModel, singleTypeModel);
        var mapsBuilder = ImmutableArray.CreateBuilder<EquatableArray<int>>(additionalTypes.Count);
        var pairModels = new List<MockTypeModel>();
        var pairSurfaces = new List<(MockTypeModel Model, EquatableArray<int> MemberIdMap)>();
        foreach (var additionalType in additionalTypes)
        {
            var standalone = BuildSingleTypeModel(
                additionalType,
                isPartialMock: false,
                compilationAssembly,
                compilation,
                isWrapMock: false,
                cancellationToken: ct);
            if (standalone is null)
            {
                mapsBuilder.Add(EquatableArray<int>.Empty);
                continue;
            }

            var memberIdMap = SecondarySurfaceFactory.ComputeMemberIdMap(standalone, surfaceContext);
            mapsBuilder.Add(memberIdMap);

            var pairModel = SecondarySurfaceFactory.BuildPairModel(
                standalone, singleTypeModel, additionalType.GetFullyQualifiedName(), surfaceContext);
            if (pairModel is not null)
            {
                pairModels.Add(pairModel);
                pairSurfaces.Add((pairModel, memberIdMap));
            }
        }

        multiTypeModel = SecondarySurfaceFactory.BindOutRefSetterDelegates(
            multiTypeModel, singleTypeModel, surfaceContext, pairSurfaces);
        multiTypeModel = multiTypeModel with
        {
            SecondaryMemberIdMaps = new EquatableArray<EquatableArray<int>>(mapsBuilder.MoveToImmutable())
        };

        var resultBuilder = ImmutableArray.CreateBuilder<MockTypeModel>(2 + pairModels.Count + transitiveModels.Count);
        resultBuilder.Add(singleTypeModel);
        resultBuilder.Add(multiTypeModel);
        resultBuilder.AddRange(pairModels);
        resultBuilder.AddRange(transitiveModels);
        return resultBuilder.MoveToImmutable();
    }

    /// <summary>
    /// Walks the members of a type and discovers interface return types that need mock factories
    /// generated for auto-mocking support. Recurses over the full transitive closure; the
    /// <paramref name="visited"/> set both prevents cycles and bounds the walk to the finite set
    /// of distinct reachable interfaces. The closure must be complete — every auto-mockable return
    /// type that a generated impl references must itself be generated, otherwise the boundary type
    /// references a factory that was never emitted (CS0400). See issue #6264.
    /// </summary>
    internal static List<MockTypeModel> DiscoverTransitiveInterfaceTypes(
        INamedTypeSymbol type,
        HashSet<string> visited,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        var results = new List<MockTypeModel>();
        // Mark the entry type as visited so a member returning it (a self-cycle) is skipped.
        visited.Add(NormalizeTransitiveInterfaceReturnType(type).GetFullyQualifiedName());
        CollectTransitiveInterfaceTypes(
            type, visited, results, compilationAssembly, compilation, cancellationToken);
        return results;
    }

    /// <summary>
    /// Recursive worker for <see cref="DiscoverTransitiveInterfaceTypes"/>. Appends directly into
    /// the shared <paramref name="results"/> accumulator (no per-frame list / merge) and records
    /// each discovered type in <paramref name="visited"/> before recursing.
    /// </summary>
    private static void CollectTransitiveInterfaceTypes(
        INamedTypeSymbol type, HashSet<string> visited, List<MockTypeModel> results,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        // Collect all members from the type, its base classes and its interfaces. Inherited class
        // members are overridden by the generated mock and reference their return type's factory too,
        // but only those member discovery actually overrides: overridable and accessible from this
        // compilation (an inaccessible member's return type may itself be unnameable here, CS0122).
        var members = new List<ISymbol>(type.GetMembers());
        for (var baseType = type.BaseType; baseType is { SpecialType: not SpecialType.System_Object }; baseType = baseType.BaseType)
        {
            members.AddRange(baseType.GetMembers().Where(m =>
                (m.IsVirtual || m.IsAbstract || m.IsOverride)
                && !m.IsSealed
                && m.DeclaredAccessibility != Accessibility.Private
                && MemberDiscovery.IsMemberAccessible(m, compilationAssembly)));
        }
        foreach (var iface in type.AllInterfaces)
        {
            members.AddRange(iface.GetMembers());
        }

        foreach (var member in members)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Skip static members — static abstract return types should not be auto-mocked
            if (member.IsStatic) continue;

            ITypeSymbol? returnType = member switch
            {
                IMethodSymbol m when !m.ReturnsVoid => m.ReturnType,
                IPropertySymbol p => p.Type,
                _ => null
            };

            if (returnType is null) continue;

            // Unwrap Task<T>/ValueTask<T> to get the inner type
            returnType = UnwrapAsyncType(returnType);

            if (returnType is not INamedTypeSymbol namedReturn) continue;
            if (namedReturn.TypeKind != TypeKind.Interface) continue;

            namedReturn = NormalizeTransitiveInterfaceReturnType(namedReturn);
            if (namedReturn.TypeKind != TypeKind.Interface)
                continue;

            // Skip BCL/system interfaces — they have members (indexers, explicit implementations)
            // that the mock generator cannot handle, and auto-mocking them is rarely useful.
            if (IsInFrameworkNamespace(namedReturn))
                continue;

            // Add returns false if already discovered/visited — skip without re-walking. Checked
            // before the static-abstract scan below: the same return type typically recurs across
            // many members, and a type that fails that scan fails it every time, so recording it
            // as visited first never changes which types are generated.
            if (!visited.Add(namedReturn.GetFullyQualifiedName())) continue;

            // Skip interfaces that have static abstract members — using them as type arguments
            // in Mock<T>/MockEngine<T> triggers CS8920 because the static abstract members
            // don't have a most specific implementation in the interface.
            if (HasStaticAbstractMembers(namedReturn))
                continue;

            var model = BuildSingleTypeModel(
                namedReturn,
                isPartialMock: false,
                compilationAssembly,
                compilation,
                isWrapMock: false,
                cancellationToken: cancellationToken);
            if (model is null) continue;

            results.Add(model);
            // Recurse into the transitive type's members, accumulating into the same list.
            CollectTransitiveInterfaceTypes(
                namedReturn, visited, results, compilationAssembly, compilation, cancellationToken);
        }
    }

    /// <summary>
    /// Unwraps Task&lt;T&gt; / ValueTask&lt;T&gt; to get the inner type T.
    /// Returns the original type if it's not an async wrapper.
    /// </summary>
    private static ITypeSymbol UnwrapAsyncType(ITypeSymbol type)
    {
        // Matches the definitions System.Threading.Tasks.Task<TResult> and ValueTask<TResult> by
        // name, without formatting the symbol to a display string for every member.
        if (type is INamedTypeSymbol { IsGenericType: true, Arity: 1, ContainingType: null } named
            && named.Name is ("Task" or "ValueTask")
            && named.ConstructedFrom.TypeParameters[0].Name == "TResult"
            && IsNamespace(named.ContainingNamespace, "Tasks", "Threading", "System"))
        {
            return named.TypeArguments[0];
        }
        return type;
    }

    /// <summary>
    /// True for types under the <c>System</c>, <c>Microsoft</c> or <c>Windows</c> root namespaces.
    /// </summary>
    private static bool IsInFrameworkNamespace(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace;
        if (ns is null || ns.IsGlobalNamespace)
            return false;

        while (ns.ContainingNamespace is { IsGlobalNamespace: false } parent)
        {
            ns = parent;
        }

        return ns.Name is "System" or "Microsoft" or "Windows";
    }

    private static bool IsTUnitMocksNamespace(INamespaceSymbol? ns)
        => IsNamespace(ns, "Mocks", "TUnit");

    /// <summary>
    /// True when <paramref name="ns"/> is exactly the namespace whose segments, innermost first,
    /// are <paramref name="segmentsInnermostFirst"/>.
    /// </summary>
    private static bool IsNamespace(INamespaceSymbol? ns, params string[] segmentsInnermostFirst)
    {
        foreach (var segment in segmentsInnermostFirst)
        {
            if (ns is null || ns.IsGlobalNamespace || ns.Name != segment)
                return false;
            ns = ns.ContainingNamespace;
        }

        return ns is { IsGlobalNamespace: true };
    }

    /// <summary>
    /// Returns true if the interface (or any of its base interfaces) has static abstract members
    /// without a most specific implementation. Such interfaces cannot be used as generic type arguments
    /// (CS8920) and should not have transitive mock factories generated.
    /// </summary>
    private static bool HasStaticAbstractMembers(INamedTypeSymbol interfaceType)
    {
        // Check the interface itself
        foreach (var member in interfaceType.GetMembers())
        {
            if (member.IsStatic && member.IsAbstract)
                return true;
        }

        // Check all inherited interfaces
        foreach (var baseInterface in interfaceType.AllInterfaces)
        {
            foreach (var member in baseInterface.GetMembers())
            {
                if (member.IsStatic && member.IsAbstract)
                    return true;
            }
        }

        return false;
    }

    private static MockTypeModel? BuildDelegateTypeModel(INamedTypeSymbol delegateType, Compilation compilation)
    {
        var invokeMethod = delegateType.DelegateInvokeMethod;
        if (invokeMethod is null)
            return null;

        int memberIdCounter = 0;
        var methodModel = MemberDiscovery.CreateDelegateInvokeModel(invokeMethod, ref memberIdCounter, compilation);
        var delegateMethods = WithoutRefStructUnsafeAutoMocks(delegateType,
            new EquatableArray<MockMemberModel>(ImmutableArray.Create(methodModel)), EquatableArray<MockMemberModel>.Empty,
            EquatableArray<MockConstructorModel>.Empty);
        methodModel = delegateMethods.AsImmutableArray()[0];

        var model = new MockTypeModel
        {
            FullyQualifiedName = delegateType.GetFullyQualifiedName(),
            OpenGenericTypeOfExpression = delegateType.GetOpenGenericTypeOfExpression(),
            Name = delegateType.Name,
            Namespace = delegateType.ContainingNamespace?.ToDisplayString() ?? "",
            IsInterface = false,
            IsAbstract = false,
            IsPartialMock = false,
            IsDelegateType = true,
            TypeParameters = new EquatableArray<MockTypeParameterModel>(GetTypeParameterModels(delegateType, compilation, [methodModel], [], [])),
            Methods = new EquatableArray<MockMemberModel>(ImmutableArray.Create(methodModel)),
            Properties = EquatableArray<MockMemberModel>.Empty,
            Events = EquatableArray<MockEventModel>.Empty,
            AllInterfaces = EquatableArray<string>.Empty,
            IsPublic = TypeAccessibility.IsEffectivelyPublic(delegateType),
            UseFallbackNamespace = MockNamespaceConflictDetector.HasConflict(compilation, delegateType),
        };

        // Same cross-assembly reuse as regular mocks — see CreateSingleTypeModel.
        return MockSurfaceReuse.Decide(model, delegateType, compilation);
    }

    private static ImmutableArray<MockTypeModel> BuildModelWithTransitiveDependencies(
        INamedTypeSymbol namedType,
        bool isPartialMock,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        var cache = MockDiscoveryCache.For(compilation).ModelsWithTransitiveDependencies;
        var key = new SingleTypeKey(namedType, isPartialMock, isWrapMock: false);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        return cache.GetOrAdd(key, CreateModelWithTransitiveDependencies(
            namedType, isPartialMock, compilationAssembly, compilation, cancellationToken));
    }

    private static ImmutableArray<MockTypeModel> CreateModelWithTransitiveDependencies(
        INamedTypeSymbol namedType,
        bool isPartialMock,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        var model = BuildSingleTypeModel(
            namedType,
            isPartialMock,
            compilationAssembly,
            compilation,
            isWrapMock: false,
            cancellationToken: cancellationToken);
        if (model is null)
            return ImmutableArray<MockTypeModel>.Empty;

        var visited = new HashSet<string>();
        var transitiveModels = DiscoverTransitiveInterfaceTypes(
            namedType, visited, compilationAssembly, compilation, cancellationToken);

        if (transitiveModels.Count == 0)
            return ImmutableArray.Create(model);

        var builder = ImmutableArray.CreateBuilder<MockTypeModel>(1 + transitiveModels.Count);
        builder.Add(model);
        builder.AddRange(transitiveModels);
        return builder.MoveToImmutable();
    }

    private static MockTypeModel? BuildSingleTypeModel(
        INamedTypeSymbol namedType,
        bool isPartialMock,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        bool isWrapMock,
        CancellationToken cancellationToken)
    {
        // The model depends only on the symbol, the mode flags and the compilation
        // (compilationAssembly is always compilation.Assembly), so it is shared by every call
        // site and every transitive walk that reaches the same type.
        var cache = MockDiscoveryCache.For(compilation).SingleTypeModels;
        var key = new SingleTypeKey(namedType, isPartialMock, isWrapMock);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        return cache.GetOrAdd(key, CreateSingleTypeModel(
            namedType, isPartialMock, compilationAssembly, compilation, isWrapMock, cancellationToken));
    }

    private static MockTypeModel? CreateSingleTypeModel(
        INamedTypeSymbol namedType,
        bool isPartialMock,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        bool isWrapMock,
        CancellationToken cancellationToken)
    {
        // An interface with abstract members this compilation can't access (e.g. `internal`
        // members declared in another assembly) cannot be implemented by any type we could emit,
        // so generating a mock for it is guaranteed CS0535. Drop it — for a directly requested
        // mock the TM007 analyzer reports the reason at the call site, and members returning it
        // fall back to a plain default (GetAutoMockFactoryMethod applies the same rule).
        // See issue #6491.
        if (!InterfaceImplementability.CanBeImplemented(namedType, compilation))
            return null;

        var (methods, properties, events) = MemberDiscovery.DiscoverMembers(namedType, compilationAssembly, compilation);

        // Discover constructors for partial mocks of classes
        var constructors = isPartialMock && namedType.TypeKind == TypeKind.Class
            ? MemberDiscovery.DiscoverConstructors(
                namedType,
                compilation,
                requiresFactoryAccessibleParameterTypes: !isWrapMock,
                cancellationToken: cancellationToken)
            : EquatableArray<MockConstructorModel>.Empty;

        var safeMethods = WithoutRefStructUnsafeAutoMocks(namedType, methods, properties, constructors);
        properties = WithoutRefStructUnsafeAutoMocks(namedType, properties, methods, constructors);
        methods = safeMethods;

        var model = new MockTypeModel
        {
            FullyQualifiedName = namedType.GetFullyQualifiedName(),
            OpenGenericTypeOfExpression = namedType.GetOpenGenericTypeOfExpression(),
            Name = namedType.Name,
            Namespace = namedType.ContainingNamespace?.ToDisplayString() ?? "",
            IsInterface = namedType.TypeKind == TypeKind.Interface,
            IsAbstract = namedType.IsAbstract,
            IsPartialMock = isPartialMock,
            IsWrapMock = isWrapMock,
            IsUnboundGenericType = namedType.IsUnboundGenericType,
            TypeParameters = new EquatableArray<MockTypeParameterModel>(GetTypeParameterModels(namedType, compilation, methods, properties, constructors)),
            Methods = methods,
            Properties = properties,
            Events = events,
            AllInterfaces = new EquatableArray<string>(
                namedType.AllInterfaces
                    .Select(i => i.GetFullyQualifiedName())
                    .ToImmutableArray()
            ),
            Constructors = constructors,
            HasStaticAbstractMembers = methods.Any(m => m.IsStaticAbstract) || properties.Any(p => p.IsStaticAbstract) || events.Any(e => e.IsStaticAbstract),
            ExistingStaticExtensionOverloads = GetExistingStaticExtensionOverloads(namedType, compilation),
            IsPublic = TypeAccessibility.IsEffectivelyPublic(namedType),
            UseFallbackNamespace = MockNamespaceConflictDetector.HasConflict(compilation, namedType)
        };

        // The member surface class this model would emit may already be declared by a referenced
        // assembly that mocks the same type; emitting a second copy makes every setup call
        // ambiguous (CS0121). Whether the referenced surface may be reused instead — and this
        // model's member ids remapped onto it — is decided by MockSurfaceReuse from a surface
        // fingerprint, the mocked type's symbol identity, and the cross-assembly contracts reuse
        // depends on. See MockTypeModel.MemberSurfaceDeclaredElsewhere.
        return MockSurfaceReuse.Decide(model, namedType, compilation);
    }

    /// <summary>
    /// The overload keys (<see cref="Builders.MockStaticExtensionBuilder.GetOverloadKey"/>) of the
    /// <c>T.Mock(...)</c> members an existing <c>TUnit.Mocks.*_MockStaticExtension</c> already
    /// declares for <paramref name="type"/>. The answer covers the whole compilation, not one call
    /// site, so every request for the type yields the same model. Each existing member is matched
    /// to <c>Mock()</c> or to a constructor by parameter types, which ignores nullable annotations
    /// exactly as overload identity does.
    /// </summary>
    private static EquatableArray<string> GetExistingStaticExtensionOverloads(INamedTypeSymbol type, Compilation compilation)
    {
        var existing = MockDiscoveryCache.For(compilation).GetExistingStaticExtensionMocks(type, compilation);
        if (existing.Count == 0)
            return EquatableArray<string>.Empty;

        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var member in existing)
        {
            var parameters = member.Parameters;
            var withBehavior = parameters.Length > 0
                && parameters[parameters.Length - 1] is { RefKind: RefKind.None, Type: INamedTypeSymbol
                {
                    Name: "MockBehavior",
                    ContainingNamespace: { Name: "Mocks", ContainingNamespace: { Name: "TUnit", ContainingNamespace.IsGlobalNamespace: true } }
                } };
            var count = withBehavior ? parameters.Length - 1 : parameters.Length;

            if (count == 0)
            {
                keys.Add(Builders.MockStaticExtensionBuilder.GetOverloadKey([], withBehavior));
                continue;
            }

            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.Parameters.Length != count)
                    continue;

                var matches = true;
                for (var i = 0; i < count && matches; i++)
                {
                    matches = ctor.Parameters[i].RefKind == parameters[i].RefKind
                        && SymbolEqualityComparer.Default.Equals(ctor.Parameters[i].Type, parameters[i].Type);
                }

                if (matches)
                {
                    keys.Add(Builders.MockStaticExtensionBuilder.GetOverloadKey(
                        ctor.Parameters.Select(p => (p.GetParameterDirection(), p.Type.GetFullyQualifiedNameWithNullability())),
                        withBehavior));
                }
            }
        }

        return new EquatableArray<string>(keys.ToImmutableArray());
    }

    private static INamedTypeSymbol NormalizeSingleMockType(INamedTypeSymbol namedType)
    {
        return namedType.TypeKind == TypeKind.Interface && namedType.IsGenericType
            ? namedType.OriginalDefinition
            : namedType;
    }

    private static INamedTypeSymbol NormalizeTransitiveInterfaceReturnType(INamedTypeSymbol namedType)
    {
        return namedType.TypeKind == TypeKind.Interface && namedType.IsGenericType
            ? namedType.OriginalDefinition
            : namedType;
    }

    private static ImmutableArray<MockTypeParameterModel> GetTypeParameterModels(INamedTypeSymbol namedType, Compilation compilation,
        IEnumerable<MockMemberModel> methods, IEnumerable<MockMemberModel> properties, IEnumerable<MockConstructorModel> constructors)
    {
        if (!ContainsTypeParameters(namedType))
            return ImmutableArray<MockTypeParameterModel>.Empty;

        return GetAllTypeParameters(namedType)
            .Select(tp => new MockTypeParameterModel
            {
                Name = tp.Name,
                // The implementation boxes argument and return values, and the setup surface wraps
                // them in Arg<T> and call types, none of which can hold a ref struct. Keep
                // 'allows ref struct' only when no method, property, indexer or constructor takes or
                // returns a value of the type parameter itself, so IComparer<T> compiles (#8166) while
                // a mock that only uses it inside a boxable type, such as an event or a delegate
                // property, can still be closed over a ref struct (#6808).
                Constraints = tp.GetGenericConstraints(
                    includeAllowsRefStruct: !HasValueOfTypeParameter(tp.Name, methods, properties, constructors)),
                DynamicallyAccessedMembersAttribute = tp.GetDynamicallyAccessedMembersAttribute(compilation),
                HasReferenceTypeConstraint = tp.HasReferenceTypeConstraint,
                IsReferenceType = tp.IsReferenceType,
                HasValueTypeConstraint = tp.HasValueTypeConstraint,
                HasAnnotatedNullableUsage = false,
                // The raiser interfaces restate this clause on their own declarations; a constraint
                // naming an internal type cannot sit on a public interface (CS0703), so
                // EventRaiserBuilder keeps those contracts internal, like it does for internal
                // raise parameter types (#7974 review).
                ConstraintsPubliclyNameable = tp.ConstraintTypes.All(TypeAccessibility.IsEffectivelyPublic)
            })
            .ToImmutableArray();
    }

    /// <summary>
    /// Removes the auto-mock factory from members that would close a returned interface's factory
    /// over a type parameter that keeps <c>allows ref struct</c> here, when that factory drops it
    /// because the returned interface takes the type parameter by value (#8170). Such a member
    /// returns its default instead of an automatic mock; it can still be configured with Returns.
    /// </summary>
    private static EquatableArray<MockMemberModel> WithoutRefStructUnsafeAutoMocks(INamedTypeSymbol namedType,
        EquatableArray<MockMemberModel> members, EquatableArray<MockMemberModel> otherMembers,
        EquatableArray<MockConstructorModel> constructors)
    {
        if (!members.Any(m => m.AutoMockByValueTypeParameters.Length > 0))
            return members;

        var all = members.Concat(otherMembers).ToArray();
        var refStructTypeParameters = GetAllTypeParameters(namedType)
            .Where(tp => tp.AllowsRefStruct() && !HasValueOfTypeParameter(tp.Name, all, [], constructors))
            .Select(tp => tp.Name)
            .ToImmutableHashSet();

        if (refStructTypeParameters.Count == 0)
            return members;

        return new EquatableArray<MockMemberModel>(members
            .Select(m => m.AutoMockByValueTypeParameters.Any(refStructTypeParameters.Contains)
                ? m with { AutoMockFactoryMethod = null }
                : m)
            .ToImmutableArray());
    }

    private static bool HasValueOfTypeParameter(string typeParameterName, IEnumerable<MockMemberModel> methods,
        IEnumerable<MockMemberModel> properties, IEnumerable<MockConstructorModel> constructors)
    {
        // Only a value of the type parameter itself can be a ref struct. Any other type that names it
        // (a delegate, Func<T>, IEnumerable<T>) is a class or interface and boxes safely; a ref struct
        // that names it is already handled as a ref struct parameter.
        bool IsValue(string type) => type == typeParameterName || type == typeParameterName + "?";
        bool MemberHasValue(MockMemberModel member)
            => IsValue(member.ReturnType) || member.Parameters.Any(p => IsValue(p.FullyQualifiedType));

        return methods.Any(MemberHasValue)
            || properties.Any(MemberHasValue)
            || constructors.Any(ctor => ctor.Parameters.Any(p => IsValue(p.FullyQualifiedType)));
    }

    private static IEnumerable<ITypeParameterSymbol> GetAllTypeParameters(INamedTypeSymbol namedType)
    {
        if (namedType.ContainingType is { } containingType)
        {
            foreach (var typeParameter in GetAllTypeParameters(containingType))
            {
                yield return typeParameter;
            }
        }

        foreach (var typeParameter in namedType.TypeParameters)
        {
            yield return typeParameter;
        }
    }

    private static bool ContainsTypeParameters(ITypeSymbol type)
    {
        return type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => ContainsTypeParameters(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameters),
            IPointerTypeSymbol pointer => ContainsTypeParameters(pointer.PointedAtType),
            _ => false
        };
    }

    // ─── Closed generic registrations (#7027) ─────────────────────────

    /// <summary>
    /// Semantic transform: for <c>Mock.Of&lt;IFoo&lt;int&gt;&gt;()</c> (and <c>MockRepository.Of</c>),
    /// returns the closed interface so a closed factory can be registered ahead of time.
    /// </summary>
    public static ClosedGenericMockRegistration? TransformToClosedGenericRegistration(GeneratorSyntaxContext context, CancellationToken ct)
    {
        using var aliasScope = ExternAliasQualification.Enter(context.SemanticModel.Compilation);
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (context.SemanticModel.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol
            {
                Name: "Of",
                TypeArguments.Length: 1,
                ContainingType.Name: "Mock" or "MockRepository"
            } method
            || !IsTUnitMocksNamespace(method.ContainingNamespace))
        {
            return null;
        }

        return CreateClosedGenericRegistration(method.TypeArguments[0], context.SemanticModel.Compilation);
    }

    /// <summary>
    /// Closed generic registrations for <c>[assembly: GenerateMock(typeof(IFoo&lt;int&gt;))]</c>.
    /// </summary>
    public static EquatableArray<ClosedGenericMockRegistration> TransformGenerateMockAttributeToClosedGenericRegistrations(
        GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        using var aliasScope = ExternAliasQualification.Enter(context.SemanticModel.Compilation);
        var registrations = ImmutableArray.CreateBuilder<ClosedGenericMockRegistration>();
        foreach (var attr in context.Attributes)
        {
            if (attr.AttributeClass?.Name is not ("GenerateMockAttribute" or "GenerateMock")
                || !IsTUnitMocksNamespace(attr.AttributeClass?.ContainingNamespace)
                || attr.ConstructorArguments.Length != 1
                || attr.ConstructorArguments[0].Value is not ITypeSymbol type)
            {
                continue;
            }

            if (CreateClosedGenericRegistration(type, context.SemanticModel.Compilation) is { } registration)
            {
                registrations.Add(registration);
            }
        }

        return new EquatableArray<ClosedGenericMockRegistration>(registrations.ToImmutable());
    }

    private static ClosedGenericMockRegistration? CreateClosedGenericRegistration(ITypeSymbol type, Compilation compilation)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Interface, IsGenericType: true } namedType
            || !ContainsTypeParameters(namedType.OriginalDefinition))
        {
            return null;
        }

        // Containing types count too: Outer<T>.IInner<int> inside generic code is still open.
        var typeArguments = GetAllTypeArguments(namedType).ToImmutableArray();
        if (typeArguments.Any(IsOpen))
        {
            return null;
        }

        // The registration is emitted into a top-level generated class, so every type argument must
        // be nameable from there: private/protected nested types, file-local types and error types
        // are left to the reflection fallback rather than breaking the user's build.
        if (!compilation.IsSymbolAccessibleWithin(namedType, compilation.Assembly)
            || typeArguments.Any(static t => t.TypeKind == TypeKind.Error || IsOrContainsFileLocalType(t)))
        {
            return null;
        }

        return new ClosedGenericMockRegistration(
            namedType.OriginalDefinition.GetFullyQualifiedName(),
            namedType.GetFullyQualifiedName(),
            new EquatableArray<string>(typeArguments.Select(static t => t.GetFullyQualifiedName()).ToImmutableArray()));
    }

    private static IEnumerable<ITypeSymbol> GetAllTypeArguments(INamedTypeSymbol namedType)
    {
        if (namedType.ContainingType is { } containingType)
        {
            foreach (var typeArgument in GetAllTypeArguments(containingType))
            {
                yield return typeArgument;
            }
        }

        foreach (var typeArgument in namedType.TypeArguments)
        {
            yield return typeArgument;
        }
    }

    // Unlike ContainsTypeParameters, also walks containing types (Outer<T>.Nested as an argument).
    private static bool IsOpen(ITypeSymbol type)
    {
        return type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => IsOpen(array.ElementType),
            IPointerTypeSymbol pointer => IsOpen(pointer.PointedAtType),
            INamedTypeSymbol named => named.TypeArguments.Any(IsOpen)
                || (named.ContainingType is { } containing && IsOpen(containing)),
            _ => false
        };
    }

    private static bool IsOrContainsFileLocalType(ITypeSymbol type)
    {
        return type switch
        {
            IArrayTypeSymbol array => IsOrContainsFileLocalType(array.ElementType),
            INamedTypeSymbol named => named.IsFileLocal
                || (named.ContainingType is { } containing && IsOrContainsFileLocalType(containing))
                || named.TypeArguments.Any(IsOrContainsFileLocalType),
            _ => false
        };
    }

    // ─── T.Mock() static extension discovery ─────────────────────────

    /// <summary>
    /// Syntax predicate: matches any <c>X.Mock()</c> invocation.
    /// Works for both interfaces (e.g. <c>IFoo.Mock()</c>) and classes (e.g. <c>MyService.Mock()</c>).
    /// </summary>
    /// <remarks>
    /// This is intentionally only a cheap name gate. Whether the left-hand side is actually a
    /// mockable <em>type</em> (rather than a variable, field, namespace, or other expression) is
    /// decided in <see cref="TransformMockExtensionInvocation"/> off the resolved symbol — so the
    /// syntactic shape of the type reference doesn't matter. A simple name (<c>IFoo.Mock()</c>) and
    /// an alias parse as <see cref="IdentifierNameSyntax"/>, but a fully-qualified reference
    /// (<c>Namespace.IFoo.Mock()</c>) parses as a <see cref="MemberAccessExpressionSyntax"/> in
    /// expression position — gating on syntax kind here dropped that form. See issue #6298.
    /// </remarks>
    public static bool IsMockExtensionInvocation(SyntaxNode node, CancellationToken ct)
    {
        return node is InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax
            {
                Name: IdentifierNameSyntax { Identifier.ValueText: "Mock" }
            }
        };
    }

    /// <summary>
    /// Semantic transform: resolve the left-hand side of T.Mock() to a type symbol.
    /// If it's a mockable type (interface or non-sealed class), build a MockTypeModel for it.
    /// </summary>
    public static ImmutableArray<MockTypeModel> TransformMockExtensionInvocation(
        GeneratorSyntaxContext context, CancellationToken ct)
    {
        using var aliasScope = ExternAliasQualification.Enter(context.SemanticModel.Compilation);
        var invocation = (InvocationExpressionSyntax)context.Node;
        var memberAccess = (MemberAccessExpressionSyntax)invocation.Expression;

        // Resolve the LHS as a type only. GetSymbolInfo on an expression inside a member body binds
        // and nullable-analyzes the whole enclosing member, which made discovery cost scale with the
        // number of methods calling .Mock() rather than the number of mocked types (#7963).
        var namedType = ResolveLeftAsType(context.SemanticModel, memberAccess.Expression, ct);
        if (namedType is null)
            return ImmutableArray<MockTypeModel>.Empty;

        // Can't mock sealed classes, structs, or delegates via the extension
        if (namedType.IsValueType)
            return ImmutableArray<MockTypeModel>.Empty;
        if (namedType.IsSealed)
            return ImmutableArray<MockTypeModel>.Empty;
        if (namedType.TypeKind is not (TypeKind.Interface or TypeKind.Class))
            return ImmutableArray<MockTypeModel>.Empty;

        var compilation = context.SemanticModel.Compilation;

        // Skip if .Mock() already resolves to a generated specialization. The generated per-type
        // extension lives in a class named *_MockStaticExtension in the TUnit.Mocks namespace.
        // This covers both interfaces (wrapper return type in TUnit.Mocks.Generated) and
        // classes (Mock<T> return type in TUnit.Mocks). A generator never sees its own output,
        // so such an extension can only come from a referenced assembly or hand-written source
        // (in any namespace); checking the call is only worth it when the compilation can see one
        // at all.
        if (MockDiscoveryCache.For(compilation).MayReferenceGeneratedStaticExtensions(compilation))
        {
            if (BindsToExistingStaticExtension(context.SemanticModel, invocation, namedType, ct))
                return ImmutableArray<MockTypeModel>.Empty;
        }

        var isPartialMock = namedType.TypeKind == TypeKind.Class;
        var compilationAssembly = compilation.Assembly;
        return BuildModelWithTransitiveDependencies(
            NormalizeSingleMockType(namedType),
            isPartialMock,
            compilationAssembly,
            compilation,
            ct);
    }

    /// <summary>
    /// Resolves the left-hand side of <c>X.Mock()</c> to a named type without binding the
    /// enclosing member: the name is looked up as a type at its position, which is all discovery
    /// needs. Returns <see langword="null"/> when it is not a type, or when a variable, parameter
    /// or member of the same name shadows the type in that scope (it would bind to the value),
    /// except for the "Color Color" case where the value's type is that same type.
    /// </summary>
    private static INamedTypeSymbol? ResolveLeftAsType(
        SemanticModel semanticModel, ExpressionSyntax expression, CancellationToken ct)
    {
        // In expression position Namespace.IFoo parses as a member access, which type-only
        // binding rejects; rebuild it as the equivalent qualified name.
        var typeSyntax = AsTypeSyntax(expression);
        if (typeSyntax is null)
            return null;

        var position = expression.SpanStart;
        if (semanticModel.GetSpeculativeSymbolInfo(position, typeSyntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Symbol
            is not INamedTypeSymbol namedType)
            return null;

        ct.ThrowIfCancellationRequested();

        // Type-only lookup skips locals, parameters and members. If the leftmost name finds one,
        // the real binding resolves to that value unless it is a "Color Color" value whose type
        // is the type the name denotes.
        if (GetLeftmostName(typeSyntax) is IdentifierNameSyntax leftmost)
        {
            foreach (var symbol in semanticModel.LookupSymbols(position, name: leftmost.Identifier.ValueText))
            {
                if (symbol is ITypeSymbol or INamespaceSymbol or IAliasSymbol)
                    continue;

                var valueType = symbol switch
                {
                    ILocalSymbol local => local.Type,
                    IParameterSymbol parameter => parameter.Type,
                    IFieldSymbol field => field.Type,
                    IPropertySymbol property => property.Type,
                    IEventSymbol @event => @event.Type,
                    _ => null
                };

                var leftmostType = ReferenceEquals(leftmost, typeSyntax)
                    ? namedType
                    : semanticModel.GetSpeculativeSymbolInfo(position, leftmost, SpeculativeBindingOption.BindAsTypeOrNamespace).Symbol as ITypeSymbol;

                if (valueType is null
                    || leftmostType is null
                    || !SymbolEqualityComparer.Default.Equals(valueType, leftmostType))
                    return null;
            }
        }

        return namedType;
    }

    /// <summary>
    /// Whether <paramref name="invocation"/>, a <c>T.Mock(...)</c> call for <paramref name="type"/>,
    /// already binds to a <c>*_MockStaticExtension</c> member. Binding any expression inside a
    /// member body runs nullable analysis over that whole member, so a probe call
    /// <c>global::T.Mock()</c> is bound at the enclosing type declaration's name instead.
    /// Extension members resolve through the file's extern aliases, usings and enclosing
    /// namespaces, which are the same there, and locals, which could otherwise shadow the type,
    /// play no part once the receiver is qualified. The probe's answer therefore depends only on
    /// the type, the file, the enclosing namespace declaration and, through accessibility (an
    /// extension member can be private to the class that declares it), the type declaration it
    /// is bound at. It is memoized per compilation on those, so every call in one type
    /// declaration shares one probe.
    /// <para>
    /// The probe has no arguments, because the call's arguments can name locals. It decides a
    /// call without arguments exactly. A call with arguments may need an overload the existing
    /// extension lacks, such as a constructor added after that extension was generated, so when
    /// the probe sees an existing extension, that call is bound itself. It is bound too when the
    /// probe finds some other <c>Mock</c> member, such as a static method of the type itself:
    /// that member hides the extensions from the probe, but not from a call it cannot take.
    /// Generated extensions always declare <c>Mock()</c>, so the probe sees every one in scope
    /// and the costly bind stays limited to the rare types that have one or a <c>Mock</c> member
    /// of their own.
    /// </para>
    /// </summary>
    private static bool BindsToExistingStaticExtension(
        SemanticModel semanticModel, InvocationExpressionSyntax invocation, INamedTypeSymbol type, CancellationToken ct)
    {
        var typeDeclaration = invocation.FirstAncestorOrSelf<BaseTypeDeclarationSyntax>();
        if (typeDeclaration is null)
        {
            // Top-level statements have no declaration outside the synthesized entry point.
            return BindsToStaticExtensionMember(semanticModel, invocation, ct);
        }

        var key = new StaticExtensionScopeKey(
            type,
            invocation.SyntaxTree,
            typeDeclaration.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>()?.SpanStart ?? -1,
            typeDeclaration.SpanStart);

        var cache = MockDiscoveryCache.For(semanticModel.Compilation).StaticExtensionBindings;
        if (!cache.TryGetValue(key, out var probe))
        {
            var qualified = SyntaxFactory.ParseExpression(type.GetFullyQualifiedName() + ".Mock()");
            var info = semanticModel.GetSpeculativeSymbolInfo(
                typeDeclaration.Identifier.SpanStart, qualified, SpeculativeBindingOption.BindAsExpression);

            probe = IsStaticExtensionMember(info.Symbol)
                ? StaticExtensionProbe.Binds
                : info.CandidateSymbols.Any(IsStaticExtensionMember)
                    ? StaticExtensionProbe.Candidate
                    : info.Symbol is not null || !info.CandidateSymbols.IsEmpty
                        ? StaticExtensionProbe.OtherMember
                        : StaticExtensionProbe.None;

            ct.ThrowIfCancellationRequested();
            probe = cache.GetOrAdd(key, probe);
        }

        // The probe decides a call without arguments exactly.
        if (invocation.ArgumentList.Arguments.Count == 0)
            return probe == StaticExtensionProbe.Binds;

        // No Mock member at all, extension or not, is in scope: none can take the arguments either.
        if (probe == StaticExtensionProbe.None)
            return false;

        return BindsToStaticExtensionMember(semanticModel, invocation, ct);
    }

    private static bool BindsToStaticExtensionMember(
        SemanticModel semanticModel, InvocationExpressionSyntax invocation, CancellationToken ct)
        => IsStaticExtensionMember(semanticModel.GetSymbolInfo(invocation, ct).Symbol);

    private static bool IsStaticExtensionMember(ISymbol? symbol)
    {
        if (symbol is not IMethodSymbol)
            return false;

        // A C# 14 extension member's containing type is its unnamed extension(...) block; the
        // *_MockStaticExtension class is that block's containing type.
        for (var type = symbol.ContainingType; type is not null; type = type.ContainingType)
        {
            if (type.Name.EndsWith("_MockStaticExtension", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static TypeSyntax? AsTypeSyntax(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case TypeSyntax type:
                return type;
            case MemberAccessExpressionSyntax
            {
                RawKind: (int)SyntaxKind.SimpleMemberAccessExpression,
                Name: SimpleNameSyntax right
            } memberAccess when AsTypeSyntax(memberAccess.Expression) is NameSyntax left:
                return SyntaxFactory.QualifiedName(left, right);
            default:
                return null;
        }
    }

    private static SimpleNameSyntax? GetLeftmostName(TypeSyntax type)
    {
        while (true)
        {
            switch (type)
            {
                case QualifiedNameSyntax qualified:
                    type = qualified.Left;
                    break;
                case SimpleNameSyntax simple:
                    return simple;
                default:
                    // Alias-qualified (global::X), predefined and other forms cannot name a value.
                    return null;
            }
        }
    }

    // ─── [assembly: GenerateMock(typeof(T))] discovery ────────────────────

    /// <summary>
    /// Semantic transform for <c>[assembly: GenerateMock(typeof(T))]</c>.
    /// Extracts the type argument and pairs each model with its attribute location.
    /// </summary>
    public static EquatableArray<MockGenerationRequest> TransformGenerateMockAttribute(
        GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        using var aliasScope = ExternAliasQualification.Enter(context.SemanticModel.Compilation);
        // The target symbol for an assembly attribute is the assembly itself
        // The attribute constructor argument is typeof(T)
        var compilation = context.SemanticModel.Compilation;
        var compilationAssembly = compilation.Assembly;
        var requests = ImmutableArray.CreateBuilder<MockGenerationRequest>();
        foreach (var attr in context.Attributes)
        {
            if (attr.AttributeClass?.Name is not ("GenerateMockAttribute" or "GenerateMock"))
                continue;
            if (!IsTUnitMocksNamespace(attr.AttributeClass?.ContainingNamespace))
                continue;

            if (attr.ConstructorArguments.Length != 1)
                continue;

            var typeArg = attr.ConstructorArguments[0];
            if (typeArg.Value is not INamedTypeSymbol namedType)
                continue;

            // Can't mock sealed classes or structs
            if (namedType.IsSealed)
                continue;
            if (namedType.IsValueType)
                continue;

            var models = BuildModelWithTransitiveDependencies(
                NormalizeSingleMockType(namedType),
                isPartialMock: namedType.TypeKind == TypeKind.Class,
                compilationAssembly,
                compilation,
                ct);

            var location = attr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation()
                           ?? context.TargetNode.GetLocation();
            var sourceLocation = MockSourceLocation.From(location);
            foreach (var model in models)
            {
                requests.Add(new MockGenerationRequest(model, sourceLocation));
            }
        }

        return new EquatableArray<MockGenerationRequest>(requests.ToImmutable());
    }
}
