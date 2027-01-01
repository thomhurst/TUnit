using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Mocks.SourceGenerator.Builders;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Discovery;

/// <summary>
/// A deterministic description of the member surface a <c>_MockMemberExtensions</c> class
/// exposes: the mocked type's identity plus every member id it baked into extension bodies,
/// call-wrapper names and out/ref setter-delegate names.
/// <para>
/// The class emitting it is public, so a consumer compilation can read the constant off the
/// referenced symbol and compare it with the surface it was about to emit itself. When the two
/// agree — or agree after remapping this compilation's member ids onto the referenced surface's
/// ids — reuse is safe: the referenced extensions' literal ids, wrapper names and delegate names
/// address exactly the slots this compilation's implementation dispatches. When they don't, reuse
/// would silently retarget setups (#7974 reviews), so the consumer emits its own surface as before.
/// </para>
/// </summary>
internal static class MockSurfaceFingerprint
{
    /// <summary>The name of the <c>public const string</c> field every extension class carries.</summary>
    public const string FieldName = "MemberSurfaceFingerprint";

    // A mocked member sharing a candidate's name would make the generated extension collide with
    // the const inside the extension class (CS0102), so emitters take the first candidate no
    // member claims (ChooseFieldName) and readers try every candidate in order (ReadFingerprint).
    // A reader that exhausts its candidates finds nothing and refuses reuse — the safe fallback.
    public static readonly ImmutableArray<string> CandidateFieldNames =
        ImmutableArray.Create(FieldName, $"{FieldName}2", $"{FieldName}3", $"{FieldName}4", $"{FieldName}5");

    /// <summary>
    /// Picks the fingerprint field name for an extension class: the first candidate none of the
    /// model's members (or their generated extension names) would collide with.
    /// </summary>
    public static string ChooseFieldName(MockTypeModel model)
    {
        var taken = CollectEmittedNames(model);
        foreach (var candidate in CandidateFieldNames)
        {
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }

        // Exhausting every candidate would need a mocked type declaring members named
        // MemberSurfaceFingerprint through MemberSurfaceFingerprint5 — keep the primary name.
        return FieldName;
    }

    /// <summary>Every identifier the extension class can emit for this model's members.</summary>
    private static HashSet<string> CollectEmittedNames(MockTypeModel model)
    {
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "Item", "SetItem", // indexer extension pairs
            "__Id",            // secondary surface's member-id resolver
        };

        foreach (var method in model.Methods)
        {
            names.Add(method.Name);
        }

        foreach (var property in model.Properties)
        {
            names.Add(property.Name);
        }

        foreach (var evt in model.Events)
        {
            names.Add(evt.Name);
            names.Add($"Raise{evt.Name}");
        }

