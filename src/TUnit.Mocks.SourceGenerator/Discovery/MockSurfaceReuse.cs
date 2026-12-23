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

        foreach (var property in model.Properties.Where(MockMembersBuilder.IsEmittedOnMemberSurface))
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
///       compilation will reference;</item>
/// <item>the referenced surface was built by a compilation that could emit the same ref-struct
///       matcher overloads this one would (a net9+ consumer reusing a net8 producer's surface
///       would lose every ref-struct setup overload).</item>
/// </list>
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

        if (ReferencedSurfaceLacksRefStructMatcherOverloads(model, surfaceClass, compilation))
        {
            return model;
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
            MemberSurfacePolyfillsMissing = ReferencedSurfaceLacksNet9Polyfills(surfaceClass),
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

        return TryRemapMemberIds(model, parsed, ownerTypeIndex: null, out remapped);
    }

    /// <summary>
    /// Remaps a multi-type combo's union ids for its PRIMARY's members onto the primary's reused
    /// surface ids. The union walk re-discovers the primary's members from scratch, so before the
    /// remap its ids match the primary model's pre-remap (natural) ids — but the primary's setup
    /// surface is the reused referenced class, whose extensions carry the referenced ids, and the
    /// combo's implementation (the union) must dispatch those same ids or the primary's setups
    /// retarget. Members of the additional interfaces (<c>OwnerTypeIndex &gt; 0</c>) are untouched:
    /// their slots are only ever addressed through the pair surfaces, whose runtime id maps
    /// translate into whatever union ids the combo assigned.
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

        // Cannot happen when the primary was remapped (the union's primary-part members are a
        // first-wins superset of the primary model's members, same walk), but an unmapped member
        // keeps its natural id rather than corrupting the model.
        if (!TryRemapMemberIds(multiModel, parsed, ownerTypeIndex: 0, out var remapped))
        {
            return multiModel;
        }

        return DeconflictSecondaryMemberIds(remapped);
    }

    /// <summary>Every id a property's surface occupies: the getter's, plus the setter's when present.</summary>
    private static IEnumerable<int> PropertyIds(MockMemberModel property)
    {
        yield return property.MemberId;
        if (property.HasSetter)
        {
            yield return property.SetterMemberId;
        }
    }

    /// <summary>
    /// Remapping the primary's slots onto the referenced surface's ids can park a secondary
    /// member's natural union id on an id the primary now occupies (secondary ids were assigned
    /// against the pre-remap primary ids). Two members sharing one engine slot let the last setup
    /// control both, so secondary ids that collide with a primary id — or with an earlier
    /// secondary's — move above the model's highest id. Explicit slot aliases deliberately share
    /// their partner's id, so they are not renumbered themselves: an alias of a secondary partner
    /// follows the partner's move through the old→new map, while an alias of a primary partner
    /// stays put — the primary kept its (remapped) id, and the map is keyed by value alone, so a
    /// same-valued secondary move must not drag the alias off it. Runs before the pair models and
    /// their standalone→union id maps are computed, so renumbering stays consistent everywhere.
    /// </summary>
    private static MockTypeModel DeconflictSecondaryMemberIds(MockTypeModel model)
    {
        var used = new HashSet<int>();
        var maxId = -1;

        foreach (var id in model.Methods.Select(m => m.MemberId)
                     .Concat(model.Properties.SelectMany(PropertyIds)))
        {
            used.Add(id);
            maxId = Math.Max(maxId, id);
        }

        var nextId = maxId + 1;
        var changed = false;
        // Explicit slot aliases share their partner's OLD id; when the partner moves, the alias
        // follows through this map. It must never be applied to members by id value alone — the
        // primary's remapped id can equal a moved secondary's old id, and rewriting the primary
        // again would recreate the very collision this pass removes.
        var movedIds = new Dictionary<int, int>();

        var methods = new List<MockMemberModel>(model.Methods.Length);
        foreach (var loopMethod in model.Methods)
        {
            var method = loopMethod;
            if (method.OwnerTypeIndex != 0
                && !method.IsSharedSlotAlias
                && !used.Add(method.MemberId))
            {
                movedIds[method.MemberId] = nextId;
                method = method with { MemberId = nextId };
                used.Add(nextId);
                nextId++;
                changed = true;
            }
            else if (method.OwnerTypeIndex != 0
                && method.IsSharedSlotAlias
                && method.SharedSlotPartnerOwnerTypeIndex != 0
                && movedIds.TryGetValue(method.MemberId, out var movedMethodId))
            {
                method = method with { MemberId = movedMethodId };
            }
            methods.Add(method);
        }

        var properties = new List<MockMemberModel>(model.Properties.Length);
        foreach (var loopProperty in model.Properties)
        {
            var property = loopProperty;
            if (property.OwnerTypeIndex != 0 && !property.IsSharedSlotAlias)
            {
                var getterId = property.MemberId;
                var setterId = property.SetterMemberId;

                if (!used.Add(getterId))
                {
                    movedIds[getterId] = nextId;
                    used.Add(nextId);
                    getterId = nextId;
                    nextId++;
                    changed = true;
                }

                if (property.HasSetter && !used.Add(setterId))
                {
                    movedIds[setterId] = nextId;
                    used.Add(nextId);
                    setterId = nextId;
                    nextId++;
                    changed = true;
                }

                if (getterId != property.MemberId || setterId != property.SetterMemberId)
                {
                    property = property with { MemberId = getterId, SetterMemberId = setterId };
                }
            }
            else if (property.OwnerTypeIndex != 0 && property.IsSharedSlotAlias)
            {
                // movedIds is keyed by value alone: a secondary member whose natural id equals a
                // primary's remapped id records its move against that id too. An alias riding a
                // PRIMARY partner must not follow it — the primary kept the id, and following
                // would strand the alias on a slot the primary's setups never configure (#7974
                // review). Only aliases of secondary partners ride their partner's move.
                if (property.SharedSlotPartnerOwnerTypeIndex != 0)
                {
                    var aliasGetter = movedIds.TryGetValue(property.MemberId, out var movedGetter)
                        ? movedGetter
                        : property.MemberId;
                    var aliasSetter = property.HasSetter
                        && movedIds.TryGetValue(property.SetterMemberId, out var movedSetter)
                            ? movedSetter
                            : property.SetterMemberId;

                    if (aliasGetter != property.MemberId || aliasSetter != property.SetterMemberId)
                    {
                        property = property with { MemberId = aliasGetter, SetterMemberId = aliasSetter };
                    }
                }
            }
            properties.Add(property);
        }

        if (!changed)
        {
            return model;
        }

        return model with
        {
            Methods = new EquatableArray<MockMemberModel>(methods.ToImmutableArray()),
            Properties = new EquatableArray<MockMemberModel>(properties.ToImmutableArray()),
        };
    }

    private static bool TryRemapMemberIds(MockTypeModel model, MockSurfaceFingerprint.Parsed parsed, int? ownerTypeIndex, out MockTypeModel remapped)
    {
        // Strict for whole models (ownerTypeIndex null): every id-bearing member must remap, or
        // reuse is refused. Lenient for union models (ownerTypeIndex 0): only the primary's
        // members are addressable through the reused surface, and a primary-part member without a
        // counterpart keeps its natural id rather than corrupting the model.
        var requireAll = ownerTypeIndex is null;
        remapped = model;
        var remappedAny = false;

        // The union's secondary walk copies the shared member's natural ids onto a shared-slot
        // alias, so when a primary member's id moves onto the referenced surface's, an alias that
        // copied the natural id must follow its partner's move — one left behind no longer
        // dispatches to the slot the primary's setups configure, and the pair surface omits the
        // shared property, so no setup could repair it. Keyed by the natural id the alias copied;
        // applied to aliases after the walk, before DeconflictSecondaryMemberIds runs its own
        // (secondary-only) move map.
        Dictionary<int, int>? primaryMoves = ownerTypeIndex == 0 ? [] : null;

        var methods = new List<MockMemberModel>(model.Methods.Length);
        foreach (var method in model.Methods)
        {
            if ((ownerTypeIndex is null || method.OwnerTypeIndex == ownerTypeIndex)
                && parsed.TryGetMemberId('M', MockSurfaceFingerprint.GetMethodKey(method), out var id))
            {
                if (id != method.MemberId)
                {
                    primaryMoves?.TryAdd(method.MemberId, id);
                }
                methods.Add(method with { MemberId = id });
                remappedAny = true;
            }
            else
            {
                if (requireAll && (ownerTypeIndex is null || method.OwnerTypeIndex == ownerTypeIndex))
                {
                    return false;
                }
                methods.Add(method);
            }
        }

        var properties = new List<MockMemberModel>(model.Properties.Length);
        foreach (var property in model.Properties)
        {
            if (ownerTypeIndex is not null && property.OwnerTypeIndex != ownerTypeIndex)
            {
                properties.Add(property);
                continue;
            }

            if (!parsed.TryGetMemberId('P', MockSurfaceFingerprint.GetPropertyKey(property), out var id))
            {
                if (requireAll)
                {
                    return false;
                }
                properties.Add(property);
                continue;
            }

            var setterId = property.SetterMemberId;
            if (property.HasSetter
                && !parsed.TryGetMemberId('S', MockSurfaceFingerprint.GetPropertyKey(property), out setterId))
            {
                if (requireAll)
                {
                    return false;
                }

                // The union widened this property with an additional interface's setter the
                // primary's surface has no id for; the pair surface addresses it through the id
                // map, so keep the union's own id for the setter and remap the getter only.
                setterId = property.SetterMemberId;
            }

            if (id != property.MemberId)
            {
                primaryMoves?.TryAdd(property.MemberId, id);
            }
            if (property.HasSetter && setterId != property.SetterMemberId)
            {
                primaryMoves?.TryAdd(property.SetterMemberId, setterId);
            }

            properties.Add(property with { MemberId = id, SetterMemberId = setterId });
            remappedAny = true;
        }

        if (!remappedAny)
        {
            return false;
        }

        // Shared-slot aliases ride their partner: an alias whose copied ids moved with the
        // primary's remap follows them here. Aliases of secondary members are untouched — their
        // partners only ever move in DeconflictSecondaryMemberIds, which carries its own move map.
        if (primaryMoves is { Count: > 0 })
        {
            for (var i = 0; i < methods.Count; i++)
            {
                var method = methods[i];
                if (method.OwnerTypeIndex != 0
                    && method.IsSharedSlotAlias
                    && primaryMoves.TryGetValue(method.MemberId, out var methodId))
                {
                    methods[i] = method with { MemberId = methodId };
                }
            }

            for (var i = 0; i < properties.Count; i++)
            {
                var property = properties[i];
                if (property.OwnerTypeIndex == 0 || !property.IsSharedSlotAlias)
                {
                    continue;
                }

                var memberId = primaryMoves.TryGetValue(property.MemberId, out var movedMember)
                    ? movedMember
                    : property.MemberId;
                var setterMemberId = property.HasSetter
                    && primaryMoves.TryGetValue(property.SetterMemberId, out var movedSetter)
                        ? movedSetter
                        : property.SetterMemberId;

                if (memberId != property.MemberId || setterMemberId != property.SetterMemberId)
                {
                    properties[i] = property with { MemberId = memberId, SetterMemberId = setterMemberId };
                }
            }
        }

        remapped = model with
        {
            Methods = new EquatableArray<MockMemberModel>(methods.ToImmutableArray()),
            Properties = new EquatableArray<MockMemberModel>(properties.ToImmutableArray()),
        };
        return true;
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
    /// under reuse, and they construct the typed call wrapper by name. That class now comes from
    /// the referenced assembly, so it must exist with an accessible constructor.
    /// </summary>
    private static bool CallWrappersAccessible(MockTypeModel model, Compilation compilation)
    {
        if (model.TypeParameters.Length == 0)
        {
            return true;
        }

        var hasEvents = model.Events.Any(evt => evt.IsSignatureAccessibleFromAssembly && !evt.IsStaticAbstract);
        foreach (var method in model.Methods)
        {
            if (method.IsStaticAbstract
                || method.TypeParameters.Length == 0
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
    /// Setup overloads for methods with (non-out) ref-struct parameters are emitted only on net9+
    /// — the <c>RefStructArg&lt;T&gt;</c> matcher needs the <c>allows ref struct</c> anti-constraint —
    /// while the fingerprint keys on member signatures alone, which agree across framework versions.
    /// A net8 producer's surface therefore accepts only the value-shaped call for such a method
    /// (<c>Process(mock)</c> — the matcher slot is omitted entirely), and reusing it under a net9
    /// consumer would suppress the matcher overloads the consumer's own surface would have emitted,
    /// stopping its ref-struct setups from compiling (#7974 review). Refusing the pairing is the
    /// safer contract than preserving the layout: the consumer emits its own surface. The reverse
    /// direction keeps reusing — a net8 consumer resolves the net8-flavored asset and never sees
    /// the net9-only overloads.
    /// </summary>
    private static bool ReferencedSurfaceLacksRefStructMatcherOverloads(MockTypeModel model, INamedTypeSymbol surfaceClass, Compilation compilation)
        => TargetsNet9OrGreater(compilation.Assembly)
            && model.Methods.Any(method => MockMembersBuilder.IsConfigurableMethod(method) && method.HasRefStructParams)
            && !TargetsNet9OrGreater(surfaceClass.ContainingAssembly);

    /// <summary>
    /// Whether <paramref name="assembly"/> targets .NET 9 or later — internal so tests can pin the
    /// framework-name parsing against source-declared attributes (a real build's SDK emits the
    /// attribute into the PE, but Roslyn drops source-declared copies when emitting in memory).
    /// </summary>
    internal static bool TargetsNet9OrGreater(IAssemblySymbol? assembly)
    {
        if (assembly is null)
        {
            return true;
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
                return major >= 9;
            }
        }

        return true;
    }
}
