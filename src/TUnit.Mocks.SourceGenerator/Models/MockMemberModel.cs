using System;
using System.Linq;

namespace TUnit.Mocks.SourceGenerator.Models;

/// <summary>
/// Equatable model for a method or property member to be mocked.
/// </summary>
internal sealed record MockMemberModel : IEquatable<MockMemberModel>
{
    public string Name { get; init; } = "";
    public int MemberId { get; init; }
    public string ReturnType { get; init; } = "void";
    public string UnwrappedReturnType { get; init; } = "void";
    public bool IsVoid { get; init; }
    public bool IsAsync { get; init; }
    public bool IsValueTask { get; init; }
    public bool IsProperty { get; init; }
    public bool HasGetter { get; init; }
    public bool HasSetter { get; init; }
    /// <summary>
    /// Whether the setter is an <c>init</c> accessor rather than a <c>set</c> accessor. The
    /// implementation must match the interface/base slot exactly or the build fails with
    /// CS8854/CS8855 (#6829), so every emitted accessor keys off this flag. An init-only property
    /// can only be assigned on <c>this</c>/<c>base</c>, which also rules out the wrapped-instance
    /// and wrapper-forward assignments the <c>set</c> paths emit (CS8852).
    /// </summary>
    public bool IsInitOnly { get; init; }
    /// <summary>
    /// Whether this member is an explicit interface implementation beside another member that owns
    /// the setup and verification surface. Emitted when two slots share a signature but cannot share
    /// one implementation (for example clashing <c>set</c>/<c>init</c> accessor kinds, #6829): both
    /// dispatch on one logical member, and a second copy of the surface would be a duplicate overload
    /// (CS0111). A static abstract slot that differs only by return type has its own ids, but no
    /// surface either.
    /// </summary>
    public bool IsSharedSlotAlias { get; init; }
    /// <summary>
    /// True when the setup surface addressing this method was compiled for a framework older than
    /// net9.0 and so configures no matcher for ref-struct arguments. The engine compares argument
    /// and matcher counts, so the implementation must leave those arguments out as well.
    /// </summary>
    public bool OmitsRefStructArguments { get; init; }
    /// <summary>
    /// True when this method has ref-struct parameters but the referenced TUnit.Mocks does not declare
    /// <c>RefStructArg&lt;T&gt;</c>. A net9.0 project resolves the net8.0 asset, so the consumer's
    /// <c>NET9_0_OR_GREATER</c> symbol does not tell whether the type exists (#8173).
    /// </summary>
    public bool RefStructArgUnavailable { get; init; }
    /// <summary>
    /// For methods: name, arity and parameter types, without type parameter names or nullability —
    /// what C# compares to match an implementation to an interface method.
    /// </summary>
    public string MethodKey { get; init; } = "";
    /// <summary>
    /// <see cref="MethodKey"/> plus the return type and <see cref="ConstraintKey"/>. Methods with the
    /// same key share an id.
    /// </summary>
    public string FullMethodKey { get; init; } = "";
    /// <summary>For methods: the type parameter constraints. Compared as part of <see cref="FullMethodKey"/>.</summary>
    public string ConstraintKey { get; init; } = "";
    /// <summary>
    /// For properties and indexers: what identifies slots that are one member. Properties compare the
    /// type including nullability, indexers without it.
    /// </summary>
    public string PropertyKey { get; init; } = "";
    /// <summary><see cref="PropertyKey"/> without nullability, which C# ignores to match an implementation.</summary>
    public string UnannotatedPropertyKey { get; init; } = "";
    /// <summary>For indexers: the parameter types without nullability.</summary>
    public string IndexerParamsKey { get; init; } = "";
    /// <summary>
    /// For indexers: prefix of the generated <c>Item</c> and <c>SetItem</c> setup methods, set where an
    /// additional interface's indexer would clash with one of the primary type or with its own first one.
    /// </summary>
    public string IndexerSurfacePrefix { get; init; } = "";
    public int SetterMemberId { get; init; }
    public bool IsIndexer { get; init; }
    public bool IsGenericMethod { get; init; }

