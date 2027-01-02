using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TUnit.Mocks.SourceGenerator.Builders;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Discovery;

/// <summary>
/// Builds the per-(primary, additional-interface) PAIR artifacts for multi-type mocks:
///
/// 1. <see cref="ComputeMemberIdMap"/> — the standalone→union member-ID translation a combo's
///    factory registers on its engine. The setup extensions for an additional interface are
///    generated ONCE per (T1, Tn) pair from Tn's standalone walk (so they are identical no matter
///    how many combos contain the pair and dedupe in the pipeline), which means they carry Tn's
///    standalone member IDs — but each combo's impl dispatches its own union IDs, and the same
///    member can have a different union ID in Mock.Of&lt;T1,T2&gt; vs Mock.Of&lt;T1,T2,T3&gt;.
///    The map bridges the two at runtime.
///
/// 2. <see cref="BuildPairModel"/> — the pair model the members builder turns into that shared
///    extension surface (targeting Mock&lt;T1&gt;, member IDs = standalone ordinals).
///
/// Both consume a <see cref="SurfaceContext"/> built once per combo — the union lookups and the
/// primary surface index are invariant across the combo's additional interfaces.
/// </summary>
internal static class SecondarySurfaceFactory
{
    /// <summary>Per-combo invariants: union member lookups and the primary's configurable surface.</summary>
    internal sealed class SurfaceContext
    {
        /// <summary>Union members by full signature, first-wins — so members the union
        /// deduplicated against the primary resolve to the PRIMARY member's ID.</summary>
        public readonly Dictionary<string, MockMemberModel> UnionMethods = new(System.StringComparer.Ordinal);
        public readonly Dictionary<string, MockMemberModel> UnionProperties = new(System.StringComparer.Ordinal);

        /// <summary>IDs that a union method dispatches itself, instead of calling another method.</summary>
        public readonly HashSet<int> DispatchedMethodIds = new();

        public readonly HashSet<string> PrimaryMethodSignatures = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> PrimaryMethodNameParams = new(System.StringComparer.Ordinal);
        public readonly Dictionary<string, MockMemberModel> PrimaryProperties = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> PrimaryIndexerParams = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> PrimaryNames = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> PrimaryNonMethodNames = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> PrimaryEventNames = new(System.StringComparer.Ordinal);
    }

    public static SurfaceContext CreateContext(MockTypeModel union, MockTypeModel primary)
    {
        var context = new SurfaceContext();

        foreach (var m in union.Methods)
        {
            if (!context.UnionMethods.ContainsKey(m.FullMethodKey)) context.UnionMethods.Add(m.FullMethodKey, m);
            if (!m.ExplicitInterfaceCanDelegate) context.DispatchedMethodIds.Add(m.MemberId);
        }
        foreach (var p in union.Properties)
        {
            var key = p.PropertyKey;
            if (!context.UnionProperties.TryGetValue(key, out var first))
            {
                context.UnionProperties.Add(key, p);
            }
            else if (!first.HasSetter && p.HasSetter)
            {
                // Slots with one signature share ids, but only this one declares the setter.
                context.UnionProperties[key] = first with { HasSetter = true, SetterMemberId = p.SetterMemberId };
            }
        }

        // The primary's configurable surface, as the members builder filters it.
        foreach (var m in primary.Methods)
        {
            if (m.ExplicitInterfaceName is not null && !m.IsStaticAbstract) continue;
            context.PrimaryMethodNameParams.Add(m.MethodKey);
            context.PrimaryMethodSignatures.Add(m.FullMethodKey);
            context.PrimaryNames.Add(m.Name);
        }
        foreach (var p in primary.Properties)
        {
            if (p.ExplicitInterfaceName is not null && !p.IsStaticAbstract) continue;
            // Exclusion considers ALL primary properties (an identical-signature member is
            // union-deduped onto the primary slot whether or not it's configurable), but rename
            // decisions only consider names the builder actually exposes as extensions.
            context.PrimaryProperties[p.PropertyKey] = p.WithAccessorsOfAliases(primary.Properties);
            if (p.IsConfigurableSurfaceProperty)
            {
                context.PrimaryNames.Add(p.Name);
                context.PrimaryNonMethodNames.Add(p.Name);
            }
            if (p.IsIndexer) context.PrimaryIndexerParams.Add(p.IndexerParamsKey);
        }
        foreach (var e in primary.Events)
        {
            context.PrimaryNames.Add(e.Name);
            context.PrimaryNonMethodNames.Add(e.Name);
            context.PrimaryEventNames.Add(e.Name);
        }

        return context;
    }

