using System.Globalization;
using Microsoft.CodeAnalysis;
using TUnit.Mocks.SourceGenerator.Extensions;
using TUnit.Mocks.SourceGenerator.Models;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static TUnit.Mocks.SourceGenerator.IdentifierEscaping;

namespace TUnit.Mocks.SourceGenerator.Discovery;

/// <summary>
/// Enumerates all mockable members of a type symbol.
/// Walks AllInterfaces for inherited members, detects overlapping signatures,
/// and handles default interface methods, properties, events, and indexers.
/// </summary>
internal static class MemberDiscovery
{
    /// <summary>Sentinel entry for non-mockable members (sealed, non-virtual) that block the interface loop.</summary>
    private static readonly (int Index, IMethodSymbol? Method) NonMockableEntry = (-1, null);

    /// <summary>
    /// Mutable accumulation state shared by the single- and multi-type member walks.
    /// Both walks run the exact same collector over the primary type, so the primary's
    /// members receive identical dense member IDs in both models — the setup extensions
    /// are generated from the single-type model but dispatch against the multi impl's engine,
    /// so this prefix-ID invariant is load-bearing.
    /// </summary>
    private sealed class DiscoveryState
    {
        public readonly List<MockMemberModel> Methods = new();
        public readonly List<MockMemberModel> Properties = new();
        public readonly List<MockEventModel> Events = new();
        public readonly Dictionary<string, (int Index, IMethodSymbol? Method)> SeenMethods = new();
        /// <summary>
        /// Index of the method with this exact signature: <see cref="NonMockableEntry"/>'s when the mock
        /// cannot override it, null when a mocked method hides it with a different return type.
        /// </summary>
        public readonly Dictionary<string, int?> SeenFullMethods = new();
        public readonly Dictionary<string, int?> SeenProperties = new();
        public readonly Dictionary<string, int?> SeenEvents = new();
        public readonly Dictionary<string, int> SeenCompatibleEvents = new();
        public readonly HashSet<string> SeenPublicMethodNames = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> SeenPublicPropertyNames = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> SeenPublicIndexerClrNames = new(System.StringComparer.Ordinal);
        public readonly HashSet<string> SeenPublicEventNames = new(System.StringComparer.Ordinal);
        /// <summary>
        /// Explicit interface impls collected for members blocked by a non-mockable class member,
        /// keyed "interfaceFqn|memberKey". Prevents duplicate explicit impls when the same base
        /// interface is reachable through multiple additional interfaces.
        /// </summary>
        public readonly HashSet<string> SeenExplicitImpls = new();
        /// <summary>Ids of the static abstract methods, by signature with type parameters by position.</summary>
        public readonly Dictionary<string, int> StaticMethodIds = new();
        public int MemberIdCounter;
        /// <summary>
        /// Type parameter names the generated mock declares alongside each method's own; colliding
        /// method type parameters are renamed (#7299).
        /// </summary>
        public readonly List<string> OuterTypeParameterNames = new();

        public (EquatableArray<MockMemberModel> Methods, EquatableArray<MockMemberModel> Properties, EquatableArray<MockEventModel> Events) ToResult() => (
            new EquatableArray<MockMemberModel>(Methods.ToImmutableArray()),
            new EquatableArray<MockMemberModel>(Properties.ToImmutableArray()),
            new EquatableArray<MockEventModel>(Events.ToImmutableArray())
        );
    }

    public static (EquatableArray<MockMemberModel> Methods, EquatableArray<MockMemberModel> Properties, EquatableArray<MockEventModel> Events)
        DiscoverMembers(ITypeSymbol typeSymbol, IAssemblySymbol? compilationAssembly, Compilation compilation)
    {
        var state = new DiscoveryState();
        AddOuterTypeParameterNames(typeSymbol, state.OuterTypeParameterNames);
        CollectMembers(typeSymbol, compilationAssembly, compilation, state, ownerTypeIndex: 0, primaryClassSymbol: null);
        return state.ToResult();
    }

    /// <summary>
    /// Discovers members from multiple type symbols, merging and deduplicating across all.
    /// Used for multi-interface mocks like Mock.Of&lt;T1, T2&gt;(). Dedup is first-wins, so members
    /// shared with the primary keep <c>OwnerTypeIndex == 0</c> and a single setup extension.
    /// Note: the first element may be a class when invoked from
    /// <c>MockTypeDiscovery.TransformToModels</c> with <c>isPartialMock == true</c>, so the
    /// <see cref="TryCollectStaticAbstractFromInterface"/> TypeKind guard is genuinely required.
    /// </summary>
    public static (EquatableArray<MockMemberModel> Methods, EquatableArray<MockMemberModel> Properties, EquatableArray<MockEventModel> Events)
        DiscoverMembersFromMultipleTypes(INamedTypeSymbol[] typeSymbols, IAssemblySymbol? compilationAssembly, Compilation compilation)
    {
        var state = new DiscoveryState();
        var primaryClass = typeSymbols[0].TypeKind == TypeKind.Class ? typeSymbols[0] : null;
        foreach (var typeSymbol in typeSymbols)
        {
            AddOuterTypeParameterNames(typeSymbol, state.OuterTypeParameterNames);
        }
        for (int i = 0; i < typeSymbols.Length; i++)
        {
            CollectMembers(typeSymbols[i], compilationAssembly, compilation, state,
                ownerTypeIndex: i, primaryClassSymbol: i > 0 ? primaryClass : null);
        }
        return state.ToResult();
    }

    /// <summary>
    /// Returns true when an additional-interface member must be emitted as an explicit interface
    /// implementation because the class primary already implements it (explicitly or non-virtually) —
    /// explicit re-implementation is the only way the mock can intercept interface dispatch
    /// (e.g. DbContext explicitly implements IInfrastructure&lt;IServiceProvider&gt;.Instance).
    /// </summary>
    private static bool RequiresExplicitImpl(INamedTypeSymbol? primaryClassSymbol, ISymbol interfaceMember)
        => primaryClassSymbol is not null
            && primaryClassSymbol.FindImplementationForInterfaceMember(interfaceMember) is not null;

    /// <summary>
    /// Records that the member at <paramref name="index"/> must additionally be forwarded as an
    /// explicit implementation of <paramref name="interfaceFqn"/> in the generated wrapper type.
    /// Used when an identically-signed member is dropped during dedup but represents a distinct
    /// interface slot (a base member hidden by <c>new</c>, or one inherited from multiple
    /// interfaces): the shared impl satisfies every slot implicitly, but the wrapper forwards
    /// explicitly and an explicit impl satisfies only the one slot it names (#6252). No-op when
    /// the interface already matches the member's own slot or is already recorded. Only meaningful
    /// for single-interface mocks — the only ones with a wrapper.
    /// </summary>
    /// <param name="slotHasGetter">/<param name="slotHasSetter">: the accessors declared by the
    /// shadowed slot itself, so the wrapper forward for it emits only those (asymmetric <c>new</c>
    /// hiding — CS0550, #6263). Both true for methods, where accessor presence is irrelevant.</param>
    /// <param name="slotIsInitOnly">Whether the slot's setter is an <c>init</c> accessor, which the
    /// forward has to match exactly (CS8855, #6829). Irrelevant for methods, hence the default.</param>
    /// <param name="slotTypeParameterAttributes">The annotations a method slot declares on its type
    /// parameters. Irrelevant for properties, hence the default.</param>
    private static void RecordAdditionalWrapperInterface(List<MockMemberModel> members, int index, string interfaceFqn,
        bool slotHasGetter, bool slotHasSetter, bool slotIsInitOnly = false, EquatableArray<string>? slotTypeParameterAttributes = null)
    {
        var existing = members[index];
        var ownSlot = existing.ExplicitInterfaceName ?? existing.DeclaringInterfaceName;
        if (ownSlot == interfaceFqn) return;
        var array = existing.AdditionalExplicitSlots.AsImmutableArray();
        if (array.Any(s => s.InterfaceName == interfaceFqn)) return;
        var slot = new MockExplicitInterfaceSlot
        {
            InterfaceName = interfaceFqn,
            HasGetter = slotHasGetter,
            HasSetter = slotHasSetter,
            IsInitOnly = slotIsInitOnly,
            TypeParameterAttributes = slotTypeParameterAttributes ?? EquatableArray<string>.Empty
        };
        members[index] = existing with
        {
            AdditionalExplicitSlots = new EquatableArray<MockExplicitInterfaceSlot>(array.Add(slot))
        };
    }

    /// <summary>
    /// Records that a method identical to the one at <paramref name="index"/> is declared by another
    /// interface. When its type parameter annotations differ, the mock implementation has to implement
    /// that slot separately too, not only the wrapper.
    /// </summary>
    private static void RecordAdditionalMethodSlot(List<MockMemberModel> methods, int index, IMethodSymbol slot,
        string interfaceFqn, INamedTypeSymbol? primaryClassSymbol, Compilation compilation)
    {
        var attributes = new EquatableArray<string>(
            slot.TypeParameters.Select(tp => tp.GetDynamicallyAccessedMembersAttribute(compilation)).ToImmutableArray());
        var annotationsDiffer = !attributes.Equals(GetTypeParameterAttributes(methods[index]));

        // Class-primary mocks have no wrapper, so they need the slot only for differing annotations.
        if (primaryClassSymbol is not null && !(annotationsDiffer && AnswersOnlyThroughEngine(methods[index]))) return;

        RecordAdditionalWrapperInterface(methods, index, interfaceFqn, slotHasGetter: true, slotHasSetter: true,
            slotTypeParameterAttributes: attributes);
    }

    private static EquatableArray<string> GetTypeParameterAttributes(MockMemberModel method)
        => new(method.TypeParameters.Select(tp => tp.DynamicallyAccessedMembersAttribute).ToImmutableArray());

    /// <summary>
    /// Whether the generated body never runs code that relies on the type parameter annotations. An
    /// override of a virtual class method can: it falls back to the base implementation.
    /// </summary>
    private static bool AnswersOnlyThroughEngine(MockMemberModel method)
        => method.DeclaringInterfaceName is not null || method.IsAbstractMember;

    /// <summary>
    /// The attribute an explicit implementation needs to delegate to <paramref name="target"/> when that
    /// method's annotations demand more than its own. Suppressing IL2091 is safe because the target only
    /// dispatches through the engine, which never reflects over the type argument. Its return type can
    /// require the annotations, so no unannotated method could hold the shared body instead.
    /// </summary>
    private static string GetTrimWarningSuppression(MockMemberModel target, MockMemberModel explicitMethod, Compilation compilation)
    {
        if (!AnswersOnlyThroughEngine(target)) return "";

        for (var i = 0; i < target.TypeParameters.Length; i++)
        {
            var required = target.TypeParameters[i].DynamicallyAccessedMembersAttribute;
            if (required.Length > 0 && required != explicitMethod.TypeParameters[i].DynamicallyAccessedMembersAttribute)
            {
                return compilation.GetNameableType("System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute") is not null
                    ? "[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2091\", "
                        + "Justification = \"The mock never reflects over the type argument.\")]"
                    : "";
            }
        }

        return "";
    }