    /// <summary>
    /// True for an override of <see cref="object.Equals(object)"/>, <see cref="object.GetHashCode"/> or
    /// <see cref="object.ToString"/>. These keep their base implementation when <c>PassThrough</c> is false.
    /// </summary>
    public bool IsObjectMethodOverride { get; init; }
    public EquatableArray<MockParameterModel> Parameters { get; init; } = EquatableArray<MockParameterModel>.Empty;
    public EquatableArray<MockTypeParameterModel> TypeParameters { get; init; } = EquatableArray<MockTypeParameterModel>.Empty;
    public string? ExplicitInterfaceName { get; init; }
    /// <summary>
    /// When true, the explicit interface impl can safely delegate to the public method
    /// with the same name (return types are compatible, e.g. IEnumerable.GetEnumerator → IEnumerable&lt;T&gt;.GetEnumerator).
    /// When false, the explicit impl needs its own engine dispatch (incompatible return types).
    /// Only meaningful when <see cref="ExplicitInterfaceName"/> is not null.
    /// </summary>
    public bool ExplicitInterfaceCanDelegate { get; init; }
    /// <summary>
    /// The fully qualified name of the interface that declares this member.
    /// Used by the wrapper type builder for correct explicit interface forwarding.
    /// </summary>
    public string? DeclaringInterfaceName { get; init; }

    /// <summary>
    /// Extra interface slots whose identically-signed member this single member also satisfies,
    /// but which the generated wrapper type must implement with its own explicit interface forward.
    /// Populated when a base-interface member is hidden by a <c>new</c> member, or when identical
    /// members are inherited from multiple interfaces: the shared impl implements every slot
    /// implicitly, but the wrapper forwards explicitly, and an explicit impl satisfies only the one
    /// slot it names — so each shadowed base slot needs its own forward or the build fails with
    /// CS0535 (#6252). Each slot carries its own accessor presence so the forward emits only the
    /// accessors that interface declares (asymmetric <c>new</c> hiding — CS0550, #6263). Empty in the
    /// common case. <see cref="Builders.MockImplBuilder"/> uses only the slots whose type parameter
    /// annotations differ from this member's: each of those gets its own implementation.
    /// </summary>
    public EquatableArray<MockExplicitInterfaceSlot> AdditionalExplicitSlots { get; init; } = EquatableArray<MockExplicitInterfaceSlot>.Empty;

    /// <summary>
    /// <c>[UnconditionalSuppressMessage]</c> for an explicit implementation that delegates to a method
    /// whose type parameter annotations demand more than its own (IL2091), or empty.
    /// </summary>
    public string TrimWarningSuppression { get; init; } = "";

    /// <summary>
    /// The accessors declared by this member's <em>own</em> primary slot
    /// (<see cref="DeclaringInterfaceName"/>), before <c>MergePropertyAccessors</c> widened
    /// <see cref="HasGetter"/>/<see cref="HasSetter"/> to the union across all shadowed slots.
    /// The wrapper's primary explicit forward emits from these so it doesn't add an accessor the
    /// declaring interface lacks (CS0550, #6263). Equal to <see cref="HasGetter"/>/<see cref="HasSetter"/>
    /// in the common (non-shadowing) case, keeping generated output byte-identical. Unused for methods.
    /// </summary>
    public bool OwnHasGetter { get; init; }
    public bool OwnHasSetter { get; init; }
    public string NullableAnnotation { get; init; } = "None";
    public string SmartDefault { get; init; } = "default!";
    public string UnwrappedSmartDefault { get; init; } = "default!";
    public bool IsAbstractMember { get; init; }
    public bool IsVirtualMember { get; init; }
    public string OverrideAccessModifier { get; init; } = "public";
    public string GetterAccessModifier { get; init; } = "";
    public string SetterAccessModifier { get; init; } = "";
    public bool IsRefStructReturn { get; init; }
    public bool IsStaticAbstract { get; init; }
    public string? AutoMockFactoryMethod { get; init; }

    /// <summary>
    /// Type parameters of the mocked type that <see cref="AutoMockFactoryMethod"/> passes to a
    /// returned interface that takes them by value. That interface's generated factory drops
    /// <c>allows ref struct</c>, so the factory is removed when the mocked type keeps it (#8170).
    /// </summary>
    public EquatableArray<string> AutoMockByValueTypeParameters { get; init; } = EquatableArray<string>.Empty;

    /// <summary>
    /// Whether non-derived generated code in the consumer assembly can name every type in this
    /// member's signature. Inaccessible members still need an override when abstract, but cannot
    /// have setup or verification extensions generated for them.
    /// </summary>
    public bool IsSignatureAccessibleFromAssembly { get; init; } = true;

    /// <summary>
    /// Which type in a multi-type mock owns this member: 0 = the primary type,
    /// n = 1-based index into <see cref="MockTypeModel.AdditionalInterfaceNames"/>.
    /// Always 0 for single-type mocks. Members shared between the primary and an
    /// additional interface keep the first occurrence (0) — dedup is first-wins.
    /// </summary>
    public int OwnerTypeIndex { get; init; }

    /// <summary>
    /// True when the (unwrapped) return type is an interface that has static abstract members
    /// without a most specific implementation. Such types cannot be used as generic type arguments
    /// (CS8920), so the generator must fall back to the void wrapper path.
    /// </summary>
    public bool IsReturnTypeStaticAbstractInterface { get; init; }