    /// <summary>
    /// Maps every member ID of <paramref name="standalone"/> (an additional interface's
    /// standalone model) to the matching member's ID in the combo's union model, correlating by
    /// full signature. Unmatched slots get -1. Members the union deduplicated against the primary
    /// map to the PRIMARY member's ID, so a setup made through either surface configures the same
    /// engine slot.
    /// </summary>
    public static EquatableArray<int> ComputeMemberIdMap(MockTypeModel standalone, SurfaceContext context)
    {
        var maxId = -1;
        foreach (var m in standalone.Methods)
        {
            if (m.MemberId > maxId) maxId = m.MemberId;
        }
        foreach (var p in standalone.Properties)
        {
            if (p.MemberId > maxId) maxId = p.MemberId;
            if (p.HasSetter && p.SetterMemberId > maxId) maxId = p.SetterMemberId;
        }

        if (maxId < 0)
        {
            return EquatableArray<int>.Empty;
        }

        var map = new int[maxId + 1];
        for (int i = 0; i < map.Length; i++)
        {
            map[i] = -1;
        }

        foreach (var m in standalone.Methods)
        {
            // Several slots can share an id. The first one is the member that the setups name.
            // A slot that only calls another method stays unmapped, so its setup throws (__Id).
            if (map[m.MemberId] < 0 && IsDispatched(m, context) && context.UnionMethods.TryGetValue(m.FullMethodKey, out var um))
            {
                map[m.MemberId] = um.MemberId;
            }
        }
        foreach (var p in standalone.Properties)
        {
            if (context.UnionProperties.TryGetValue(p.PropertyKey, out var up))
            {
                // As for methods, the first slot is the member that the setups name.
                if (map[p.MemberId] < 0) map[p.MemberId] = up.MemberId;
                if (p.HasSetter && up.HasSetter && map[p.SetterMemberId] < 0)
                {
                    map[p.SetterMemberId] = up.SetterMemberId;
                }
            }
        }

        return new EquatableArray<int>(ImmutableArray.Create(map));
    }

    /// <summary>Whether calls of the method reach the engine under the id its setup would use.</summary>
    private static bool IsDispatched(MockMemberModel method, SurfaceContext context)
        => !context.UnionMethods.TryGetValue(method.FullMethodKey, out var slot) || context.DispatchedMethodIds.Contains(slot.MemberId);