        return names;
    }

    // Bumped whenever the encoding below changes meaning; consumers only reuse surfaces whose
    // format version they understand (string comparison covers this).
    private const string Version = "mock-surface-v1";

    public static string Of(MockTypeModel model)
    {
        // (sortKey, text) pairs. Sorting is total and deterministic, so two compilations that see
        // the same type produce byte-identical fingerprints even if their discovery walks differ.
        // Only members the surface actually emits are fingerprinted: a member omitted from the
        // extensions (e.g. one whose signature type is inaccessible from this assembly, or a
        // shared-slot alias indexer) bakes no id into the emitted class, and naming it here would
        // leak it into the surface's text — which tests (and users) hold to omit such members.
        var entries = new List<(int Order, string Text)>();

        foreach (var method in model.Methods.Where(MockMembersBuilder.IsConfigurableMethod))
        {
            entries.Add((method.MemberId, FormattableString.Invariant($"M{method.MemberId}:{GetMethodKey(method)}")));
        }

        foreach (var property in MockMembersBuilder.SurfaceProperties(model))
        {
            entries.Add((property.MemberId, FormattableString.Invariant($"P{property.MemberId}:{GetPropertyKey(property)}")));
            if (property.HasSetter)
            {
                entries.Add((property.SetterMemberId, FormattableString.Invariant($"S{property.SetterMemberId}:{GetPropertyKey(property)}")));
            }
        }

        entries.Sort(static (left, right) =>
        {
            var order = left.Order.CompareTo(right.Order);
            return order != 0 ? order : string.CompareOrdinal(left.Text, right.Text);
        });

        var events = model.Events
            .Where(MockMembersBuilder.IsEmittedOnMemberSurface)
            .Select(evt => $"E:{evt.Name}|{evt.EventHandlerType}")
            .OrderBy(static text => text, StringComparer.Ordinal);

        return $"{Version};t={model.FullyQualifiedName};{string.Join(";", entries.Select(entry => entry.Text))};{string.Join(";", events)}";
    }

    /// <summary>Identity of one method slot, independent of its id.</summary>
    public static string GetMethodKey(MockMemberModel method)
        => FormattableString.Invariant($"{method.Name}`{method.TypeParameters.Length}({EncodeParameters(method.Parameters)})|{method.ReturnType}");

    /// <summary>Identity of one property/indexer slot, independent of its ids.</summary>
    public static string GetPropertyKey(MockMemberModel property)
        => FormattableString.Invariant($"{property.Name}[{EncodeParameters(property.Parameters)}]|{property.ReturnType}");

    // Parameter lists are joined with '~' rather than ';': ';' separates the fingerprint's
    // top-level sections, and type display strings (which may name generic types) contain
    // neither '~' nor ';', so parsing stays unambiguous.
    private static string EncodeParameters(EquatableArray<MockParameterModel> parameters)
        => string.Join("~", parameters.Select(p => FormattableString.Invariant($"{(int)p.Direction}:{p.FullyQualifiedType}")));

    /// <summary>
    /// One parsed fingerprint entry: the id the producing assembly assigned, the kind of slot
    /// (<c>M</c>ethod, <c>P</c>roperty getter, property <c>S</c>etter) and the kind-independent
    /// member identity it was assigned to. A property's getter and setter entries share one key but
    /// carry different ids, so lookups must match the kind as well.
    /// </summary>
    public readonly record struct MemberEntry(char Kind, int Id, string Key);

    public sealed class Parsed
    {
        public required string MockedTypeFqn { get; init; }
        public required IReadOnlyList<MemberEntry> Members { get; init; }
        public required IReadOnlyList<string> Events { get; init; }

        public bool TryGetMemberId(char kind, string key, out int id)
        {
            foreach (var entry in Members)
            {
                if (entry.Kind == kind && string.Equals(entry.Key, key, StringComparison.Ordinal))
                {
                    id = entry.Id;
                    return true;
                }
            }

            id = -1;
            return false;
        }
    }

    public static bool TryParse(string? fingerprint, out Parsed parsed)
    {
        parsed = null!;
        if (fingerprint is null || !fingerprint.StartsWith(Version + ";", StringComparison.Ordinal))
        {
            return false;
        }

        var sections = fingerprint.Split(';');
        if (sections.Length < 2 || !sections[1].StartsWith("t=", StringComparison.Ordinal))
        {
            return false;
        }

        var members = new List<MemberEntry>();
        var events = new List<string>();
        foreach (var section in sections.Skip(2))
        {
            if (section.Length == 0)
            {
                continue;
            }

            if (section.StartsWith("E:", StringComparison.Ordinal))
            {
                events.Add(section["E:".Length..]);
                continue;
            }

            var kind = section[0];
            if (kind is not 'M' and not 'P' and not 'S')
            {
                return false;
            }

            var separator = section.IndexOf(':');
            if (separator < 0
                || !int.TryParse(section.Substring(1, separator - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                return false;
            }

            members.Add(new MemberEntry(kind, id, section[(separator + 1)..]));
        }

        parsed = new Parsed
        {
            MockedTypeFqn = sections[1]["t=".Length..],
            Members = members,
            Events = events,
        };
        return true;
    }
}

/// <summary>
/// Decides whether a model may reuse an existing <c>_MockMemberExtensions</c> surface declared in
/// a referenced assembly instead of emitting its own (the CS0121 fix for #7974), and makes the
/// cross-assembly contracts that reuse depends on actually hold.
/// <para>
/// Reuse is only safe when the referenced surface addresses the same slots this compilation's
/// implementation dispatches. The decision therefore verifies, in order:
/// </para>
/// <list type="number">
/// <item>the referenced class carries a surface fingerprint at all (older generators did not —
///       their surfaces stay name-matched but unverifiable, so they are never reused);</item>
/// <item>the mocked receiver's symbol identity matches — two types sharing a fully qualified name
///       through extern aliases are different types and must keep separate surfaces;</item>
/// <item>the member layout matches, either exactly or by remapping this compilation's member ids
///       onto the referenced surface's ids (an <c>internal virtual</c> member consumes an id in
///       its own assembly that a non-friend consumer never sees, shifting every later id);</item>
/// <item>the event sets match — the raiser interfaces the implementation must satisfy are named
///       per event, so a divergent event set would leave raises casting to an interface the
///       implementation does not implement;</item>
/// <item>every referenced type the reused surface hands out — typed event raiser interfaces,
///       non-span ref-struct out/ref setter delegates, and the typed call wrappers the generic
///       wrapper surface constructs — is accessible from this compilation at the exact name this
///       compilation will reference.</item>
/// </list>
/// <para>
/// A surface built for a framework older than net9.0 is still reused: refusing it would make every
/// setup its class does contain ambiguous. The consumer adopts its matcher layout and emits only the
/// members it lacks (<see cref="MockTypeModel.MemberSurfacePolyfillsMissing"/>,
/// <see cref="MockTypeModel.MemberSurfaceRefStructOverloadsMissing"/>).
/// </para>
/// <para>
/// If any check fails the model keeps its own ids and emits its own surface, preserving the
/// pre-#7974 behavior (at worst the CS0121 the PR fixes) instead of trading a compile error for a
/// silently broken mock.
/// </para>
/// </summary>
internal static class MockSurfaceReuse
{
    public static MockTypeModel Decide(MockTypeModel model, INamedTypeSymbol mockedType, Compilation compilation)
    {
        // Pair surfaces (per-(T1, Tn) secondary models) are never reused: a referenced standalone
        // surface targets Mock<Tn>, not Mock<T1>, and could not drive the combo's translated ids.
        if (model.IsSecondaryMemberSurface)
        {
            return model;
        }

        var className = $"{MockImplBuilder.GetCompositeSafeName(model)}_MockMemberExtensions";
        var surfaceClass = MockDiscoveryCache.For(compilation).TryGetMemberExtensionClass(className, compilation);
        if (surfaceClass is null)
        {
            return model;
        }

        var producerFingerprint = ReadFingerprint(surfaceClass);
        if (producerFingerprint is null)
        {
            return model;
        }

        if (!ReceiverMatches(surfaceClass, mockedType))
        {
            return model;
        }

        var effective = model;
        if (!string.Equals(producerFingerprint, MockSurfaceFingerprint.Of(model), StringComparison.Ordinal))
        {
            if (!TryRemapMemberIds(model, producerFingerprint, out effective))
            {
                return model;
            }
        }

        if (!EventsMatch(producerFingerprint, effective))
        {
            return model;
        }

        var polyfillsMissing = ReferencedSurfaceLacksNet9Polyfills(surfaceClass);
        var refStructOverloadsMissing = PrimarySurfaceMethods(effective).Any(static method => method.HasRefStructArgOverloads)
            && (polyfillsMissing || IsNet9SurfaceWithoutRefStructArg(surfaceClass));
        if (refStructOverloadsMissing)
        {
            effective = OmitRefStructArguments(effective);
        }

        if (!RaiserInterfacesAccessible(effective, compilation))
        {
            return model;
        }
        if (!SetterDelegatesAccessible(effective, compilation))
        {
            return model;
        }
        if (!CallWrappersAccessible(effective, compilation))
        {
            return model;
        }

        return effective with
        {
            MemberSurfaceDeclaredElsewhere = true,
            MemberSurfacePolyfillsMissing = polyfillsMissing,
            MemberSurfaceRefStructOverloadsMissing = refStructOverloadsMissing,
        };
    }

    private static string? ReadFingerprint(INamedTypeSymbol surfaceClass)
        => MockSurfaceFingerprint.CandidateFieldNames
            .Select(name => surfaceClass.GetMembers(name)
                .OfType<IFieldSymbol>()
                .FirstOrDefault(field => field.IsConst && field.Type.SpecialType == SpecialType.System_String)
                ?.ConstantValue as string)
            .FirstOrDefault(value => value is not null);

    /// <summary>
    /// Whether the surface's extension methods extend this compilation's mocked type — not merely a
    /// type that sanitizes to the same generated class name (extern-aliased same-named types from
    /// different assemblies, #7974 review).
    /// </summary>
    private static bool ReceiverMatches(INamedTypeSymbol surfaceClass, INamedTypeSymbol mockedType)
    {
        var sawMockReceiver = false;
        foreach (var method in surfaceClass.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.Parameters.Length == 0
                || method.Parameters[0].Type is not INamedTypeSymbol receiver
                || !receiver.IsGenericType
                || receiver.OriginalDefinition is not INamedTypeSymbol definition
                || definition.Name != "Mock"
                || definition.ContainingNamespace.ToDisplayString() != "TUnit.Mocks"
                || receiver.TypeArguments.Length != 1)
            {
                continue;
            }

            sawMockReceiver = true;
            if (ReceiverTypeArgumentMatches(receiver.TypeArguments[0], mockedType))
            {
                return true;
            }
        }

        // No extension method carries a Mock<T> receiver to compare (e.g. property-only
        // surfaces): the fingerprint's mocked-type name is the only identity signal available,
        // and the caller already matched the class by the name derived from it. A surface that
        // DOES carry Mock<T> receivers but extends a different type must not fall into that
        // fallback — its extensions would never be found by this compilation's call sites, and
        // suppressing this compilation's own surface would leave every setup unresolvable.
        return !sawMockReceiver;
    }

    /// <summary>
    /// Whether the referenced extension's <c>Mock&lt;T&gt;</c> receiver argument accepts this
    /// compilation's mocked type. An open argument — the extension's own type parameter, e.g.
    /// <c>Mock&lt;IRemoteStore&lt;T&gt;&gt;</c> — accepts every construction of the same generic
    /// definition, including one built from a different original-definition symbol for the same
    /// open type (each compilation's type parameters are distinct symbols, so requiring symbol
    /// identity here would re-emit the surface and resurrect CS0121 for generic interfaces). A
    /// closed argument must be the exact symbol: only that construction binds.
    /// </summary>
    private static bool ReceiverTypeArgumentMatches(ITypeSymbol receiverArgument, INamedTypeSymbol mockedType)
    {
        if (SymbolEqualityComparer.Default.Equals(receiverArgument, mockedType))
        {
            return true;
        }

        if (receiverArgument is not INamedTypeSymbol namedArgument
            || namedArgument.OriginalDefinition is not INamedTypeSymbol argumentDefinition
            || mockedType.OriginalDefinition is not INamedTypeSymbol mockedDefinition)
        {
            return false;
        }

        var isOpen = namedArgument.TypeArguments.Any(argument => argument.TypeKind == TypeKind.TypeParameter);
        if (!isOpen)
        {
            return false;
        }

        return SymbolEqualityComparer.Default.Equals(argumentDefinition, mockedDefinition);
    }

    /// <summary>
    /// Rewrites this compilation's member ids to the referenced surface's ids, so the reused
    /// extensions' embedded ids address the slots this compilation's implementation dispatches.
    /// Returns false when any of this compilation's id-bearing members has no counterpart on the
    /// referenced surface (a member the producer could not see), leaving the model untouched.
    /// </summary>
    private static bool TryRemapMemberIds(MockTypeModel model, string producerFingerprint, out MockTypeModel remapped)
    {
        remapped = model;
        if (!MockSurfaceFingerprint.TryParse(producerFingerprint, out var parsed))
        {
            return false;
        }

        return TryRemapMemberIds(model, parsed, isUnion: false, out remapped);
    }

    /// <summary>
    /// Remaps a multi-type combo's union ids for its PRIMARY's members onto the primary's reused
    /// surface ids. The union walk re-discovers the primary's members from scratch, so before the
    /// remap its ids match the primary model's pre-remap (natural) ids — but the primary's setup
    /// surface is the reused referenced class, whose extensions carry the referenced ids, and the
    /// combo's implementation (the union) must dispatch those same ids or the primary's setups
    /// retarget. The other members can have any id that none of those takes: their slots are only ever
    /// addressed through the pair surfaces, whose runtime id maps translate into the union's ids.
    /// </summary>
    public static MockTypeModel RemapUnionForReusedPrimary(
        MockTypeModel multiModel, MockTypeModel primaryModel, Compilation compilation)
    {
        if (!primaryModel.MemberSurfaceDeclaredElsewhere)
        {
            return multiModel;
        }

        var className = $"{MockImplBuilder.GetCompositeSafeName(primaryModel)}_MockMemberExtensions";
        var surfaceClass = MockDiscoveryCache.For(compilation).TryGetMemberExtensionClass(className, compilation);
        if (surfaceClass is null
            || ReadFingerprint(surfaceClass) is not { } fingerprint
            || !MockSurfaceFingerprint.TryParse(fingerprint, out var parsed))
        {
            return multiModel;
        }

        // False only when no member of the primary is on the referenced surface.
        if (!TryRemapMemberIds(multiModel, parsed, isUnion: true, out var remapped))
        {
            return multiModel;
        }

        return primaryModel.MemberSurfaceRefStructOverloadsMissing ? OmitRefStructArguments(remapped) : remapped;
    }

    /// <summary>
    /// Switches the primary type's methods to the matcher layout of a reused surface without ref-struct slots, with
    /// every slot that shares their ids. The additional interfaces of a multi-type mock are configured
    /// through locally emitted pair surfaces and keep this compilation's layout.
    /// </summary>
    private static MockTypeModel OmitRefStructArguments(MockTypeModel model)
    {
        var surfaceIds = new HashSet<int>(PrimarySurfaceMethods(model).Select(static method => method.MemberId));
        return model with
        {
            Methods = new EquatableArray<MockMemberModel>(model.Methods
                .Select(method => method.HasRefStructArgOverloads && surfaceIds.Contains(method.MemberId)
                    ? method with { OmitsRefStructArguments = true }
                    : method)
                .ToImmutableArray()),
        };
    }

    private static IEnumerable<MockMemberModel> PrimarySurfaceMethods(MockTypeModel model)
        => model.Methods.Where(static method => method.OwnerTypeIndex == 0 && MockMembersBuilder.IsConfigurableMethod(method));

    /// <summary>
    /// Moves member ids onto those of the referenced surface. All slots of one member share its id, so
    /// the move is decided once per id and then applied to every slot that has it.
    /// </summary>
    /// <param name="isUnion">
    /// Whether <paramref name="model"/> is a multi-type mock, of which only the primary type's members
    /// are on the referenced surface. The other ids then stay, or move above the highest id where a
    /// referenced id takes theirs: two members with one id would answer to each other's setups. For a
    /// single type, an id without a counterpart refuses the reuse.
    /// </param>
    private static bool TryRemapMemberIds(MockTypeModel model, MockSurfaceFingerprint.Parsed parsed, bool isUnion, out MockTypeModel remapped)
    {
        remapped = model;
        var moves = new Dictionary<int, int>();

        foreach (var method in PrimarySurfaceMethods(model))
        {
            if (parsed.TryGetMemberId('M', MockSurfaceFingerprint.GetMethodKey(method), out var id))
            {
                moves[method.MemberId] = id;
            }
        }

        foreach (var property in MockMembersBuilder.SurfaceProperties(model).Where(static property => property.OwnerTypeIndex == 0))
        {
            var key = MockSurfaceFingerprint.GetPropertyKey(property);
            if (parsed.TryGetMemberId('P', key, out var id))
            {
                moves[property.MemberId] = id;
            }
            if (property.HasSetter && parsed.TryGetMemberId('S', key, out var setterId))
            {
                moves[property.SetterMemberId] = setterId;
            }
        }

        if (moves.Count == 0)
        {
            return false;
        }

        var ownIds = model.Methods.Select(static method => method.MemberId)
            .Concat(model.Properties.SelectMany(PropertyIds))
            .Distinct()
            .Where(id => !moves.ContainsKey(id))
            .ToList();
        if (ownIds.Count > 0 && !isUnion)
        {
            return false;
        }

        var referencedIds = new HashSet<int>(moves.Values);
        var nextId = Math.Max(referencedIds.Max(), Math.Max(moves.Keys.Max(), ownIds.DefaultIfEmpty(-1).Max())) + 1;
        foreach (var id in ownIds)
        {
            moves[id] = referencedIds.Contains(id) ? nextId++ : id;
        }

        remapped = model with
        {
            Methods = new EquatableArray<MockMemberModel>(model.Methods
                .Select(method => method with { MemberId = moves[method.MemberId] })
                .ToImmutableArray()),
            Properties = new EquatableArray<MockMemberModel>(model.Properties
                .Select(property => property with
                {
                    MemberId = moves[property.MemberId],
                    SetterMemberId = property.HasSetter ? moves[property.SetterMemberId] : property.SetterMemberId
                })
                .ToImmutableArray()),
        };
        return true;
    }

    /// <summary>Every id a property slot occupies: the getter's, plus the setter's when present.</summary>
    private static IEnumerable<int> PropertyIds(MockMemberModel property)
    {
        yield return property.MemberId;
        if (property.HasSetter)
        {
            yield return property.SetterMemberId;
        }
    }

    private static bool EventsMatch(string producerFingerprint, MockTypeModel model)
    {
        if (!MockSurfaceFingerprint.TryParse(producerFingerprint, out var parsed))
        {
            return false;
        }

        var consumerEvents = model.Events
            .Select(evt => $"{evt.Name}|{evt.EventHandlerType}")
            .OrderBy(static text => text, StringComparer.Ordinal)
            .ToArray();
        var producerEvents = parsed.Events
            .OrderBy(static text => text, StringComparer.Ordinal)
            .ToArray();
        return consumerEvents.SequenceEqual(producerEvents, StringComparer.Ordinal);
    }

    /// <summary>
    /// The reused raise extensions cast the engine to the producing assembly's raiser interfaces,
    /// so the implementation must implement those (public) interfaces — the local copies are not
    /// emitted under reuse. Every event needing one must find an accessible interface at the exact
    /// name this compilation's generated code will reference.
    /// </summary>
    private static bool RaiserInterfacesAccessible(MockTypeModel model, Compilation compilation)
    {
        foreach (var evt in model.Events.Where(EventRaiserBuilder.NeedsInterface))
        {
            var interfaceType = compilation.GetTypeByMetadataName(EventRaiserBuilder.GetInterfaceMetadataName(model, evt));
            if (interfaceType is null || !compilation.IsSymbolAccessibleWithin(interfaceType, compilation.Assembly))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Under reuse the local out/ref setter delegates are not emitted; the implementation reads
    /// back through the producing assembly's delegate. Each delegate must exist — at the exact
    /// namespace this compilation references, which diverges under fallback-namespace emission —
    /// and be accessible.
    /// </summary>
    private static bool SetterDelegatesAccessible(MockTypeModel model, Compilation compilation)
    {
        foreach (var method in model.Methods)
        {
            if (!MockImplBuilder.SupportsClosedRefStructSetter(model, method))
            {
                continue;
            }

            foreach (var parameter in method.Parameters)
            {
                if (parameter.Direction is not (ParameterDirection.Out or ParameterDirection.Ref)
                    || !parameter.IsNonSpanRefStruct)
                {
                    continue;
                }

                // The referenced surface declares the delegate beside the mocked type in the
                // PRODUCING assembly — which had no namespace conflict of its own, or it would not
                // pass this gate. This compilation may still resolve the type's namespace to a
                // fallback location (the producer's own generated types sit beside the mocked type
                // and trip MockNamespaceConflictDetector here), so the lookup must use the mocked
                // type's original namespace, not this model's mock namespace.
                var metadataName = (MockImplBuilder.IsGlobalNamespace(model.Namespace) ? "" : model.Namespace + ".")
                    + MockImplBuilder.GetOutRefSetterDelegateName(model, method, parameter);
                var delegateType = compilation.GetTypeByMetadataName(metadataName);
                if (delegateType is null || !compilation.IsSymbolAccessibleWithin(delegateType, compilation.Assembly))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// The generic-method members of the generated <c>{safeName}Mock</c> wrapper are emitted even
    /// under reuse, and they construct the typed call wrapper by name; so do the ref-struct
    /// overloads supplementing a surface compiled without them. That class now comes from the referenced
    /// assembly, so it must exist with an accessible constructor.
    /// </summary>
    private static bool CallWrappersAccessible(MockTypeModel model, Compilation compilation)
    {
        var hasEvents = model.Events.Any(evt => evt.IsSignatureAccessibleFromAssembly && !evt.IsStaticAbstract);
        foreach (var method in model.Methods)
        {
            if (method.IsStaticAbstract
                || !(method.OmitsRefStructArguments || (model.TypeParameters.Length > 0 && method.TypeParameters.Length > 0))
                || !MockMembersBuilder.ShouldGenerateTypedWrapper(method, model, hasEvents))
            {
                continue;
            }

            var metadataName = MockMembersBuilder.GetWrapperMetadataName(model, method);
            var wrapperType = compilation.GetTypeByMetadataName(metadataName);
            if (wrapperType is null
                || !compilation.IsSymbolAccessibleWithin(wrapperType, compilation.Assembly)
                || !wrapperType.GetMembers()
                    .OfType<IMethodSymbol>()
                    .Any(member => member.MethodKind == MethodKind.Constructor
                        && member.DeclaredAccessibility == Accessibility.Public))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The net9+ control polyfills (<c>mock.Reset()</c>, <c>mock.Invocations</c>, …) are emitted
    /// under <c>#if NET9_0_OR_GREATER</c>, so a surface produced by a net8 (or older) assembly does
    /// not contain them even though its source did. When the producing assembly targeted net9 or
    /// later — or declares no target-framework attribute at all, e.g. in-memory test compilations —
    /// the polyfills are assumed present; assuming the opposite could duplicate them and every
    /// duplicated polyfill is a CS0121 at its call site.
    /// </summary>
    private static bool ReferencedSurfaceLacksNet9Polyfills(INamedTypeSymbol surfaceClass)
        => !TargetsNet9OrGreater(surfaceClass.ContainingAssembly);

    /// <summary>
    /// A net9.0 assembly compiles the <c>NET9_0_OR_GREATER</c> branches, but may have resolved the
    /// net8.0 TUnit.Mocks asset, which has no <c>RefStructArg&lt;T&gt;</c> (#8173). Packages that still
    /// had a net9.0 asset did have it, so the surface's own signatures decide.
    /// </summary>
    private static bool IsNet9SurfaceWithoutRefStructArg(INamedTypeSymbol surfaceClass)
        => GetTargetFrameworkMajorVersion(surfaceClass.ContainingAssembly) == 9
            && !surfaceClass.GetMembers()
                .OfType<IMethodSymbol>()
                .Any(static method => method.Parameters.Any(static parameter =>
                    parameter.Type is INamedTypeSymbol { MetadataName: "RefStructArg`1" } type
                    && type.ContainingNamespace.ToDisplayString() == "TUnit.Mocks.Arguments"));

    /// <summary>
    /// Whether <paramref name="assembly"/> targets .NET 9 or later — internal so tests can pin the
    /// framework-name parsing against source-declared attributes (a real build's SDK emits the
    /// attribute into the PE, but Roslyn drops source-declared copies when emitting in memory).
    /// </summary>
    internal static bool TargetsNet9OrGreater(IAssemblySymbol? assembly)
        => GetTargetFrameworkMajorVersion(assembly) is not < 9;

    private static int? GetTargetFrameworkMajorVersion(IAssemblySymbol? assembly)
    {
        if (assembly is null)
        {
            return null;
        }

        foreach (var attribute in assembly.GetAttributes())
        {
            if (attribute.AttributeClass is not INamedTypeSymbol attributeClass
                || attributeClass.ToDisplayString() != "System.Runtime.Versioning.TargetFrameworkAttribute"
                || attribute.ConstructorArguments.Length == 0
                || attribute.ConstructorArguments[0].Value is not string frameworkName)
            {
                continue;
            }

            var versionMarker = frameworkName.IndexOf("Version=v", StringComparison.OrdinalIgnoreCase);
            if (versionMarker < 0)
            {
                continue;
            }

            var version = frameworkName[(versionMarker + "Version=v".Length)..];
            var end = version.IndexOfAny(['.', ',']);
            if (end >= 0)
            {
                version = version[..end];
            }

            if (int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var major))
            {
                return major;
            }
        }

        return null;
    }
}