    /// <summary>
    /// True when this method's <c>out</c> parameters must be kept in the generated extension
    /// method signature to avoid CS0111 collisions with a sibling overload that shares the same
    /// matchable-parameter signature (e.g. <c>BlobClient.GenerateSasUri(perms, expires)</c> vs
    /// <c>GenerateSasUri(perms, expires, out string stringToSign)</c>). When true, callers must
    /// pass <c>out _</c> at the call site for the disambiguated overload.
    /// Computed transiently inside <see cref="Builders.MockMembersBuilder.Build"/> by examining
    /// the full method set; never set on models flowing through the incremental pipeline.
    /// Excluded from <see cref="Equals(MockMemberModel?)"/> / <see cref="GetHashCode"/> because
    /// it is a derived per-build flag, not part of model identity.
    /// </summary>
    public bool KeepOutParamsInExtensionSignature { get; init; }

    /// <summary>
    /// For methods returning ReadOnlySpan&lt;T&gt; or Span&lt;T&gt;, the fully qualified element type.
    /// Null for non-span return types. Used to support configurable span return values via array conversion.
    /// </summary>
    public string? SpanReturnElementType { get; init; }

    /// <summary>
    /// The C# attribute syntax to copy onto generated overrides/forwards when the source member
    /// carries <see cref="System.ObsoleteAttribute"/>. Empty string when the member is not obsolete.
    /// Example: <c>[global::System.Obsolete("Use V2", false)]</c>. Carrying the attribute through
    /// silences CS0612/CS0618 warnings inside the generated body and resolves CS0672 on overrides.
    /// </summary>
    public string ObsoleteAttribute { get; init; } = "";

    /// <summary>Per-accessor [Obsolete] attribute, only set when the property symbol itself
    /// is not obsolete but the getter is. Lets the generator preserve asymmetric cases like
    /// <c>{ [Obsolete] get; set; }</c> without forcing the whole property to be marked.</summary>
    public string GetterObsoleteAttribute { get; init; } = "";

    /// <summary>Per-accessor [Obsolete] attribute, set when only the setter is obsolete.</summary>
    public string SetterObsoleteAttribute { get; init; } = "";

    /// <summary>
    /// Returns true if the method has any non-out ref struct parameters.
    /// Computed from <see cref="Parameters"/> — does not participate in equality.
    /// </summary>
    public bool HasRefStructParams => Parameters.Any(p => p.IsRefStruct && p.Direction != ParameterDirection.Out);

    /// <summary>
    /// Whether the setup surface gets <c>RefStructArg&lt;T&gt;</c> overloads for this method on net9.0+.
    /// Derived — not part of equality.
    /// </summary>
    public bool HasRefStructArgOverloads => !RefStructArgUnavailable && HasRefStructParams;

    /// <summary>
    /// True when this property can appear as an extension property on the generated
    /// <c>Mock&lt;T&gt;</c> setup surface (ref-struct and static-abstract-interface returns can't
    /// flow through <c>PropertyMockCall&lt;T&gt;</c>; indexers get Item/SetItem methods instead).
    /// Shared between the members builder and the secondary-surface rename logic so the two
    /// definitions of "exposed property" can't drift. Derived — not part of equality.
    /// </summary>
    public bool IsConfigurableSurfaceProperty
        => !IsIndexer && !IsRefStructReturn && !IsReturnTypeStaticAbstractInterface && (HasGetter || HasSetter);

    /// <summary>
    /// This property or indexer as its setup surface shows it: with every accessor that one of its
    /// aliases in <paramref name="members"/> (see <see cref="IsSharedSlotAlias"/>) implements.
    /// </summary>
    public MockMemberModel WithAccessorsOfAliases(EquatableArray<MockMemberModel> members)
    {
        var surface = this;
        foreach (var alias in members)
        {
            if (!alias.IsSharedSlotAlias || alias.MemberId != MemberId) continue;

            if (alias.HasGetter) surface = surface with { HasGetter = true };
            if (alias.HasSetter) surface = surface with { HasSetter = true, SetterMemberId = alias.SetterMemberId };
        }
        return surface;
    }