    /// <summary>
    /// Builds the pair model generating the setup/verify extension surface for one additional
    /// interface: primary identity (extensions target <c>Mock&lt;T1&gt;</c>), the interface's
    /// standalone members. Members the primary surface already exposes identically are excluded
    /// (their union slot IS the primary member — its extension covers both); members whose name
    /// clashes with a different primary member are renamed with a short interface prefix
    /// (<c>mock.IBar_Tag</c>) to keep call sites unambiguous. Returns null when nothing remains.
    /// </summary>
    public static MockTypeModel? BuildPairModel(
        MockTypeModel standalone, MockTypeModel primary, string interfaceFqn, SurfaceContext context)
    {
        var shortName = MockImplBuilder.StripNamespaceFromFqn(interfaceFqn);

        // Names already declared on the primary or standalone surfaces cannot be used as a generated
        // interface-prefixed setup name (otherwise e.g. a real IBoth_SetItem method collides with
        // the prefixed indexer setup, CS0111 / CS0102 — #8273).
        var reservedNames = new HashSet<string>(context.PrimaryNames, System.StringComparer.Ordinal);
        foreach (var m in standalone.Methods)
        {
            if (!m.IsStaticAbstract && m.ExplicitInterfaceName is null) reservedNames.Add(m.Name);
        }
        foreach (var p in standalone.Properties)
        {
            if (!p.IsStaticAbstract && p.IsConfigurableSurfaceProperty) reservedNames.Add(p.Name);
        }
        foreach (var e in standalone.Events)
        {
            if (!e.IsStaticAbstract && e.ExplicitInterfaceName is null)
            {
                reservedNames.Add(e.Name);
                reservedNames.Add($"Raise{e.Name}");
            }
        }

        var methods = ImmutableArray.CreateBuilder<MockMemberModel>();
        // Exclude static abstracts and explicit interface shims before out-parameter disambiguation
        // so shims cannot force KeepOutParamsInExtensionSignature on the sole public surface method.
        var disambiguatedStandaloneMethods = MockMembersBuilder.ApplyOutDisambiguation(
            new EquatableArray<MockMemberModel>(
                standalone.Methods.Where(m => !m.IsStaticAbstract && m.ExplicitInterfaceName is null).ToImmutableArray())).ToList();
        var allocatedMethodPrefixes = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var allocatedMethodKeys = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var m in disambiguatedStandaloneMethods)
        {
            if (context.PrimaryMethodSignatures.Contains(m.FullMethodKey)) continue;
            // A slot that calls one of the primary's methods with another return type never dispatches its
            // own id, so a setup for it would have no effect. A slot that calls a method of another
            // additional interface keeps its setup: this surface is shared by all mocks of the pair, so it
            // must not depend on their other interfaces. ComputeMemberIdMap makes that setup throw instead.
            if (context.PrimaryMethodNameParams.Contains(m.MethodKey) && !IsDispatched(m, context)) continue;
            // Like MemberSurfaceDeclaredElsewhere below, a reused standalone surface's matcher
            // layout says nothing about the pair surface, which is always emitted locally.
            var method = m with { OmitsRefStructArguments = false };
            // Rename changes the extension's Name only; MemberId stays the standalone ordinal and
            // ComputeMemberIdMap correlates by the ORIGINAL signature key, so the map is unaffected.
            var needsRename = context.PrimaryMethodNameParams.Contains(m.MethodKey)
                || context.PrimaryNonMethodNames.Contains(m.Name);
            if (!needsRename)
            {
                methods.Add(method);
                continue;
            }

            // Reuse one allocated prefix across signature-distinct overloads of the same method
            // (e.g. ISecondary_Get(int) and ISecondary_Get(string)) while escalating real signature
            // conflicts or collisions with declared names.
            string chosenName;
            if (allocatedMethodPrefixes.TryGetValue(m.Name, out var existingPrefix)
                && allocatedMethodKeys.Add(SecondarySurfaceCollisionResolver.SetupMethodKey(method with { Name = existingPrefix })))
            {
                chosenName = existingPrefix;
            }
            else
            {
                chosenName = ChooseUniquePrefixedName(shortName, m.Name, reservedNames);
                if (!allocatedMethodPrefixes.ContainsKey(m.Name))
                {
                    allocatedMethodPrefixes[m.Name] = chosenName;
                }
                allocatedMethodKeys.Add(SecondarySurfaceCollisionResolver.SetupMethodKey(method with { Name = chosenName }));
            }
            methods.Add(method with { Name = chosenName });
        }