    /// <summary>Event counterpart of <see cref="RecordAdditionalWrapperInterface"/>. Locates the
    /// surviving (non-static) event model by name, since the event seen-set is keyed by name only.</summary>
    private static void RecordAdditionalWrapperInterfaceForEvent(List<MockEventModel> events, string eventName, string interfaceFqn)
    {
        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            if (e.IsStaticAbstract || e.Name != eventName) continue;
            var updated = AppendDistinctSlot(e.AdditionalExplicitInterfaceNames,
                e.ExplicitInterfaceName ?? e.DeclaringInterfaceName, interfaceFqn, out var changed);
            if (changed) events[i] = e with { AdditionalExplicitInterfaceNames = updated };
            return;
        }
    }

    /// <summary>Returns <paramref name="slots"/> with <paramref name="interfaceFqn"/> appended,
    /// setting <paramref name="changed"/>. No-op (returns the input) when <paramref name="interfaceFqn"/>
    /// already is the member's own slot (<paramref name="ownSlot"/>) or is already recorded — so the
    /// caller can skip allocating a new model record.</summary>
    private static EquatableArray<string> AppendDistinctSlot(
        EquatableArray<string> slots, string? ownSlot, string interfaceFqn, out bool changed)
    {
        changed = false;
        if (ownSlot == interfaceFqn) return slots;
        var array = slots.AsImmutableArray();
        if (array.Contains(interfaceFqn)) return slots;
        changed = true;
        return new EquatableArray<string>(array.Add(interfaceFqn));
    }

    /// <summary>
    /// Collects the type parameters left open in <paramref name="type"/>, including those of its
    /// containing types — the generated mock declares all of them.
    /// </summary>
    private static void AddOuterTypeParameterNames(ITypeSymbol type, List<string> names)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.ContainingType)
        {
            foreach (var typeArgument in current.TypeArguments)
            {
                if (typeArgument is ITypeParameterSymbol typeParameter && !names.Contains(typeParameter.Name))
                {
                    names.Add(typeParameter.Name);
                }
            }
        }
    }

    private static string GetEventHandlerIdentity(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Dynamic || type.SpecialType == SpecialType.System_Object)
        {
            return "object";
        }
        if (type is IArrayTypeSymbol arrayType)
        {
            return $"{GetEventHandlerIdentity(arrayType.ElementType)}[{new string(',', arrayType.Rank - 1)}]";
        }
        if (type is INamedTypeSymbol namedType)
        {
            if (namedType.TupleUnderlyingType is { } tupleUnderlying)
            {
                namedType = tupleUnderlying;
            }
            string prefix;
            if (namedType.ContainingType is not null)
            {
                prefix = $"{GetEventHandlerIdentity(namedType.ContainingType)}.";
            }
            else
            {
                var asm = namedType.ContainingAssembly?.Identity.ToString() ?? "";
                prefix = namedType.ContainingNamespace is { IsGlobalNamespace: false } ns
                    ? $"[{asm}]global::{ns.ToDisplayString()}."
                    : $"[{asm}]global::";
            }
            if (namedType.TypeArguments.Length == 0)
            {
                return $"{prefix}{namedType.Name}";
            }
            var args = string.Join(", ", namedType.TypeArguments.Select(GetEventHandlerIdentity));
            return $"{prefix}{namedType.Name}<{args}>";
        }
        return type.GetFullyQualifiedName();
    }

    private static MockMemberModel Tag(MockMemberModel model, int ownerTypeIndex)
        => ownerTypeIndex == 0 ? model : model with { OwnerTypeIndex = ownerTypeIndex };

    private static MockEventModel Tag(MockEventModel model, int ownerTypeIndex)
        => ownerTypeIndex == 0 ? model : model with { OwnerTypeIndex = ownerTypeIndex };

    /// <summary>
    /// Collects the mockable members of one type into the shared state.
    /// <paramref name="ownerTypeIndex"/>: 0 = the primary type, n = 1-based index into the
    /// additional interfaces of a multi-type mock.
    /// <paramref name="primaryClassSymbol"/>: non-null only when walking an additional interface
    /// of a class-primary multi mock — members the class already implements are then collected as
    /// explicit interface impls (interception), instead of skipped (the single-type behavior, #5673).
    /// </summary>
    private static void CollectMembers(
        ITypeSymbol typeSymbol,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        DiscoveryState state,
        int ownerTypeIndex,
        INamedTypeSymbol? primaryClassSymbol)
    {
        // Collect all interfaces to scan
        var interfaces = typeSymbol.TypeKind == TypeKind.Interface
            ? new[] { typeSymbol }.Concat(typeSymbol.AllInterfaces)
            : typeSymbol.AllInterfaces.AsEnumerable();

        // If it's a class, also include its own members
        if (typeSymbol.TypeKind == TypeKind.Class)
        {
            ProcessClassMembers(typeSymbol, compilationAssembly, compilation, state);
        }

        foreach (var iface in interfaces)
        {
            var interfaceFqn = iface.GetFullyQualifiedName();

            foreach (var member in iface.GetMembers())
            {
                if (member.IsStatic)
                {
                    TryCollectStaticAbstractFromInterface(member, typeSymbol, interfaceFqn, state, compilation);
                    continue;
                }

                // For class partial mocks, the base class already implements (or inherits) all
                // interface members — re-emitting them as `public override` fails to compile
                // when the base impl is non-virtual or explicit (#5673:
                // EntityEntry explicitly implements IInfrastructure<InternalEntityEntry>.Instance).
                // The inherited impl satisfies the interface; the mock only needs to override
                // what the class walk already collected (virtual/abstract/override members).
                // (Additional-interface walks never take this branch — there typeSymbol is the
                // interface itself; the class-implemented members are intercepted via
                // RequiresExplicitImpl below instead.)
                if (typeSymbol.TypeKind == TypeKind.Class
                    && typeSymbol.FindImplementationForInterfaceMember(member) is not null)
                {
                    continue;
                }

                switch (member)
                {
                    case IMethodSymbol method when method.MethodKind == MethodKind.Ordinary:
                    {
                        var slot = ResolveMethodSlot(method, interfaceFqn, state, ownerTypeIndex, primaryClassSymbol);
                        if (slot.Kind == MethodSlotKind.AnsweredByMember)
                        {
                            // Single-interface mocks generate a wrapper that forwards each member as an
                            // explicit interface impl, which satisfies only the slot it names. This is a
                            // distinct slot (a base member hidden by `new`, or one inherited from several
                            // interfaces), so the wrapper has to forward it too, else the build fails
                            // with CS0535 (#6252).
                            RecordAdditionalMethodSlot(state.Methods, slot.MemberIndex, method, interfaceFqn, primaryClassSymbol, compilation);
                        }
                        else if (slot.Kind != MethodSlotKind.AnsweredByClass)
                        {
                            AddMethodSlot(method, slot, interfaceFqn, compilation, state, ownerTypeIndex);
                        }
                        break;
                    }

                    case IPropertySymbol property when !property.IsIndexer:
                    {
                        state.SeenPublicPropertyNames.Add(property.Name);
                        var key = $"P:{property.Name}";
                        if (state.SeenProperties.TryGetValue(key, out var existingIndex))
                        {
                            if (existingIndex.HasValue)
                            {
                                // Check if return type differs (e.g. IFoo.Tag:string vs IBar.Tag:int)
                                var existingProp = state.Properties[existingIndex.Value];
                                if (existingProp.ReturnType != property.Type.GetFullyQualifiedNameWithNullability()
                                    || existingProp.IsStaticAbstract
                                    // Same signature, different setter kinds (`set` vs `init`) — one member
                                    // cannot implement both slots, because each implementation has to match
                                    // its slot's accessor kind (CS8854/CS8855, #6829).
                                    || HasSetterKindCollision(existingProp, property, compilationAssembly)
                                    || (primaryClassSymbol is not null && NeedsExplicitImplBesideClassMember(existingProp, property)))
                                {
                                    AddExplicitProperty(property, key, interfaceFqn, compilationAssembly, compilation, state, ownerTypeIndex);
                                }
                                else if (primaryClassSymbol is null)
                                {
                                    MergePropertyAccessors(state.Properties, existingIndex.Value, property, ref state.MemberIdCounter, compilationAssembly);
                                    // Distinct slot hidden by `new` (or inherited twice) — the wrapper
                                    // needs its own explicit forward for it too (#6252), emitting only
                                    // the accessors this slot declares (#6263).
                                    RecordAdditionalWrapperInterface(state.Properties, existingIndex.Value, interfaceFqn,
                                        IsAccessorAccessible(property.GetMethod, compilationAssembly),
                                        IsAccessorAccessible(property.SetMethod, compilationAssembly),
                                        property.SetMethod?.IsInitOnly == true);
                                }
                                // else: class-primary walk and the existing member already covers
                                // every accessor the interface needs — plain dedup.
                            }
                            else if (primaryClassSymbol is not null)
                            {
                                // Blocked by a non-mockable class member — intercept via explicit impl.
                                AddExplicitProperty(property, key, interfaceFqn, compilationAssembly, compilation, state, ownerTypeIndex);
                            }
                        }
                        else
                        {
                            var nameClashes = state.SeenPublicMethodNames.Contains(property.Name)
                                || state.SeenPublicIndexerClrNames.Contains(property.Name)
                                || state.SeenPublicEventNames.Contains(property.Name);
                            if (nameClashes)
                            {
                                AddExplicitProperty(property, key, interfaceFqn, compilationAssembly, compilation, state, ownerTypeIndex);
                            }
                            else
                            {
                                var explicitName = RequiresExplicitImpl(primaryClassSymbol, property) ? interfaceFqn : null;
                                if (explicitName is not null) state.SeenExplicitImpls.Add($"{interfaceFqn}|{key}");
                                else state.SeenPublicPropertyNames.Add(property.Name);
                                state.SeenProperties[key] = state.Properties.Count;
                                state.Properties.Add(Tag(CreatePropertyModel(property, ref state.MemberIdCounter, explicitName, interfaceFqn, compilationAssembly, compilation), ownerTypeIndex));
                            }
                        }
                        break;
                    }

                    case IPropertySymbol indexer when indexer.IsIndexer:
                    {
                        state.SeenPublicIndexerClrNames.Add(indexer.MetadataName);
                        var key = GetIndexerKey(indexer);
                        if (state.SeenProperties.TryGetValue(key, out var existingIndex))
                        {
                            if (existingIndex.HasValue
                                && (state.Properties[existingIndex.Value].PropertyKey != GetIndexerSignatureKey(indexer)
                                    || HasSetterKindCollision(state.Properties[existingIndex.Value], indexer, compilationAssembly)
                                    || (primaryClassSymbol is not null && NeedsExplicitImplBesideClassMember(state.Properties[existingIndex.Value], indexer))))
                            {
                                // See the property case.
                                AddExplicitProperty(indexer, key, interfaceFqn, compilationAssembly, compilation, state, ownerTypeIndex);
                            }
                            else if (existingIndex.HasValue)
                            {
                                MergePropertyAccessors(state.Properties, existingIndex.Value, indexer, ref state.MemberIdCounter, compilationAssembly);
                                // Distinct indexer slot hidden by `new` (or inherited twice) — the
                                // wrapper needs its own explicit forward for it too (#6252), emitting
                                // only the accessors this slot declares (#6263).
                                if (primaryClassSymbol is null)
                                {
                                    RecordAdditionalWrapperInterface(state.Properties, existingIndex.Value, interfaceFqn,
                                        IsAccessorAccessible(indexer.GetMethod, compilationAssembly),
                                        IsAccessorAccessible(indexer.SetMethod, compilationAssembly),
                                        indexer.SetMethod?.IsInitOnly == true);
                                }
                            }
                            else if (primaryClassSymbol is not null)
                            {
                                AddExplicitProperty(indexer, key, interfaceFqn, compilationAssembly, compilation, state, ownerTypeIndex);
                            }
                        }
                        else
                        {
                            // A public indexer occupies its CLR metadata name ("Item" by default),
                            // so it cannot coexist as public alongside a non-indexer method/property/event
                            // with that name (CS0102), while other indexers may overload it freely.
                            var indexerClrName = indexer.MetadataName;
                            if (state.SeenPublicMethodNames.Contains(indexerClrName)
                                || state.SeenPublicPropertyNames.Contains(indexerClrName)
                                || state.SeenPublicEventNames.Contains(indexerClrName))
                            {
                                AddExplicitProperty(indexer, key, interfaceFqn, compilationAssembly, compilation, state, ownerTypeIndex);
                            }
                            else
                            {
                                var explicitName = RequiresExplicitImpl(primaryClassSymbol, indexer) ? interfaceFqn : null;
                                if (explicitName is not null) state.SeenExplicitImpls.Add($"{interfaceFqn}|{key}");
                                else state.SeenPublicIndexerClrNames.Add(indexerClrName);
                                state.SeenProperties[key] = state.Properties.Count;
                                state.Properties.Add(Tag(CreateIndexerModel(indexer, ref state.MemberIdCounter, explicitName, interfaceFqn, compilationAssembly, compilation), ownerTypeIndex));
                            }
                        }
                        break;
                    }

                    case IEventSymbol evt:
                    {
                        var key = $"E:{evt.Name}";
                        var handlerIdentity = GetEventHandlerIdentity(evt.Type);
                        var compatKey = $"{key}|{handlerIdentity}";

                        if (!evt.IsStatic && state.SeenCompatibleEvents.TryGetValue(compatKey, out var compatIndex))
                        {
                            var existingEvt = state.Events[compatIndex];
                            if (ownerTypeIndex > 0
                                && existingEvt.OwnerTypeIndex > 0
                                && existingEvt.OwnerTypeIndex != ownerTypeIndex
                                && !existingEvt.AdditionalOwnerTypeIndices.AsImmutableArray().Contains(ownerTypeIndex))
                            {
                                existingEvt = existingEvt with
                                {
                                    AdditionalOwnerTypeIndices = new EquatableArray<int>(
                                        existingEvt.AdditionalOwnerTypeIndices.AsImmutableArray().Add(ownerTypeIndex))
                                };
                                state.Events[compatIndex] = existingEvt;
                            }

                            if (existingEvt.ExplicitInterfaceName is null && existingEvt.OverrideAccessModifier == "public")
                            {
                                // Distinct event slot hidden by `new` (or inherited twice) — the wrapper
                                // needs its own explicit forward for it too (#6252).
                                if (primaryClassSymbol is null)
                                {
                                    RecordAdditionalWrapperInterfaceForEvent(state.Events, evt.Name, interfaceFqn);
                                }
                            }
                            else if (state.SeenExplicitImpls.Add($"{interfaceFqn}|{key}"))
                            {
                                // Compatible explicit event (or non-public class event that cannot implicitly
                                // implement the public interface event): emit the explicit interface
                                // implementation sharing the first event's backing field so raising reaches both slots (#8273).
                                var sharedField = Builders.MockImplBuilder.GetEventBackingFieldName(existingEvt);
                                var alias = Tag(CreateEventModel(evt, interfaceFqn, interfaceFqn, compilation: compilation), ownerTypeIndex) with
                                {
                                    SharedBackingFieldName = sharedField
                                };
                                state.Events.Add(alias);
                            }
                            continue;
                        }

                        if (state.SeenEvents.TryGetValue(key, out var existingIndex))
                        {
                            if ((existingIndex.HasValue || primaryClassSymbol is not null)
                                && state.SeenExplicitImpls.Add($"{interfaceFqn}|{key}"))
                            {
                                // Different handler type (CS0738), static abstract collision, or blocked by a
                                // non-mockable class event: implement explicitly for this interface slot.
                                var newIndex = state.Events.Count;
                                state.Events.Add(Tag(CreateEventModel(evt, interfaceFqn, interfaceFqn, compilation: compilation), ownerTypeIndex));
                                if (!evt.IsStatic)
                                {
                                    state.SeenCompatibleEvents[compatKey] = newIndex;
                                }
                            }
                            continue;
                        }

                        var explicitName = RequiresExplicitImpl(primaryClassSymbol, evt)
                            || state.SeenPublicMethodNames.Contains(evt.Name)
                            || state.SeenPublicPropertyNames.Contains(evt.Name)
                            || state.SeenPublicIndexerClrNames.Contains(evt.Name)
                            ? interfaceFqn
                            : null;
                        if (explicitName is not null)
                        {
                            if (!state.SeenExplicitImpls.Add($"{interfaceFqn}|{key}")) continue;
                        }
                        else
                        {
                            state.SeenEvents[key] = state.Events.Count;
                            state.SeenPublicEventNames.Add(evt.Name);
                        }
                        var addedIndex = state.Events.Count;
                        state.Events.Add(Tag(CreateEventModel(evt, explicitName, interfaceFqn, compilation: compilation), ownerTypeIndex));
                        if (!evt.IsStatic)
                        {
                            state.SeenCompatibleEvents[compatKey] = addedIndex;
                        }
                        break;
                    }
                }
            }
        }
    }

    private enum MethodSlotKind
    {
        /// <summary>The mocked class implements the slot, and the mock leaves it alone.</summary>
        AnsweredByClass,
        /// <summary>The public method at <see cref="MethodSlot.MemberIndex"/> implements the slot too.</summary>
        AnsweredByMember,
        /// <summary>The slot gets a public method.</summary>
        Public,
        /// <summary>The slot gets an explicit implementation that dispatches through the engine.</summary>
        Explicit,
        /// <summary>
        /// The slot gets an explicit implementation that calls the public method at
        /// <see cref="MethodSlot.MemberIndex"/>.
        /// </summary>
        ExplicitDelegate
    }

    /// <summary>How the mock answers one interface method slot.</summary>
    /// <param name="MemberIndex">The method that the slot is answered by or calls, otherwise -1.</param>
    /// <param name="SharedMemberId">The id of the member that the slot is one with, or null if it is a member of its own.</param>
    private readonly record struct MethodSlot(MethodSlotKind Kind, int MemberIndex = -1, int? SharedMemberId = null);

    /// <summary>
    /// The one place that decides how an interface method is implemented and which member it belongs to.
    /// Implementation, wrapper, setups and verification all follow from the result: slots of one member
    /// have the same id, whichever interface they are set up, called or verified through.
    /// </summary>
    private static MethodSlot ResolveMethodSlot(IMethodSymbol method, string interfaceFqn, DiscoveryState state,
        int ownerTypeIndex, INamedTypeSymbol? primaryClassSymbol)
    {
        var fullKey = GetFullMethodKey(method);
        var nameBlockedByNonMethod = state.SeenPublicPropertyNames.Contains(method.Name)
            || state.SeenPublicIndexerClrNames.Contains(method.Name)
            || state.SeenPublicEventNames.Contains(method.Name);
        if (!state.SeenMethods.TryGetValue(GetMethodKey(method), out var existing))
        {
            if (nameBlockedByNonMethod)
            {
                if (state.SeenExplicitImpls.Contains($"{interfaceFqn}|{fullKey}")) return new(MethodSlotKind.AnsweredByClass);
                int? explicitSharedId = state.SeenFullMethods.TryGetValue(fullKey, out var idx) && idx is { } foundIdx && foundIdx >= 0
                    ? state.Methods[foundIdx].MemberId
                    : null;
                return new(MethodSlotKind.Explicit, SharedMemberId: explicitSharedId);
            }
            return new(RequiresExplicitImpl(primaryClassSymbol, method) ? MethodSlotKind.Explicit : MethodSlotKind.Public);
        }

        int? sharedMemberId = null;
        if (state.SeenFullMethods.TryGetValue(fullKey, out var sameSignature))
        {
            // A null index is an overridden class method that the class itself hides.
            if (sameSignature is not { } index || (index < 0 && primaryClassSymbol is null)) return new(MethodSlotKind.AnsweredByClass);

            // What does not end here is a non-mockable class member, which the mock can only intercept
            // explicitly, or an explicit impl, which satisfies no slot but its own.
            if (index >= 0)
            {
                if (state.Methods[index].ExplicitInterfaceName is null) return new(MethodSlotKind.AnsweredByMember, index);
                sharedMemberId = state.Methods[index].MemberId;
            }
        }

        // The same interface can be reached through several additional interfaces.
        if (state.SeenExplicitImpls.Contains($"{interfaceFqn}|{fullKey}")) return new(MethodSlotKind.AnsweredByClass);

        // Same name and parameters, but another return type or other constraints. The explicit impl can call
        // the public method if that accepts its type arguments and returns something it can return.
        if (existing.Method is not null
            && state.Methods[existing.Index] is { ExplicitInterfaceName: null } target
            && HasMatchingRefKinds(existing.Method, method)
            && AcceptsTypeArgumentsOf(target, method))
        {
            if (GetSignatureKey(existing.Method) == GetSignatureKey(method)
                // Only the type parameter names differ. Interfaces passed to Mock.Of separately each have a
                // setup for this. An interface that inherits both has only the first one's.
                || (target.OwnerTypeIndex == ownerTypeIndex
                    && GetSignatureKey(existing.Method, positionalReturnType: true) == GetSignatureKey(method, positionalReturnType: true)))
            {
                return new(MethodSlotKind.ExplicitDelegate, existing.Index, target.MemberId);
            }

            if (CanDelegateReturnType(existing.Method.ReturnType, method.ReturnType))
            {
                return new(MethodSlotKind.ExplicitDelegate, existing.Index, sharedMemberId);
            }
        }

        return new(MethodSlotKind.Explicit, SharedMemberId: sharedMemberId);
    }

    /// <summary>Adds the public method or explicit implementation that <paramref name="slot"/> calls for.</summary>
    private static void AddMethodSlot(IMethodSymbol method, MethodSlot slot, string interfaceFqn, Compilation compilation,
        DiscoveryState state, int ownerTypeIndex)
    {
        var fullKey = GetFullMethodKey(method);
        state.SeenMethods.TryAdd(GetMethodKey(method), (state.Methods.Count, method));
        // An index below zero is a class member that the explicit impl now stands in for.
        if (!state.SeenFullMethods.TryGetValue(fullKey, out var index) || index < 0) state.SeenFullMethods[fullKey] = state.Methods.Count;

        var explicitName = slot.Kind == MethodSlotKind.Public ? null : interfaceFqn;
        if (explicitName is not null) state.SeenExplicitImpls.Add($"{interfaceFqn}|{fullKey}");
        else state.SeenPublicMethodNames.Add(method.Name);

        var model = CreateMethodModel(method, ref state.MemberIdCounter, explicitName, interfaceFqn,
            explicitInterfaceCanDelegate: slot.Kind == MethodSlotKind.ExplicitDelegate, compilation: compilation,
            outerTypeParameterNames: state.OuterTypeParameterNames);
        if (slot.Kind == MethodSlotKind.ExplicitDelegate)
        {
            model = model with { TrimWarningSuppression = GetTrimWarningSuppression(state.Methods[slot.MemberIndex], model, compilation) };
        }
        if (slot.SharedMemberId is { } memberId)
        {
            model = model with { MemberId = memberId };
            state.MemberIdCounter--;
        }
        state.Methods.Add(Tag(model, ownerTypeIndex));
    }

    private static void ProcessClassMembers(
        ITypeSymbol typeSymbol,
        IAssemblySymbol? compilationAssembly,
        Compilation compilation,
        DiscoveryState state)
    {
        var methods = state.Methods;
        var properties = state.Properties;
        var events = state.Events;
        var seenMethods = state.SeenMethods;
        var seenFullMethods = state.SeenFullMethods;
        var seenProperties = state.SeenProperties;
        var seenEvents = state.SeenEvents;
        ref int memberIdCounter = ref state.MemberIdCounter;

        // Walk up the class hierarchy
        var current = typeSymbol;
        while (current != null && current.SpecialType != SpecialType.System_Object)
        {
            // Pre-compute per-level: are internal members of this type accessible?
            // Avoids repeated SymbolEqualityComparer + GivesAccessTo checks per member.
            var isExternalType = compilationAssembly is not null
                && !SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, compilationAssembly);
            var hasInternalAccess = isExternalType
                && compilationAssembly is not null
                && current.ContainingAssembly.GivesAccessTo(compilationAssembly);

            foreach (var member in current.GetMembers())
            {
                if (member.IsStatic) continue;

                // Skip private members
                if (member.DeclaredAccessibility == Accessibility.Private) continue;

                // Sealed overrides can't be re-overridden, but must still be registered
                // in the seen sets to block the base virtual from being collected.
                if (member is IMethodSymbol { IsSealed: true } sealedMethod)
                {
                    var sealedKey = GetMethodKey(sealedMethod);
                    MarkFullMethodSeen(sealedMethod, sealedKey);
                    seenMethods.TryAdd(sealedKey, NonMockableEntry);
                    state.SeenPublicMethodNames.Add(sealedMethod.Name);
                    continue;
                }
                if (member is IPropertySymbol { IsSealed: true } sealedProp)
                {
                    seenProperties.TryAdd($"P:{sealedProp.Name}", null);
                    if (!sealedProp.IsIndexer) state.SeenPublicPropertyNames.Add(sealedProp.Name);
                    continue;
                }

                // Skip members inaccessible from the compilation assembly
                // (e.g., internal virtual methods from external assemblies like Azure SDK)
                if (isExternalType && !IsMemberAccessibleFromExternal(member, compilationAssembly!, hasInternalAccess)) continue;

                // Non-virtual members are recorded in the seen-sets (but not collected) so that
                // base virtuals hidden by 'new' in a derived class are not emitted as overrides.
                switch (member)
                {
                    case IMethodSymbol method when method.MethodKind == MethodKind.Ordinary:
                    {
                        state.SeenPublicMethodNames.Add(method.Name);
                        var key = GetMethodKey(method);
                        // Seed both seen sets so the interface loop doesn't re-add class members
                        MarkFullMethodSeen(method, key);
                        // ref / ref readonly returns can't be routed through the mock engine —
                        // treat them as non-mockable so the inherited impl flows through unchanged.
                        if (method.ReturnsByRef || method.ReturnsByRefReadonly)
                        {
                            seenMethods.TryAdd(key, NonMockableEntry);
                            break;
                        }
                        if (method.IsAbstract || method.IsVirtual || method.IsOverride)
                        {
                            if (seenMethods.ContainsKey(key)) continue;
                            seenMethods[key] = (methods.Count, method);
                            seenFullMethods[GetFullMethodKey(method)] = methods.Count;
                            methods.Add(CreateMethodModel(method, ref memberIdCounter, null, compilationAssembly: compilationAssembly, compilation: compilation, outerTypeParameterNames: state.OuterTypeParameterNames));
                        }
                        else
                        {
                            seenMethods.TryAdd(key, NonMockableEntry);
                        }
                        break;
                    }

                    case IPropertySymbol property when !property.IsIndexer:
                    {
                        state.SeenPublicPropertyNames.Add(property.Name);
                        var key = $"P:{property.Name}";
                        if (property.IsAbstract || property.IsVirtual || property.IsOverride)
                        {
                            if (seenProperties.TryGetValue(key, out var existingIndex))
                            {
                                if (existingIndex.HasValue)
                                {
                                    MergePropertyAccessors(properties, existingIndex.Value, property, ref memberIdCounter, compilationAssembly);
                                }
                            }
                            else
                            {
                                seenProperties[key] = properties.Count;
                                properties.Add(CreatePropertyModel(property, ref memberIdCounter, null, compilationAssembly: compilationAssembly, compilation: compilation));
                            }
                        }
                        else if (!seenProperties.ContainsKey(key))
                        {
                            seenProperties[key] = null;
                        }
                        break;
                    }

                    case IPropertySymbol indexer when indexer.IsIndexer:
                    {
                        state.SeenPublicIndexerClrNames.Add(indexer.MetadataName);
                        var key = GetIndexerKey(indexer);
                        if (indexer.IsAbstract || indexer.IsVirtual || indexer.IsOverride)
                        {
                            if (seenProperties.TryGetValue(key, out var existingIndex))
                            {
                                if (existingIndex.HasValue)
                                {
                                    MergePropertyAccessors(properties, existingIndex.Value, indexer, ref memberIdCounter, compilationAssembly);
                                }
                            }
                            else
                            {
                                seenProperties[key] = properties.Count;
                                properties.Add(CreateIndexerModel(indexer, ref memberIdCounter, null, compilationAssembly: compilationAssembly, compilation: compilation));
                            }
                        }
                        else if (!seenProperties.ContainsKey(key))
                        {
                            seenProperties[key] = null;
                        }
                        break;
                    }

                    case IEventSymbol evt:
                    {
                        state.SeenPublicEventNames.Add(evt.Name);
                        var key = $"E:{evt.Name}";
                        if (evt.IsAbstract || evt.IsVirtual || evt.IsOverride)
                        {
                            if (seenEvents.ContainsKey(key)) continue;
                            var addedIndex = events.Count;
                            seenEvents[key] = addedIndex;
                            events.Add(CreateEventModel(evt, null, compilationAssembly: compilationAssembly, compilation: compilation));
                            state.SeenCompatibleEvents[$"{key}|{GetEventHandlerIdentity(evt.Type)}"] = addedIndex;
                        }
                        else
                        {
                            seenEvents.TryAdd(key, null);
                        }
                        break;
                    }
                }
            }

            current = current.BaseType;
        }

        void MarkFullMethodSeen(IMethodSymbol method, string key)
        {
            var hidden = seenMethods.TryGetValue(key, out var hiding) && hiding.Index >= 0;
            seenFullMethods.TryAdd(GetFullMethodKey(method), hidden ? null : NonMockableEntry.Index);
        }
    }

    /// <summary>
    /// Checks accessibility for a member known to be from an external assembly.
    /// Used in the hot loop where assembly identity is pre-computed per hierarchy level.
    /// </summary>
    private static bool IsMemberAccessibleFromExternal(ISymbol member, IAssemblySymbol compilationAssembly, bool hasInternalAccess)
    {
        var accessibility = member.DeclaredAccessibility;
        // Private: never accessible from another assembly (no InternalsVisibleTo equivalent for private).
        // ProtectedOrInternal (protected internal) is intentionally NOT blocked here:
        // the generated mock subclasses the target, so the protected part grants access.
        // ProtectedAndInternal (private protected) requires BOTH inheritance AND internal access.
        if (accessibility == Accessibility.Private)
            return false;
        if (accessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal)
        {
            if (!hasInternalAccess)
                return false;
        }

        return AreMemberSignatureTypesAccessible(member, compilationAssembly);
    }

    /// <summary>
    /// Full accessibility check for members where the containing assembly isn't pre-computed
    /// (used by DiscoverConstructors, IsAccessorAccessible and
    /// <see cref="InterfaceImplementability"/>). This is the single definition of "the generated
    /// impl can use this member" — anything it rejects is absent from the emitted mock, so callers
    /// deciding whether a type is mockable at all must ask exactly this question.
    /// </summary>
    internal static bool IsMemberAccessible(ISymbol member, IAssemblySymbol? compilationAssembly)
    {
        if (compilationAssembly is null) return true;

        var memberAssembly = member.ContainingAssembly;
        if (SymbolEqualityComparer.Default.Equals(memberAssembly, compilationAssembly))
            return true;

        var accessibility = member.DeclaredAccessibility;
        // Private: never reachable cross-assembly (no InternalsVisibleTo equivalent for private).
        if (accessibility == Accessibility.Private)
            return false;
        if (accessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal)
        {
            if (!memberAssembly.GivesAccessTo(compilationAssembly))
                return false;
        }

        return AreMemberSignatureTypesAccessible(member, compilationAssembly);
    }

    private static bool AreMemberSignatureTypesAccessible(ISymbol member, IAssemblySymbol compilationAssembly)
    {
        switch (member)
        {
            case IMethodSymbol method:
                if (!IsTypeAccessible(method.ReturnType, compilationAssembly)) return false;
                foreach (var param in method.Parameters)
                {
                    if (!IsTypeAccessible(param.Type, compilationAssembly)) return false;
                }
                return true;

            case IPropertySymbol property:
                return IsTypeAccessible(property.Type, compilationAssembly);

            case IEventSymbol evt:
                return IsTypeAccessible(evt.Type, compilationAssembly);

            default:
                return true;
        }
    }

    private static bool IsTypeAccessible(ITypeSymbol type, IAssemblySymbol compilationAssembly)
    {
        // Type parameters are always accessible
        if (type is ITypeParameterSymbol) return true;

        // Pointer types can't appear in mock override signatures (even same-assembly)
        if (type is IPointerTypeSymbol or IFunctionPointerTypeSymbol) return false;

        // Arrays: check element type
        if (type is IArrayTypeSymbol arrayType)
            return IsTypeAccessible(arrayType.ElementType, compilationAssembly);

        // Check the type itself before recursing into type arguments (short-circuits early)
        var typeAssembly = type.ContainingAssembly;
        if (typeAssembly is not null
            && !SymbolEqualityComparer.Default.Equals(typeAssembly, compilationAssembly))
        {
            var accessibility = type.DeclaredAccessibility;
            if (accessibility == Accessibility.Private) return false;
            if (accessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal)
            {
                if (!typeAssembly.GivesAccessTo(compilationAssembly)) return false;
            }
        }

        // For generic types, also check type arguments
        if (type is INamedTypeSymbol namedType)
        {
            foreach (var typeArg in namedType.TypeArguments)
            {
                if (!IsTypeAccessible(typeArg, compilationAssembly)) return false;
            }
        }

        return true;
    }

    private static string GetOverrideAccessModifier(ISymbol member, IAssemblySymbol? compilationAssembly)
        => member.DeclaredAccessibility switch
        {
            Accessibility.Protected => "protected",
            Accessibility.Internal => "internal",
            Accessibility.ProtectedAndInternal => "private protected",
            Accessibility.ProtectedOrInternal => HasInternalAccess(member, compilationAssembly) ? "protected internal" : "protected",
            _ => "public"
        };

    private static bool HasInternalAccess(ISymbol member, IAssemblySymbol? compilationAssembly)
    {
        if (compilationAssembly is null)
        {
            return true;
        }

        var memberAssembly = member.ContainingAssembly;
        return memberAssembly is null
            || SymbolEqualityComparer.Default.Equals(memberAssembly, compilationAssembly)
            || memberAssembly.GivesAccessTo(compilationAssembly);
    }

    private static string GetAccessorAccessModifier(
        IMethodSymbol? accessor,
        string propertyAccessModifier,
        IAssemblySymbol? compilationAssembly)
    {
        if (accessor is null)
        {
            return "";
        }

        var accessorAccessModifier = GetOverrideAccessModifier(accessor, compilationAssembly);
        return accessorAccessModifier == propertyAccessModifier ? "" : accessorAccessModifier;
    }

    /// <summary>
    /// Creates a MockMemberModel from a delegate type's Invoke method.
    /// </summary>
    public static MockMemberModel CreateDelegateInvokeModel(IMethodSymbol invokeMethod, ref int memberIdCounter, Compilation compilation)
    {
        return CreateMethodModel(invokeMethod, ref memberIdCounter, null, compilation: compilation);
    }

    private static MockMemberModel CreateMethodModel(IMethodSymbol method, ref int memberIdCounter, string? explicitInterfaceName, string? declaringInterfaceName = null, bool explicitInterfaceCanDelegate = false, IAssemblySymbol? compilationAssembly = null, Compilation compilation = null!, IReadOnlyCollection<string>? outerTypeParameterNames = null)
    {
        var methodKey = GetMethodKey(method);
        var fullMethodKey = GetFullMethodKey(method);
        var constraintKey = GetConstraintKey(method);

        // Every type display below renders through the scope, so colliding method type
        // parameters come out renamed consistently in signatures, constraints and defaults.
        using var renames = MethodTypeParameterRenames.Enter(method, outerTypeParameterNames);

        var returnType = method.ReturnType;
        var isAsync = returnType.IsAsyncReturnType();
        var isValueTask = returnType.IsValueTaskReturnType();
        var (unwrappedType, isVoidAsync) = returnType.GetUnwrappedReturnType();
        var isVoid = method.ReturnsVoid || isVoidAsync;

        // Check if the effective return type (unwrapped for async) is an interface with
        // static abstract members. Such types cannot be used as generic type arguments (CS8920).
        var effectiveReturnTypeSymbol = returnType.GetAsyncInnerTypeSymbol() ?? returnType;
        var returnTypeHasStaticAbstract = !isVoid && IsInterfaceWithStaticAbstractMembers(effectiveReturnTypeSymbol);
        var (autoMockFactoryMethod, autoMockByValueTypeParameters) = !isVoid
            ? GetAutoMockFactoryMethod(effectiveReturnTypeSymbol, compilation)
            : (null, EquatableArray<string>.Empty);

        return new MockMemberModel
        {
            Name = method.Name,
            MemberId = memberIdCounter++,
            MethodKey = methodKey,
            FullMethodKey = fullMethodKey,
            ConstraintKey = constraintKey,
            ReturnType = returnType.GetFullyQualifiedNameWithNullability(),
            UnwrappedReturnType = unwrappedType,
            IsVoid = isVoid,
            IsAsync = isAsync,
            IsValueTask = isValueTask,
            IsProperty = false,
            IsGenericMethod = method.IsGenericMethod,
            IsObjectMethodOverride = IsObjectMethodOverride(method),
            Parameters = new EquatableArray<MockParameterModel>(
                method.Parameters.Select(p => new MockParameterModel
                {
                    Name = EscapeIdentifier(p.Name),
                    Type = p.Type.GetMinimallyQualifiedNameWithNullability(),
                    FullyQualifiedType = p.Type.GetFullyQualifiedNameWithNullability(),
                    Direction = p.GetParameterDirection(),
                    HasDefaultValue = p.HasExplicitDefaultValue,
                    DefaultValueExpression = p.HasExplicitDefaultValue ? FormatDefaultValue(p) : null,
                    IsValueType = p.Type.IsValueType,
                    IsRefStruct = p.Type.MayBeRefStruct(),
                    SpanElementType = GetSpanElementType(p.Type),
                    // Only single-dimensional arrays get the params-expanded setup overload;
                    // params collections (C# 13) and params spans degrade to whole-value matching.
                    ParamsElementType = p.IsParams && p.Type is IArrayTypeSymbol paramsArray
                        ? paramsArray.ElementType.GetFullyQualifiedNameWithNullability()
                        : null
                }).ToImmutableArray()
            ),
            TypeParameters = new EquatableArray<MockTypeParameterModel>(
                method.TypeParameters.Select(tp => new MockTypeParameterModel
                {
                    Name = MethodTypeParameterRenames.GetName(tp),
                    Constraints = tp.GetGenericConstraints(),
                    DynamicallyAccessedMembersAttribute = tp.GetDynamicallyAccessedMembersAttribute(compilation),
                    HasReferenceTypeConstraint = tp.HasReferenceTypeConstraint,
                    IsReferenceType = tp.IsReferenceType,
                    HasValueTypeConstraint = tp.HasValueTypeConstraint,
                    HasAnnotatedNullableUsage = tp.NeedsDefaultConstraintForNullableUsage(method)
                }).ToImmutableArray()
            ),
            ExplicitInterfaceName = explicitInterfaceName,
            ExplicitInterfaceCanDelegate = explicitInterfaceCanDelegate,
            DeclaringInterfaceName = declaringInterfaceName,
            NullableAnnotation = returnType.NullableAnnotation.ToString(),
            SmartDefault = isVoid ? "" : returnType.GetSmartDefault(returnType.IsNullableAnnotated()),
            UnwrappedSmartDefault = ComputeUnwrappedSmartDefault(returnType, isVoid, isAsync),
            IsAbstractMember = method.IsAbstract,
            IsVirtualMember = method.IsVirtual || method.IsOverride,
            OverrideAccessModifier = GetOverrideAccessModifier(method, compilationAssembly),
            IsRefStructReturn = returnType.MayBeRefStruct(),
            AutoMockFactoryMethod = autoMockFactoryMethod,
            AutoMockByValueTypeParameters = autoMockByValueTypeParameters,
            IsSignatureAccessibleFromAssembly = IsMethodSignatureAccessibleFromAssembly(method, compilation),
            IsReturnTypeStaticAbstractInterface = returnTypeHasStaticAbstract,
            SpanReturnElementType = returnType.IsRefLikeType ? GetSpanElementType(returnType) : null,
            ObsoleteAttribute = GetObsoleteAttributeSyntax(method)
        };
    }

    /// <summary>
    /// True when <paramref name="method"/> overrides <c>Equals(object)</c>, <c>GetHashCode()</c> or
    /// <c>ToString()</c> of <see cref="object"/>. Resolved by symbol, so same-named overloads don't count.
    /// </summary>
    private static bool IsObjectMethodOverride(IMethodSymbol method)
    {
        if (!method.IsOverride)
        {
            return false;
        }

        var root = method;
        while (root.OverriddenMethod is { } overridden)
        {
            root = overridden;
        }

        return root.ContainingType.SpecialType == SpecialType.System_Object
            && root.Name is "Equals" or "GetHashCode" or "ToString";
    }

    private static bool IsMethodSignatureAccessibleFromAssembly(IMethodSymbol method, Compilation compilation)
        => TypeAccessibility.IsAccessibleFromAssembly(method.ReturnType, compilation)
            && method.Parameters.All(parameter =>
                TypeAccessibility.IsAccessibleFromAssembly(parameter.Type, compilation))
            && method.TypeParameters.All(typeParameter =>
                typeParameter.ConstraintTypes.All(constraint =>
                    TypeAccessibility.IsAccessibleFromAssembly(constraint, compilation)));

    /// <summary>
    /// When a property with the same name appears from multiple interfaces, merge getter/setter
    /// accessors so the generated class satisfies all interfaces.
    /// </summary>
    private static void MergePropertyAccessors(List<MockMemberModel> properties, int existingIndex,
        IPropertySymbol newProperty, ref int memberIdCounter, IAssemblySymbol? compilationAssembly = null)
    {
        var existing = properties[existingIndex];
        var newGetterAccessible = IsAccessorAccessible(newProperty.GetMethod, compilationAssembly);
        var newSetterAccessible = IsAccessorAccessible(newProperty.SetMethod, compilationAssembly);
        var needsGetter = !existing.HasGetter && newGetterAccessible;
        var needsSetter = !existing.HasSetter && newSetterAccessible;

        if (!needsGetter && !needsSetter) return;

        properties[existingIndex] = existing with
        {
            HasGetter = existing.HasGetter || newGetterAccessible,
            HasSetter = existing.HasSetter || newSetterAccessible,
            // The merged member's accessor kind follows whichever slot contributed the setter; a
            // slot that only widens an already-present setter cannot change it (#6829).
            IsInitOnly = existing.HasSetter ? existing.IsInitOnly
                : newSetterAccessible ? newProperty.SetMethod?.IsInitOnly == true : existing.IsInitOnly,
            SetterMemberId = existing.HasSetter ? existing.SetterMemberId
                : !newSetterAccessible ? existing.SetterMemberId
                // An explicit slot of this member can have brought a setter already.
                : properties.FirstOrDefault(p => p.IsSharedSlotAlias && p.HasSetter && p.MemberId == existing.MemberId)?.SetterMemberId
                    ?? memberIdCounter++
        };
    }

    /// <summary>
    /// Whether <paramref name="property"/> declares a setter of a different kind (<c>set</c> vs
    /// <c>init</c>) than the member already collected for the same signature. Such slots cannot
    /// share one implicit implementation — an implementation has to match its slot's accessor kind
    /// exactly — so the caller gives this slot its own explicit interface implementation (#6829).
    /// </summary>
    private static bool HasSetterKindCollision(MockMemberModel existing, IPropertySymbol property,
        IAssemblySymbol? compilationAssembly)
        => existing.HasSetter
            && IsAccessorAccessible(property.SetMethod, compilationAssembly)
            && existing.IsInitOnly != property.SetMethod!.IsInitOnly;

    /// <summary>
    /// Class-primary mocks: whether a member already collected leaves this slot of an additional
    /// interface unimplemented. An explicit impl satisfies no slot but its own, and an override can't add
    /// accessors its base virtual lacks (CS0546).
    /// </summary>
    private static bool NeedsExplicitImplBesideClassMember(MockMemberModel existing, IPropertySymbol property)
        => existing.ExplicitInterfaceName is not null
            || (!existing.HasGetter && property.GetMethod is not null)
            || (!existing.HasSetter && property.SetMethod is not null);

    /// <summary>
    /// Adds an explicit implementation of <paramref name="property"/>, unless the same interface was
    /// already reached another way. It reuses the ids of a collected member with the same signature, so
    /// both slots dispatch on one logical member and a single setup or verification covers whichever
    /// slot the caller goes through.
    /// </summary>
    private static void AddExplicitProperty(IPropertySymbol property, string key, string interfaceFqn,
        IAssemblySymbol? compilationAssembly, Compilation compilation, DiscoveryState state, int ownerTypeIndex)
    {
        if (!state.SeenExplicitImpls.Add($"{interfaceFqn}|{key}")) return;

        var unusedIds = 0;
        var model = property.IsIndexer
            ? CreateIndexerModel(property, ref unusedIds, interfaceFqn, interfaceFqn, compilationAssembly, compilation)
            : CreatePropertyModel(property, ref unusedIds, interfaceFqn, interfaceFqn, compilationAssembly, compilation);

        state.Properties.Add(ShareIds(Tag(model, ownerTypeIndex), state));
    }

    /// <summary>
    /// Gives the model the ids of the members with the same signature, or new ones where there are none.
    /// The setter can come from another member than the getter, because slots declare different accessors.
    /// </summary>
    private static MockMemberModel ShareIds(MockMemberModel model, DiscoveryState state)
    {
        var sameSignature = state.Properties.Where(p => p.IsStaticAbstract == model.IsStaticAbstract
            && (p.PropertyKey == model.PropertyKey
                // Interfaces passed to Mock.Of separately each have a setup for a property that differs only in
                // nullability. An interface that inherits both has only the first one's.
                || (p.OwnerTypeIndex == model.OwnerTypeIndex && p.UnannotatedPropertyKey == model.UnannotatedPropertyKey)));
        var shared = sameSignature.FirstOrDefault();

        return model with
        {
            MemberId = shared?.MemberId ?? state.MemberIdCounter++,
            SetterMemberId = model.HasSetter
                ? sameSignature.FirstOrDefault(p => p.HasSetter)?.SetterMemberId ?? state.MemberIdCounter++
                : 0,
            IsSharedSlotAlias = shared is not null
        };
    }

    /// <summary>
    /// Returns true if the accessor exists AND is accessible from the compilation assembly.
    /// Needed because e.g. `internal set` on an external type exists in the symbol but can't be overridden.
    /// </summary>
    private static bool IsAccessorAccessible(IMethodSymbol? accessor, IAssemblySymbol? compilationAssembly)
        => accessor is not null && IsMemberAccessible(accessor, compilationAssembly);

    private static MockMemberModel CreatePropertyModel(IPropertySymbol property, ref int memberIdCounter, string? explicitInterfaceName, string? declaringInterfaceName = null, IAssemblySymbol? compilationAssembly = null, Compilation compilation = null!)
    {
        var hasGetter = IsAccessorAccessible(property.GetMethod, compilationAssembly);
        var hasSetter = IsAccessorAccessible(property.SetMethod, compilationAssembly);
        var getterId = memberIdCounter++;
        var setterId = hasSetter ? memberIdCounter++ : 0;
        var propertyObsolete = GetObsoleteAttributeSyntax(property);
        var overrideAccessModifier = GetOverrideAccessModifier(property, compilationAssembly);
        var autoMock = GetAutoMockFactoryMethod(property.Type, compilation);

        return new MockMemberModel
        {
            Name = property.Name,
            PropertyKey = $"P:{property.Name}:{property.Type.GetFullyQualifiedNameWithNullability()}",
            UnannotatedPropertyKey = $"P:{property.Name}:{property.Type.GetFullyQualifiedName()}",
            MemberId = getterId,
            ReturnType = property.Type.GetFullyQualifiedNameWithNullability(),
            UnwrappedReturnType = property.Type.GetFullyQualifiedNameWithNullability(),
            IsVoid = false,
            IsAsync = false,
            IsProperty = true,
            HasGetter = hasGetter,
            HasSetter = hasSetter,
            IsInitOnly = hasSetter && property.SetMethod?.IsInitOnly == true,
            OwnHasGetter = hasGetter,
            OwnHasSetter = hasSetter,
            SetterMemberId = setterId,
            ExplicitInterfaceName = explicitInterfaceName,
            DeclaringInterfaceName = declaringInterfaceName,
            NullableAnnotation = property.Type.NullableAnnotation.ToString(),
            SmartDefault = property.Type.GetSmartDefault(property.Type.IsNullableAnnotated()),
            IsAbstractMember = property.IsAbstract,
            IsVirtualMember = property.IsVirtual || property.IsOverride,
            OverrideAccessModifier = overrideAccessModifier,
            GetterAccessModifier = GetAccessorAccessModifier(property.GetMethod, overrideAccessModifier, compilationAssembly),
            SetterAccessModifier = GetAccessorAccessModifier(property.SetMethod, overrideAccessModifier, compilationAssembly),
            IsRefStructReturn = property.Type.IsRefLikeType,
            AutoMockFactoryMethod = autoMock.Factory,
            AutoMockByValueTypeParameters = autoMock.ByValueTypeParameters,
            IsSignatureAccessibleFromAssembly = IsPropertySignatureAccessibleFromAssembly(property, compilation),
            IsReturnTypeStaticAbstractInterface = IsInterfaceWithStaticAbstractMembers(property.Type),
            SpanReturnElementType = property.Type.IsRefLikeType ? GetSpanElementType(property.Type) : null,
            ObsoleteAttribute = propertyObsolete,
            GetterObsoleteAttribute = GetAccessorObsoleteAttributeSyntax(propertyObsolete, property.GetMethod),
            SetterObsoleteAttribute = GetAccessorObsoleteAttributeSyntax(propertyObsolete, property.SetMethod)
        };
    }

    private static bool IsPropertySignatureAccessibleFromAssembly(IPropertySymbol property, Compilation compilation)
        => TypeAccessibility.IsAccessibleFromAssembly(property.Type, compilation)
            && property.Parameters.All(parameter =>
                TypeAccessibility.IsAccessibleFromAssembly(parameter.Type, compilation));

    /// <summary>Returns the [Obsolete] attribute for a single accessor, but only when the
    /// containing property is NOT itself marked obsolete. When the property is marked, the
    /// property-level emission already covers the accessor and emitting both would duplicate.
    /// Takes the already-computed property-level attribute string to avoid re-iterating
    /// <c>property.GetAttributes()</c> for each accessor.</summary>
    private static string GetAccessorObsoleteAttributeSyntax(string propertyObsoleteAttribute, IMethodSymbol? accessor)
    {
        if (accessor is null)
        {
            return "";
        }
        if (propertyObsoleteAttribute.Length > 0)
        {
            return "";
        }
        return GetObsoleteAttributeSyntax(accessor);
    }

    /// <summary>
    /// Discovers constructors usable by the generated subclass. Partial-mock factories also need
    /// to name every parameter type; wrap factories only accept an existing instance.
    /// </summary>
    public static EquatableArray<MockConstructorModel> DiscoverConstructors(
        INamedTypeSymbol typeSymbol,
        Compilation compilation,
        bool requiresFactoryAccessibleParameterTypes,
        CancellationToken cancellationToken)
    {
        var constructors = new List<MockConstructorModel>();

        foreach (var ctor in typeSymbol.InstanceConstructors)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (ctor.DeclaredAccessibility == Accessibility.Private)
            {
                continue;
            }

            if (!IsMemberAccessible(ctor, compilation.Assembly))
            {
                continue;
            }

            if (requiresFactoryAccessibleParameterTypes
                && !ctor.Parameters.All(p => TypeAccessibility.IsAccessibleFromAssembly(p.Type, compilation)))
            {
                continue;
            }

            constructors.Add(new MockConstructorModel
            {
                HasPubliclyAccessibleParameterTypes = ctor.Parameters.All(
                    p => TypeAccessibility.IsEffectivelyPublic(p.Type)),
                Parameters = new EquatableArray<MockParameterModel>(
                    ctor.Parameters.Select(p => new MockParameterModel
                    {
                        Name = EscapeIdentifier(p.Name),
                        Type = p.Type.GetMinimallyQualifiedNameWithNullability(),
                        FullyQualifiedType = p.Type.GetFullyQualifiedNameWithNullability(),
                        Direction = p.GetParameterDirection(),
                        HasDefaultValue = p.HasExplicitDefaultValue,
                        DefaultValueExpression = p.HasExplicitDefaultValue ? FormatDefaultValue(p) : null,
                        IsValueType = p.Type.IsValueType,
                        IsRefStruct = p.Type.IsRefLikeType
                    }).ToImmutableArray()
                )
            });
        }

        return new EquatableArray<MockConstructorModel>(constructors.ToImmutableArray());
    }

    private static MockMemberModel CreateIndexerModel(IPropertySymbol indexer, ref int memberIdCounter, string? explicitInterfaceName, string? declaringInterfaceName = null, IAssemblySymbol? compilationAssembly = null, Compilation compilation = null!)
    {
        var hasGetter = IsAccessorAccessible(indexer.GetMethod, compilationAssembly);
        var hasSetter = IsAccessorAccessible(indexer.SetMethod, compilationAssembly);
        var getterId = memberIdCounter++;
        var setterId = hasSetter ? memberIdCounter++ : 0;
        var indexerObsolete = GetObsoleteAttributeSyntax(indexer);
        var autoMock = GetAutoMockFactoryMethod(indexer.Type, compilation);
        var overrideAccessModifier = GetOverrideAccessModifier(indexer, compilationAssembly);

        return new MockMemberModel
        {
            Name = "this",
            PropertyKey = GetIndexerSignatureKey(indexer),
            UnannotatedPropertyKey = GetIndexerSignatureKey(indexer),
            IndexerParamsKey = GetIndexerKey(indexer),
            MemberId = getterId,
            SetterMemberId = setterId,
            ReturnType = indexer.Type.GetFullyQualifiedNameWithNullability(),
            UnwrappedReturnType = indexer.Type.GetFullyQualifiedNameWithNullability(),
            IsVoid = false,
            IsAsync = false,
            IsProperty = true,
            IsIndexer = true,
            HasGetter = hasGetter,
            HasSetter = hasSetter,
            IsInitOnly = hasSetter && indexer.SetMethod?.IsInitOnly == true,
            OwnHasGetter = hasGetter,
            OwnHasSetter = hasSetter,
            Parameters = new EquatableArray<MockParameterModel>(
                indexer.Parameters.Select(p => new MockParameterModel
                {
                    Name = EscapeIdentifier(p.Name),
                    Type = p.Type.GetMinimallyQualifiedNameWithNullability(),
                    FullyQualifiedType = p.Type.GetFullyQualifiedNameWithNullability(),
                    Direction = p.GetParameterDirection(),
                    IsValueType = p.Type.IsValueType
                }).ToImmutableArray()
            ),
            ExplicitInterfaceName = explicitInterfaceName,
            DeclaringInterfaceName = declaringInterfaceName,
            NullableAnnotation = indexer.Type.NullableAnnotation.ToString(),
            SmartDefault = indexer.Type.GetSmartDefault(indexer.Type.IsNullableAnnotated()),
            IsAbstractMember = indexer.IsAbstract,
            IsVirtualMember = indexer.IsVirtual || indexer.IsOverride,
            OverrideAccessModifier = overrideAccessModifier,
            GetterAccessModifier = GetAccessorAccessModifier(indexer.GetMethod, overrideAccessModifier, compilationAssembly),
            SetterAccessModifier = GetAccessorAccessModifier(indexer.SetMethod, overrideAccessModifier, compilationAssembly),
            IsRefStructReturn = indexer.Type.IsRefLikeType,
            AutoMockFactoryMethod = autoMock.Factory,
            AutoMockByValueTypeParameters = autoMock.ByValueTypeParameters,
            IsSignatureAccessibleFromAssembly = IsPropertySignatureAccessibleFromAssembly(indexer, compilation),
            IsReturnTypeStaticAbstractInterface = IsInterfaceWithStaticAbstractMembers(indexer.Type),
            SpanReturnElementType = indexer.Type.IsRefLikeType ? GetSpanElementType(indexer.Type) : null,
            ObsoleteAttribute = indexerObsolete,
            GetterObsoleteAttribute = GetAccessorObsoleteAttributeSyntax(indexerObsolete, indexer.GetMethod),
            SetterObsoleteAttribute = GetAccessorObsoleteAttributeSyntax(indexerObsolete, indexer.SetMethod)
        };
    }

    private static (string? Factory, EquatableArray<string> ByValueTypeParameters) GetAutoMockFactoryMethod(ITypeSymbol returnType, Compilation compilation)
    {
        var effectiveReturnType = returnType.GetAsyncInnerTypeSymbol() ?? returnType;
        if (effectiveReturnType is not INamedTypeSymbol namedType)
            return (null, EquatableArray<string>.Empty);

        if (namedType.TypeKind != TypeKind.Interface)
            return (null, EquatableArray<string>.Empty);

        var namespaceName = namedType.ContainingNamespace?.ToDisplayString() ?? "";
        if (namespaceName == "System" || namespaceName.StartsWith("System.", StringComparison.Ordinal)
            || namespaceName == "Microsoft" || namespaceName.StartsWith("Microsoft.", StringComparison.Ordinal)
            || namespaceName == "Windows" || namespaceName.StartsWith("Windows.", StringComparison.Ordinal))
        {
            return (null, EquatableArray<string>.Empty);
        }

        if (IsInterfaceWithStaticAbstractMembers(effectiveReturnType))
            return (null, EquatableArray<string>.Empty);

        // Interfaces with abstract members this compilation can't access are never generated
        // (CollectTransitiveInterfaceTypes skips them), so referencing their factory would be a
        // CS0400 on a type that was deliberately left out. See issue #6491.
        if (!InterfaceImplementability.CanBeImplemented(namedType.OriginalDefinition, compilation))
            return (null, EquatableArray<string>.Empty);

        var baseName = namedType.OriginalDefinition.GetGeneratedMockBaseName();
        var factoryNamespace = namedType.OriginalDefinition.GetGeneratedMockNamespace(compilation);
        var globalPrefix = Builders.MockImplBuilder.ToGlobalPrefix(factoryNamespace);

        if (!namedType.IsGenericType)
        {
            return ($"{globalPrefix}{baseName}MockFactory.CreateAutoMock", EquatableArray<string>.Empty);
        }

        // The returned interface's generated factory drops 'allows ref struct' from a type parameter
        // it takes by value (#8166), so it cannot be closed over a type parameter that may still be a
        // ref struct (#8170). A method type parameter keeps the anti-constraint in the generated
        // override, so the factory is dropped now. A type parameter of the mocked type keeps it only
        // when the mocked type never takes it by value, which is decided once all members are known.
        var byValueTypeParameters = ImmutableArray.CreateBuilder<string>();
        var definition = namedType.OriginalDefinition;
        for (var i = 0; i < namedType.TypeArguments.Length; i++)
        {
            if (namedType.TypeArguments[i] is not ITypeParameterSymbol argument
                || !argument.AllowsRefStruct()
                || !TakesValueOf(definition, definition.TypeParameters[i]))
            {
                continue;
            }

            if (argument.TypeParameterKind == TypeParameterKind.Method)
                return (null, EquatableArray<string>.Empty);

            byValueTypeParameters.Add(argument.Name);
        }

        var typeArguments = string.Join(", ", namedType.TypeArguments.Select(x => x.GetFullyQualifiedNameWithNullability()));
        return ($"{globalPrefix}{baseName}MockFactory.CreateAutoMock<{typeArguments}>", new EquatableArray<string>(byValueTypeParameters.ToImmutable()));
    }

    /// <summary>
    /// Whether a member of <paramref name="interfaceType"/> or of an interface it extends takes or
    /// returns a value of <paramref name="typeParameter"/>. This may count more members than the
    /// generated mock does, which only costs an auto-mock, never compilation.
    /// </summary>
    private static bool TakesValueOf(INamedTypeSymbol interfaceType, ITypeParameterSymbol typeParameter)
    {
        bool IsValue(ITypeSymbol type) => SymbolEqualityComparer.Default.Equals(type, typeParameter);

        foreach (var type in interfaceType.AllInterfaces.Prepend(interfaceType))
        {
            foreach (var member in type.GetMembers())
            {
                var takesValue = member switch
                {
                    IMethodSymbol method => IsValue(method.ReturnType) || method.Parameters.Any(p => IsValue(p.Type)),
                    IPropertySymbol property => IsValue(property.Type) || property.Parameters.Any(p => IsValue(p.Type)),
                    _ => false
                };

                if (takesValue)
                    return true;
            }
        }

        return false;
    }

    private static MockEventModel CreateEventModel(IEventSymbol evt, string? explicitInterfaceName, string? declaringInterfaceName = null, IAssemblySymbol? compilationAssembly = null, Compilation compilation = null!)
    {
        var eventHandlerType = evt.Type.GetFullyQualifiedNameWithNullability();

        // Determine if this is an EventHandler pattern (sender + args)
        var isEventHandlerPattern = IsEventHandlerType(evt.Type);

        // Get the delegate's Invoke method to inspect parameters
        var invokeMethod = (evt.Type as INamedTypeSymbol)?.DelegateInvokeMethod;

        string raiseParameters;
        string invokeArgs;
        string eventArgsType;
        IParameterSymbol[] raiseParams;

        if (invokeMethod is null || invokeMethod.Parameters.Length == 0)
        {
            // Parameterless delegate (e.g., Action)
            raiseParameters = "";
            invokeArgs = "";
            eventArgsType = "";
            raiseParams = [];
        }
        else if (isEventHandlerPattern && invokeMethod.Parameters.Length >= 2)
        {
            // EventHandler pattern: skip sender (first param), expose remaining as raise params
            var argsParams = invokeMethod.Parameters.Skip(1).ToArray();
            raiseParameters = string.Join(", ", argsParams.Select(p => $"{p.Type.GetFullyQualifiedName()} {EscapeIdentifier(p.Name)}"));
            invokeArgs = "this, " + string.Join(", ", argsParams.Select(p => p.GetParameterDirection().KeywordPrefix() + EscapeIdentifier(p.Name)));
            eventArgsType = argsParams.Length == 1
                ? argsParams[0].Type.GetFullyQualifiedName()
                : raiseParameters; // fallback for multi-arg EventHandler subtypes
            raiseParams = argsParams;
        }
        else
        {
            // Custom delegate (Action<T>, Func<T>, user-defined): expose all params
            raiseParameters = string.Join(", ", invokeMethod.Parameters.Select(p => $"{p.Type.GetFullyQualifiedName()} {EscapeIdentifier(p.Name)}"));
            invokeArgs = string.Join(", ", invokeMethod.Parameters.Select(p => p.GetParameterDirection().KeywordPrefix() + EscapeIdentifier(p.Name)));
            eventArgsType = raiseParameters;
            raiseParams = invokeMethod.Parameters.ToArray();
        }

        var raiseParameterList = new EquatableArray<MockParameterModel>(
            raiseParams.Select(p => new MockParameterModel
            {
                Name = EscapeIdentifier(p.Name),
                FullyQualifiedType = p.Type.GetFullyQualifiedNameWithNullability(),
                Type = p.Type.GetMinimallyQualifiedNameWithNullability(),
                Direction = p.GetParameterDirection(),
                IsValueType = p.Type.IsValueType,
                IsRefStruct = p.Type.IsRefLikeType || p.Type is ITypeParameterSymbol typeParam && typeParam.AllowsRefStruct()
            }).ToImmutableArray());

        return new MockEventModel
        {
            Name = evt.Name,
            EventHandlerType = eventHandlerType,
            EventHandlerIdentity = GetEventHandlerIdentity(evt.Type),
            InvokeArgs = invokeArgs,
            EventArgsType = eventArgsType,
            ExplicitInterfaceName = explicitInterfaceName,
            DeclaringInterfaceName = declaringInterfaceName,
            OverrideAccessModifier = GetOverrideAccessModifier(evt, compilationAssembly),
            IsSignatureAccessibleFromAssembly = TypeAccessibility.IsAccessibleFromAssembly(evt.Type, compilation),
            RaiseParameterList = raiseParameterList,
            RaiseParametersPubliclyNameable = raiseParams.All(p => TypeAccessibility.IsEffectivelyPublic(p.Type)),
            ObsoleteAttribute = GetObsoleteAttributeSyntax(evt)
        };
    }

    private static bool IsEventHandlerType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        // Check if the type is System.EventHandler or System.EventHandler<T>
        var fullName = namedType.ConstructedFrom.ToDisplayString();
        return fullName == "System.EventHandler" || fullName == "System.EventHandler<TEventArgs>";
    }

    private static string ComputeUnwrappedSmartDefault(ITypeSymbol returnType, bool isVoid, bool isAsync)
    {
        if (isVoid) return "";
        if (!isAsync) return returnType.GetSmartDefault(returnType.IsNullableAnnotated());

        // For async generic types (Task<T>/ValueTask<T>), get the inner type's smart default
        var innerType = returnType.GetAsyncInnerTypeSymbol();
        if (innerType is not null)
        {
            return innerType.GetSmartDefault(innerType.IsNullableAnnotated());
        }

        // Fallback (shouldn't happen for async non-void)
        return "default!";
    }

    private static string GetIndexerKey(IPropertySymbol indexer)
        => $"I:[{string.Join(',', indexer.Parameters.Select(p => p.Type.GetFullyQualifiedName()))}]";

    private static string GetIndexerSignatureKey(IPropertySymbol indexer)
        => $"{GetIndexerKey(indexer)}:{indexer.Type.GetFullyQualifiedName()}";

    private static string GetMethodKey(IMethodSymbol method)
    {
        using var positionalNames = MethodTypeParameterRenames.EnterPositional(method);
        var paramTypes = string.Join(',', method.Parameters.Select(p =>
            p.Type.GetFullyQualifiedName() + (p.RefKind != RefKind.None ? "&" : "")));
        var typeParams = method.TypeParameters.Length > 0 ? $"`{method.TypeParameters.Length.ToString(CultureInfo.InvariantCulture)}" : "";
        return $"M:{method.Name}{typeParams}({paramTypes})";
    }

    /// <summary>
    /// Full method key INCLUDING return type and constraints — used to distinguish interface methods
    /// that share name+params but that one method cannot implement (e.g. IEnumerable&lt;T&gt;.GetEnumerator
    /// vs IEnumerable.GetEnumerator). The second one needs explicit interface implementation.
    /// A return type that names its type parameter differently (T Get&lt;T&gt;() vs U Get&lt;U&gt;())
    /// also counts as different: interfaces passed to Mock.Of separately each have a setup for it.
    /// </summary>
    private static string GetFullMethodKey(IMethodSymbol method)
        => GetSignatureKey(method) + GetConstraintKey(method);

    private static string GetSignatureKey(IMethodSymbol method, bool positionalReturnType = false)
    {
        using var positionalNames = MethodTypeParameterRenames.EnterPositional(method);
        var paramTypes = string.Join(',', method.Parameters.Select(p =>
            p.Type.GetFullyQualifiedName() + FormatRefKindKey(p.RefKind)));
        var typeParams = method.TypeParameters.Length > 0 ? $"`{method.TypeParameters.Length.ToString(CultureInfo.InvariantCulture)}" : "";
        var prefix = $"M:{method.Name}{typeParams}({paramTypes})";
        if (positionalReturnType) return $"{prefix}:{method.ReturnType.GetFullyQualifiedName()}";

        positionalNames.Dispose();
        return $"{prefix}:{method.ReturnType.GetFullyQualifiedName()}";
    }

    private static string FormatRefKindKey(RefKind refKind) => refKind switch
    {
        RefKind.None => "",
        RefKind.Ref => "&ref",
        RefKind.Out => "&out",
        RefKind.In => "&in",
        _ => $"&{((int)refKind).ToString(CultureInfo.InvariantCulture)}"
    };

    private static bool HasMatchingRefKinds(IMethodSymbol first, IMethodSymbol second)
    {
        if (first.Parameters.Length != second.Parameters.Length) return false;
        for (var i = 0; i < first.Parameters.Length; i++)
        {
            if (first.Parameters[i].RefKind != second.Parameters[i].RefKind) return false;
        }
        return true;
    }

    /// <summary>Whether <paramref name="target"/> can be called with every type argument that <paramref name="method"/> allows.</summary>
    private static bool AcceptsTypeArgumentsOf(MockMemberModel target, IMethodSymbol method)
        => target.ConstraintKey == GetConstraintKey(method)
            || (target.ConstraintKey is "" && !method.TypeParameters.Any(typeParameter => typeParameter.AllowsRefStruct()));

    /// <summary>
    /// The constraints C# compares to match an implementation to an interface method (CS0425): by type
    /// parameter position, in any order, and without nullability, which only causes warnings.
    /// </summary>
    private static string GetConstraintKey(IMethodSymbol method)
    {
        using var positionalNames = MethodTypeParameterRenames.EnterPositional(method);
        var key = new System.Text.StringBuilder();
        foreach (var typeParameter in method.TypeParameters)
        {
            var constraints = typeParameter.ConstraintTypes
                .Where(type => type.SpecialType != SpecialType.System_Object)
                .Select(type => type.GetFullyQualifiedName())
                .ToList();
            if (typeParameter.HasReferenceTypeConstraint) constraints.Add("class");
            if (typeParameter.HasUnmanagedTypeConstraint) constraints.Add("unmanaged");
            else if (typeParameter.HasValueTypeConstraint) constraints.Add("struct");
            if (typeParameter.HasConstructorConstraint) constraints.Add("new()");
            if (typeParameter.AllowsRefStruct()) constraints.Add("allows ref struct");
            if (constraints.Count == 0) continue;

            constraints.Sort(System.StringComparer.Ordinal);
            key.Append($" where {MethodTypeParameterRenames.GetName(typeParameter)}:{string.Join(",", constraints)}");
        }
        return key.ToString();
    }

    /// <summary>
    /// Returns true if <paramref name="publicReturnType"/> is assignable to
    /// <paramref name="explicitReturnType"/>, meaning the explicit impl can safely
    /// delegate to the public method (e.g. IEnumerator&lt;T&gt; → IEnumerator).
    /// </summary>
    private static bool CanDelegateReturnType(ITypeSymbol publicReturnType, ITypeSymbol explicitReturnType)
    {
        if (explicitReturnType.TypeKind != TypeKind.Interface) return false;
        if (SymbolEqualityComparer.Default.Equals(publicReturnType, explicitReturnType)) return true;
        return publicReturnType.AllInterfaces.Any(i =>
            SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, explicitReturnType.OriginalDefinition));
    }

    private static string? FormatDefaultValue(IParameterSymbol param)
    {
        if (!param.HasExplicitDefaultValue) return null;
        var value = param.ExplicitDefaultValue;
        if (value is null) return "default";
        if (value is string s) return $"\"{s}\"";
        if (value is bool b) return b ? "true" : "false";
        if (value is char c) return $"'{c}'";
        return value.ToString();
    }

    /// <summary>
    /// If <paramref name="symbol"/> carries <see cref="System.ObsoleteAttribute"/>, returns
    /// the C# attribute syntax to copy onto a generated forward/override (preserving the
    /// message, IsError flag, and the C# 10+ <c>DiagnosticId</c> / <c>UrlFormat</c> named
    /// arguments). Returns empty string when the member is not obsolete. Suppresses
    /// CS0612/CS0618 inside the generated body and resolves CS0672 on overrides.
    /// </summary>
    private static string GetObsoleteAttributeSyntax(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            var attrClass = attr.AttributeClass;
            if (attrClass is null)
            {
                continue;
            }
            if (!string.Equals(attrClass.Name, "ObsoleteAttribute", StringComparison.Ordinal))
            {
                continue;
            }
            if (!string.Equals(attrClass.ContainingNamespace?.ToDisplayString(), "System", StringComparison.Ordinal))
            {
                continue;
            }

            var positional = new List<string>();
            var args = attr.ConstructorArguments;
            if (args.Length >= 1)
            {
                var message = args[0].Value as string;
                positional.Add(message is null ? "null" : EscapeStringLiteral(message));
            }
            if (args.Length >= 2)
            {
                var isError = args[1].Value is bool b && b;
                positional.Add(isError ? "true" : "false");
            }

            // C# 10+ named arguments. DiagnosticId lets consumers suppress the generated
            // obsolete warning using their custom ID instead of CS0618. UrlFormat surfaces
            // a documentation link in IDE tooltips.
            //
            // Only the string-valued named arguments DiagnosticId and UrlFormat are preserved.
            // System.ObsoleteAttribute defines no others today. If .NET adds new ones, the
            // generated attribute will still compile but won't carry the extra metadata.
            // Extend this loop when a new named arg is added.
            var named = new List<string>();
            foreach (var na in attr.NamedArguments)
            {
                if (na.Value.Value is not string strValue)
                {
                    continue;
                }
                if (string.Equals(na.Key, "DiagnosticId", StringComparison.Ordinal)
                 || string.Equals(na.Key, "UrlFormat", StringComparison.Ordinal))
                {
                    named.Add($"{na.Key} = {EscapeStringLiteral(strValue)}");
                }
            }

            if (positional.Count == 0 && named.Count == 0)
            {
                return "[global::System.Obsolete]";
            }
            var allArgs = string.Join(", ", positional.Concat(named));
            return $"[global::System.Obsolete({allArgs})]";
        }
        return "";
    }

    /// <summary>Wraps a string in C# double-quoted literal syntax, escaping backslashes,
    /// quotes, and the newline/carriage-return/tab whitespace escapes that would otherwise
    /// produce a syntactically invalid multi-line string literal.</summary>
    private static string EscapeStringLiteral(string value)
        => "\"" + value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t")
            + "\"";

    /// <summary>
    /// For ReadOnlySpan&lt;T&gt; or Span&lt;T&gt; types, returns the fully qualified element type.
    /// Returns null for all other types.
    /// </summary>
    private static string? GetSpanElementType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } namedType)
        {
            return null;
        }

        var constructed = namedType.ConstructedFrom;
        var ns = constructed.ContainingNamespace?.ToDisplayString();
        var name = constructed.MetadataName;

        if (ns == "System" && name is "ReadOnlySpan`1" or "Span`1")
        {
            return namedType.TypeArguments[0].GetFullyQualifiedName();
        }

        return null;
    }

    /// <summary>
    /// Internal predicate consumed only by <see cref="TryCollectStaticAbstractFromInterface"/>.
    /// Class targets already provide the concrete static impl that satisfies any static-abstract
    /// interface members; emitting a bridge interface for them would produce CS0527 (class in
    /// interface list) and CS0540 (explicit interface impl on a type that doesn't list the
    /// interface). Centralised here so no caller can bypass the gate by accident.
    /// </summary>
    private static bool ShouldCollectStaticAbstractFromInterfaces(ITypeSymbol typeSymbol)
        => typeSymbol.TypeKind == TypeKind.Interface;

    /// <summary>
    /// Gated entry point used by every interface-member discovery loop for static members.
    /// Derives the static-abstract collection flag from <paramref name="typeSymbol"/> internally
    /// so that adding a future loop cannot silently re-introduce a class-target regression
    /// (CS0527 / CS0540 from a class being treated like an interface) — the only way to collect
    /// a static-abstract member is through this helper.
    /// </summary>
    private static void TryCollectStaticAbstractFromInterface(
        ISymbol member,
        ITypeSymbol typeSymbol,
        string interfaceFqn,
        DiscoveryState state,
        Compilation compilation)
    {
        if (!member.IsAbstract) return;
        if (!ShouldCollectStaticAbstractFromInterfaces(typeSymbol)) return;

        CollectStaticAbstractMember(member, interfaceFqn, state, compilation);
    }

    /// <summary>
    /// Returns true when the given type symbol is an interface that contains static abstract members
    /// (directly or via inherited interfaces) without a most specific implementation.
    /// Such types cannot be used as generic type arguments (CS8920).
    /// </summary>
    private static bool IsInterfaceWithStaticAbstractMembers(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } namedType)
        {
            return false;
        }

        // Check both direct members and inherited interface members.
        // AllInterfaces does NOT include the type itself, so we check both.
        return namedType.GetMembers()
            .Concat(namedType.AllInterfaces.SelectMany(i => i.GetMembers()))
            .Any(m => m.IsStatic && m.IsAbstract);
    }

    /// <summary>
    /// Collects a static abstract interface member as a full MockMemberModel with IsStaticAbstract=true.
    /// Uses the existing CreateMethodModel/CreatePropertyModel to generate models with MemberIds,
    /// enabling full setup/verify support through the mock engine.
    /// </summary>
    private static void CollectStaticAbstractMember(
        ISymbol member,
        string interfaceFqn,
        DiscoveryState state,
        Compilation compilation)
    {
        var methods = state.Methods;
        var properties = state.Properties;
        var events = state.Events;
        var seenMethods = state.SeenMethods;
        var seenProperties = state.SeenProperties;
        ref int memberIdCounter = ref state.MemberIdCounter;

        switch (member)
        {
            case IMethodSymbol method when method.MethodKind == MethodKind.Ordinary:
            {
                var fullKey = GetFullMethodKey(method);
                if (!state.SeenExplicitImpls.Add($"static|{interfaceFqn}|{fullKey}")) break;

                var hasSurface = seenMethods.TryAdd(GetMethodKey(method), (methods.Count, method));
                // Only the first slot has a setup, so type parameter names must not keep the others from it.
                var signature = GetSignatureKey(method, positionalReturnType: true) + GetConstraintKey(method);
                var isShared = state.StaticMethodIds.TryGetValue(signature, out var sharedMemberId);
                var model = CreateMethodModel(method, ref memberIdCounter, interfaceFqn, compilation: compilation, outerTypeParameterNames: state.OuterTypeParameterNames) with
                {
                    IsStaticAbstract = true,
                    IsSharedSlotAlias = !hasSurface
                };
                if (isShared)
                {
                    model = model with { MemberId = sharedMemberId };
                    memberIdCounter--;
                }
                else
                {
                    state.StaticMethodIds.Add(signature, model.MemberId);
                }
                methods.Add(model);
                break;
            }

            case IPropertySymbol property when !property.IsIndexer:
            {
                var key = $"P:{property.Name}";
                if (!state.SeenExplicitImpls.Add($"static|{interfaceFqn}|{key}")) break;

                var hasSurface = seenProperties.TryAdd(key, properties.Count);
                var unusedIds = 0;
                var model = CreatePropertyModel(property, ref unusedIds, interfaceFqn, compilation: compilation) with
                {
                    IsStaticAbstract = true
                };
                properties.Add(ShareIds(model, state) with { IsSharedSlotAlias = !hasSurface });
                break;
            }

            case IEventSymbol evt:
            {
                var key = $"E:{evt.Name}";
                if (!state.SeenExplicitImpls.Add($"static|{interfaceFqn}|{key}")) break;

                var model = CreateEventModel(evt, interfaceFqn, compilation: compilation) with
                {
                    IsStaticAbstract = true
                };
                events.Add(model);
                break;
            }
        }
    }
}