    public bool Equals(MockMemberModel? other)
    {
        if (other is null) return false;
        return Name == other.Name
            && MemberId == other.MemberId
            && ReturnType == other.ReturnType
            && UnwrappedReturnType == other.UnwrappedReturnType
            && IsVoid == other.IsVoid
            && IsAsync == other.IsAsync
            && IsValueTask == other.IsValueTask
            && IsProperty == other.IsProperty
            && HasGetter == other.HasGetter
            && HasSetter == other.HasSetter
            && IsInitOnly == other.IsInitOnly
            && IsSharedSlotAlias == other.IsSharedSlotAlias
            && OmitsRefStructArguments == other.OmitsRefStructArguments
            && RefStructArgUnavailable == other.RefStructArgUnavailable
            && MethodKey == other.MethodKey
            && FullMethodKey == other.FullMethodKey
            && PropertyKey == other.PropertyKey
            && UnannotatedPropertyKey == other.UnannotatedPropertyKey
            && IndexerParamsKey == other.IndexerParamsKey
            && IndexerSurfacePrefix == other.IndexerSurfacePrefix
            && SetterMemberId == other.SetterMemberId
            && IsIndexer == other.IsIndexer
            && IsGenericMethod == other.IsGenericMethod
            && IsObjectMethodOverride == other.IsObjectMethodOverride
            && Parameters.Equals(other.Parameters)
            && TypeParameters.Equals(other.TypeParameters)
            && ExplicitInterfaceName == other.ExplicitInterfaceName
            && ExplicitInterfaceCanDelegate == other.ExplicitInterfaceCanDelegate
            && DeclaringInterfaceName == other.DeclaringInterfaceName
            && AdditionalExplicitSlots.Equals(other.AdditionalExplicitSlots)
            && TrimWarningSuppression == other.TrimWarningSuppression
            && OwnHasGetter == other.OwnHasGetter
            && OwnHasSetter == other.OwnHasSetter
            && NullableAnnotation == other.NullableAnnotation
            && SmartDefault == other.SmartDefault
            && UnwrappedSmartDefault == other.UnwrappedSmartDefault
            && IsAbstractMember == other.IsAbstractMember
            && IsVirtualMember == other.IsVirtualMember
            && OverrideAccessModifier == other.OverrideAccessModifier
            && GetterAccessModifier == other.GetterAccessModifier
            && SetterAccessModifier == other.SetterAccessModifier
            && IsRefStructReturn == other.IsRefStructReturn
            && IsStaticAbstract == other.IsStaticAbstract
            && AutoMockFactoryMethod == other.AutoMockFactoryMethod
            && AutoMockByValueTypeParameters.Equals(other.AutoMockByValueTypeParameters)
            && IsSignatureAccessibleFromAssembly == other.IsSignatureAccessibleFromAssembly
            && OwnerTypeIndex == other.OwnerTypeIndex
            && IsReturnTypeStaticAbstractInterface == other.IsReturnTypeStaticAbstractInterface
            && SpanReturnElementType == other.SpanReturnElementType
            && ObsoleteAttribute == other.ObsoleteAttribute
            && GetterObsoleteAttribute == other.GetterObsoleteAttribute
            && SetterObsoleteAttribute == other.SetterObsoleteAttribute;
    }

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + Name.GetHashCode();
            hash = hash * 31 + MemberId;
            hash = hash * 31 + ReturnType.GetHashCode();
            hash = hash * 31 + Parameters.GetHashCode();
            hash = hash * 31 + IsStaticAbstract.GetHashCode();
            hash = hash * 31 + IsObjectMethodOverride.GetHashCode();
            hash = hash * 31 + OverrideAccessModifier.GetHashCode();
            hash = hash * 31 + GetterAccessModifier.GetHashCode();
            hash = hash * 31 + SetterAccessModifier.GetHashCode();
            hash = hash * 31 + (AutoMockFactoryMethod?.GetHashCode() ?? 0);
            hash = hash * 31 + AutoMockByValueTypeParameters.GetHashCode();
            hash = hash * 31 + IsSignatureAccessibleFromAssembly.GetHashCode();
            hash = hash * 31 + OwnerTypeIndex;
            hash = hash * 31 + OmitsRefStructArguments.GetHashCode();
            hash = hash * 31 + RefStructArgUnavailable.GetHashCode();
            hash = hash * 31 + IsReturnTypeStaticAbstractInterface.GetHashCode();
            hash = hash * 31 + (ExplicitInterfaceName?.GetHashCode() ?? 0);
            hash = hash * 31 + ExplicitInterfaceCanDelegate.GetHashCode();
            hash = hash * 31 + (DeclaringInterfaceName?.GetHashCode() ?? 0);
            hash = hash * 31 + AdditionalExplicitSlots.GetHashCode();
            hash = hash * 31 + TrimWarningSuppression.GetHashCode();
            hash = hash * 31 + OwnHasGetter.GetHashCode();
            hash = hash * 31 + OwnHasSetter.GetHashCode();
            hash = hash * 31 + ObsoleteAttribute.GetHashCode();
            hash = hash * 31 + GetterObsoleteAttribute.GetHashCode();
            hash = hash * 31 + SetterObsoleteAttribute.GetHashCode();
            return hash;
        }
    }
}