        var properties = ImmutableArray.CreateBuilder<MockMemberModel>();
        string? allocatedIndexerPrefix = null;
        var allocatedIndexerKeys = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var p in standalone.Properties)
        {
            // An explicit indexer with ids of its own has setups (see MockMembersBuilder.SurfaceProperties).
            if (p.IsStaticAbstract || p.IsSharedSlotAlias || (p.ExplicitInterfaceName is not null && !p.IsIndexer)) continue;
            var surface = p.WithAccessorsOfAliases(standalone.Properties);
            // The primary's surface covers an identical member, unless this one adds an accessor.
            if (context.PrimaryProperties.TryGetValue(p.PropertyKey, out var covering)
                && (covering.HasGetter || !surface.HasGetter)
                && (covering.HasSetter || !surface.HasSetter)) continue;
            if (p.IsIndexer)
            {
                // The prefix keeps a second indexer with these parameters apart from the first one, and from
                // the setups that other additional interfaces have for theirs.
                if (p.ExplicitInterfaceName is not null || context.PrimaryIndexerParams.Contains(p.IndexerParamsKey))
                {
                    string prefix;
                    if (allocatedIndexerPrefix is not null
                        && (!surface.HasGetter || !allocatedIndexerKeys.Contains(SecondarySurfaceCollisionResolver.IndexerGetterSetupKey(surface, allocatedIndexerPrefix)))
                        && (!surface.HasSetter || !allocatedIndexerKeys.Contains(SecondarySurfaceCollisionResolver.IndexerSetterSetupKey(surface, allocatedIndexerPrefix))))
                    {
                        prefix = allocatedIndexerPrefix;
                    }
                    else
                    {
                        prefix = ChooseUniqueIndexerPrefix(shortName, reservedNames);
                        allocatedIndexerPrefix ??= prefix;
                    }
                    if (surface.HasGetter) allocatedIndexerKeys.Add(SecondarySurfaceCollisionResolver.IndexerGetterSetupKey(surface, prefix));
                    if (surface.HasSetter) allocatedIndexerKeys.Add(SecondarySurfaceCollisionResolver.IndexerSetterSetupKey(surface, prefix));
                    properties.Add(surface with { IndexerSurfacePrefix = prefix });
                }
                else
                {
                    properties.Add(surface);
                }
                continue;
            }
            properties.Add(context.PrimaryNames.Contains(p.Name)
                ? surface with { Name = ChooseUniquePrefixedName(shortName, p.Name, reservedNames) }
                : surface);
        }

        var events = ImmutableArray.CreateBuilder<MockEventModel>();
        foreach (var e in standalone.Events)
        {
            if (e.IsStaticAbstract || e.ExplicitInterfaceName is not null) continue;
            if (context.PrimaryEventNames.Contains(e.Name)) continue; // identical name = deduped onto the primary event
            events.Add(e);
        }

        if (methods.Count == 0 && properties.Count == 0 && events.Count == 0)
        {
            return null;
        }

        return standalone with
        {
            FullyQualifiedName = primary.FullyQualifiedName,
            OpenGenericTypeOfExpression = primary.OpenGenericTypeOfExpression,
            Name = primary.Name,
            Namespace = primary.Namespace,
            IsInterface = primary.IsInterface,
            IsAbstract = primary.IsAbstract,
            IsPartialMock = false,
            TypeParameters = EquatableArray<MockTypeParameterModel>.Empty,
            Methods = new EquatableArray<MockMemberModel>(methods.ToImmutable()),
            Properties = new EquatableArray<MockMemberModel>(properties.ToImmutable()),
            Events = new EquatableArray<MockEventModel>(events.ToImmutable()),
            AllInterfaces = primary.AllInterfaces,
            AdditionalInterfaceNames = new EquatableArray<string>(ImmutableArray.Create(interfaceFqn)),
            Constructors = EquatableArray<MockConstructorModel>.Empty,
            HasStaticAbstractMembers = false,
            IsPublic = primary.IsPublic && standalone.IsPublic,
            UseFallbackNamespace = primary.UseFallbackNamespace,
            IsSecondaryMemberSurface = true,
            // Pair models must never inherit the standalone model's MemberSurfaceDeclaredElsewhere:
            // a referenced assembly mocking the additional interface suppresses the STANDALONE
            // surface (which targets Mock<Tn>), not the pair surface (which targets Mock<T1>).
            // Inheriting the flag left secondary-interface setups unresolvable (CS1061) whenever the
            // referenced assembly also mocked Tn. Pair surfaces are never reused — see
            // MockSurfaceReuse.Decide — so the flag is cleared rather than recomputed.
            MemberSurfaceDeclaredElsewhere = false,
            MemberSurfacePolyfillsMissing = false,
            SecondaryMemberIdMaps = EquatableArray<EquatableArray<int>>.Empty
        };
    }

    /// <summary>
    /// Records on the combo's model which setter delegate types its surfaces store for each
    /// non-span ref-struct out/ref parameter. Those delegates are declared with the primary and
    /// pair surfaces under their own names and member ids, so the implementation cannot derive
    /// them from the union; several apply when interfaces share one union member.
    /// </summary>
    public static MockTypeModel BindOutRefSetterDelegates(
        MockTypeModel union, MockTypeModel primary, SurfaceContext context,
        IReadOnlyList<(MockTypeModel Model, EquatableArray<int> MemberIdMap)> pairs)
    {
        if (!union.Methods.Any(HasNonSpanRefStructSetter))
        {
            return union;
        }

        var delegates = new Dictionary<(int MemberId, int ParameterIndex), List<string>>();
        foreach (var method in primary.Methods)
        {
            if (MockMembersBuilder.IsConfigurableMethod(method)
                && context.UnionMethods.TryGetValue(method.FullMethodKey, out var unionMethod))
            {
                Add(primary, method, unionMethod.MemberId);
            }
        }
        foreach (var (pair, map) in pairs)
        {
            foreach (var method in pair.Methods.Where(MockMembersBuilder.IsConfigurableMethod))
            {
                Add(pair, method, map[method.MemberId]);
            }
        }

        return union with
        {
            Methods = new EquatableArray<MockMemberModel>(union.Methods
                .Select(method => HasNonSpanRefStructSetter(method)
                    ? method with
                    {
                        Parameters = new EquatableArray<MockParameterModel>(method.Parameters
                            .Select((parameter, i) => delegates.TryGetValue((method.MemberId, i), out var types)
                                ? parameter with { SetterDelegateTypes = new EquatableArray<string>(types.ToImmutableArray()) }
                                : parameter)
                            .ToImmutableArray())
                    }
                    : method)
                .ToImmutableArray())
        };

        void Add(MockTypeModel surface, MockMemberModel method, int unionMemberId)
        {
            if (method.IsStaticAbstract || !MockImplBuilder.SupportsClosedRefStructSetter(surface, method))
            {
                return;
            }

            for (var i = 0; i < method.Parameters.Length; i++)
            {
                var parameter = method.Parameters[i];
                if (!IsNonSpanRefStructSetter(parameter))
                {
                    continue;
                }

                if (!delegates.TryGetValue((unionMemberId, i), out var types))
                {
                    delegates.Add((unionMemberId, i), types = []);
                }
                types.Add(MockImplBuilder.GetOutRefSetterDelegateFqn(surface, method, parameter));
            }
        }

        static bool HasNonSpanRefStructSetter(MockMemberModel method) => method.Parameters.Any(IsNonSpanRefStructSetter);

        static bool IsNonSpanRefStructSetter(MockParameterModel parameter)
            => parameter.Direction is ParameterDirection.Out or ParameterDirection.Ref && parameter.IsNonSpanRefStruct;
    }

    /// <summary>
    /// Chooses a prefixed setup name (<c>{shortName}_{memberName}</c>, escalating with a numeric suffix
    /// when a declared or previously chosen name already occupies it) and reserves it.
    /// </summary>
    internal static string ChooseUniquePrefixedName(string shortName, string memberName, HashSet<string> reservedNames)
    {
        var candidate = $"{shortName}_{memberName}";
        if (reservedNames.Add(candidate))
        {
            return candidate;
        }

        var suffix = 2;
        while (true)
        {
            candidate = $"{shortName}_{memberName}_{suffix.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            if (reservedNames.Add(candidate))
            {
                return candidate;
            }
            suffix++;
        }
    }

    /// <summary>
    /// Chooses an indexer setup prefix (<c>{shortName}_</c>, escalating when <c>{prefix}Item</c> or
    /// <c>{prefix}SetItem</c> collides with a declared member name) and reserves both names.
    /// </summary>
    internal static string ChooseUniqueIndexerPrefix(string shortName, HashSet<string> reservedNames)
    {
        var prefix = $"{shortName}_";
        if (!reservedNames.Contains($"{prefix}Item") && !reservedNames.Contains($"{prefix}SetItem"))
        {
            reservedNames.Add($"{prefix}Item");
            reservedNames.Add($"{prefix}SetItem");
            return prefix;
        }

        var suffix = 2;
        while (true)
        {
            prefix = $"{shortName}_{suffix.ToString(System.Globalization.CultureInfo.InvariantCulture)}_";
            if (!reservedNames.Contains($"{prefix}Item") && !reservedNames.Contains($"{prefix}SetItem"))
            {
                reservedNames.Add($"{prefix}Item");
                reservedNames.Add($"{prefix}SetItem");
                return prefix;
            }
            suffix++;
        }
    }
}
