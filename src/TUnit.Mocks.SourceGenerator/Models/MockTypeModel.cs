using System;

namespace TUnit.Mocks.SourceGenerator.Models;

/// <summary>
/// Fully equatable value model for a mocked type. Extracted from ISymbol in the transform phase.
/// NEVER store ISymbol in pipeline - this record must be fully equatable for incremental caching.
/// </summary>
internal sealed record MockTypeModel : IEquatable<MockTypeModel>
{
    public string FullyQualifiedName { get; init; } = "";
    public string OpenGenericTypeOfExpression { get; init; } = "";
    public string Name { get; init; } = "";
    public string Namespace { get; init; } = "";
    public bool IsInterface { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsPartialMock { get; init; }
    public bool IsDelegateType { get; init; }
    public bool IsWrapMock { get; init; }
    public EquatableArray<MockTypeParameterModel> TypeParameters { get; init; } = EquatableArray<MockTypeParameterModel>.Empty;
    public EquatableArray<MockMemberModel> Methods { get; init; } = EquatableArray<MockMemberModel>.Empty;
    public EquatableArray<MockMemberModel> Properties { get; init; } = EquatableArray<MockMemberModel>.Empty;
    public EquatableArray<MockEventModel> Events { get; init; } = EquatableArray<MockEventModel>.Empty;
    public EquatableArray<string> AllInterfaces { get; init; } = EquatableArray<string>.Empty;
    public EquatableArray<string> AdditionalInterfaceNames { get; init; } = EquatableArray<string>.Empty;
    public EquatableArray<MockConstructorModel> Constructors { get; init; } = EquatableArray<MockConstructorModel>.Empty;
    public bool HasStaticAbstractMembers { get; init; }

    /// <summary>
    /// <c>T.Mock(...)</c> overloads that an existing <c>TUnit.Mocks.*_MockStaticExtension</c> the
    /// compilation can access already declares for this type, typically one generated in a
    /// referenced assembly. The generated extension leaves these out: a second member with the
    /// same signature makes every call to it ambiguous (CS0121). Keys come from
    /// <see cref="Builders.MockStaticExtensionBuilder.GetOverloadKey"/>.
    /// </summary>
    public EquatableArray<string> ExistingStaticExtensionOverloads { get; init; } = EquatableArray<string>.Empty;

    /// <summary>
    /// True when the <c>{safeName}_MockMemberExtensions</c> class this model would emit is already
    /// declared in <c>TUnit.Mocks.Generated</c> by a surface this compilation may reuse — decided
    /// by <see cref="Discovery.MockSurfaceReuse"/> from a surface fingerprint (member ids and
    /// mocked-type identity), not merely a matching class name. The generator then leaves the
    /// setup/verify extensions, their call wrappers, the events surface, the local raiser
    /// interfaces and the local out/ref setter delegates out: a second copy makes every call
    /// ambiguous (CS0121), while the referenced surface is receiver-based
    /// (<c>MockRegistry.GetEngine</c>) and drives mocks created by either assembly. The
    /// implementation then binds the referenced surface's public raiser interfaces and setter
    /// delegates by name, and this model's member ids are remapped onto the referenced surface's
    /// when the two layouts differ. See issue #7974.
    /// </summary>
    public bool MemberSurfaceDeclaredElsewhere { get; init; }

    /// <summary>
    /// True together with <see cref="MemberSurfaceDeclaredElsewhere"/> when the referenced surface's
    /// assembly targeted a framework older than net9.0, so its compiled class lacks the
    /// <c>#if NET9_0_OR_GREATER</c> control polyfills (<c>mock.Reset()</c>, <c>mock.Invocations</c>,
    /// …) even though its source contained them.
    /// The consumer then emits those itself in a dedicated class; emitting them unconditionally would instead make every polyfill call
    /// ambiguous with the referenced surface's own copies.
    /// </summary>
    public bool MemberSurfacePolyfillsMissing { get; init; }

    /// <summary>
    /// True together with <see cref="MemberSurfaceDeclaredElsewhere"/> when the referenced surface has
    /// no <c>RefStructArg&lt;T&gt;</c> setup overloads and no matcher slots for ref-struct arguments.
    /// Separate from <see cref="MemberSurfacePolyfillsMissing"/> because a net9.0 assembly built
    /// against the net8.0 TUnit.Mocks asset has the control polyfills but not these overloads (#8173).
    /// </summary>
    public bool MemberSurfaceRefStructOverloadsMissing { get; init; }

    /// <summary>
    /// True for the per-(primary, additional-interface) PAIR model that generates the setup/verify
    /// extension surface for one additional interface of a multi-type mock. Pair models carry the
    /// PRIMARY type's identity (<see cref="FullyQualifiedName"/> = T1, so extensions target
    /// <c>Mock&lt;T1&gt;</c>) but the ADDITIONAL interface's standalone members
    /// (<see cref="AdditionalInterfaceNames"/> holds that single interface), whose member IDs are
    /// local ordinals translated to the owning impl's union IDs at runtime via the map the factory
    /// registers on the engine. Equal pair models from different combos (Mock.Of&lt;T1,T2&gt; and
    /// Mock.Of&lt;T1,T2,T3&gt;) dedupe in the pipeline, so each pair surface is emitted exactly once.
    /// </summary>
    public bool IsSecondaryMemberSurface { get; init; }

    /// <summary>
    /// Whether this model emits the type's setup/verification surface (<c>_MockMembers.g.cs</c> and
    /// <c>_MockEvents.g.cs</c>). That surface describes the mocked type, not the way it is
    /// constructed, and its extension class is not <c>file</c>-scoped — so when one type is mocked
    /// in more than one mode (<c>Mock.Of&lt;T&gt;</c> and <c>Mock.Wrap</c> of the same T), exactly
    /// one of the models owns it and the others emit only their own impl and factory (#6834).
    /// Assigned by <see cref="Discovery.SharedMemberSurfaceResolver"/>; true for every model that
    /// has no competing sibling.
    /// </summary>
    public bool EmitsSharedMemberSurface { get; init; } = true;

    /// <summary>
    /// On multi-type models only: one entry per <see cref="AdditionalInterfaceNames"/> element,
    /// mapping that interface's standalone member IDs (the pair surface's local ordinals,
    /// indexed positionally) to this combo's union member IDs (-1 = unmapped). Emitted into the
    /// factory as <c>engine.RegisterSecondaryInterface(typeof(Tn), map)</c>.
    /// </summary>
    public EquatableArray<EquatableArray<int>> SecondaryMemberIdMaps { get; init; } = EquatableArray<EquatableArray<int>>.Empty;

    /// <summary>
    /// True if the mocked type's effective accessibility is public (the type itself and all
    /// containing types are public). When false, generated wrapper/extension types must be
    /// declared <c>internal</c> to avoid CS9338/CS0051 inconsistent accessibility errors.
    /// </summary>
    public bool IsPublic { get; init; } = true;

    /// <summary>
    /// True when generation must fall back to <c>TUnit.Mocks.Generated[.{Namespace}]</c>
    /// because the original namespace already declares a type whose name would collide
    /// with one of the generator's emitted public type names.
    /// </summary>
    public bool UseFallbackNamespace { get; init; }

    /// <summary>The C# visibility keyword to emit on generated wrapper/extension types.</summary>
    public string Visibility => IsPublic ? "public" : "internal";

    /// <summary>
    /// Set by <see cref="Discovery.GeneratedNameCollisionDetector"/> when another mocked type in
    /// the same compilation sanitizes to the same generated name (see issue #6505). Generation is
    /// skipped and TM008 is reported, because emitting both would give Roslyn duplicate hint names
    /// — which silently discards every mock in the compilation. Holds the other type's fully
    /// qualified name (comma separated when more than one collides).
    /// </summary>
    public string? CollidesWith { get; init; }

    /// <summary>
    /// True for a class target that exposes no constructor the generated impl could chain to.
    /// The impl derives from the target, so with every constructor private (or cross-assembly
    /// internal) it cannot be subclassed at all — emitting the impl would produce a bare CS1729
    /// on generated code. Generation is skipped and TM006 is reported at the call site instead.
    /// <see cref="Constructors"/> is populated with exactly the accessible constructors, and only
    /// for class targets, so an empty array on a class model means "none accessible".
    /// See issue #6493.
    /// </summary>
    public bool LacksAccessibleConstructor
        => IsPartialMock && !IsInterface && !IsDelegateType && Constructors.Length == 0;

    /// <summary>
    /// True for an unbound generic class such as <c>typeof(Base&lt;&gt;)</c> in
    /// <c>[assembly: GenerateMock]</c>. It has no accessible constructor and cannot be named in
    /// generated code, so TM006 is reported and nothing is emitted. See issue #8172.
    /// </summary>
    public bool IsUnboundGenericType { get; init; }

    public bool Equals(MockTypeModel? other)
    {
        if (other is null) return false;
        // Discovery memoizes models per compilation, so duplicates reaching dedup are usually the
        // very same instance.
        if (ReferenceEquals(this, other)) return true;
        return FullyQualifiedName == other.FullyQualifiedName
            && OpenGenericTypeOfExpression == other.OpenGenericTypeOfExpression
            && Name == other.Name
            && Namespace == other.Namespace
            && IsInterface == other.IsInterface
            && IsAbstract == other.IsAbstract
            && IsPartialMock == other.IsPartialMock
            && IsDelegateType == other.IsDelegateType
            && IsWrapMock == other.IsWrapMock
            && IsUnboundGenericType == other.IsUnboundGenericType
            && IsPublic == other.IsPublic
            && UseFallbackNamespace == other.UseFallbackNamespace
            && TypeParameters.Equals(other.TypeParameters)
            && Methods.Equals(other.Methods)
            && Properties.Equals(other.Properties)
            && Events.Equals(other.Events)
            && AllInterfaces.Equals(other.AllInterfaces)
            && AdditionalInterfaceNames.Equals(other.AdditionalInterfaceNames)
            && Constructors.Equals(other.Constructors)
            && HasStaticAbstractMembers == other.HasStaticAbstractMembers
            && ExistingStaticExtensionOverloads.Equals(other.ExistingStaticExtensionOverloads)
            && IsSecondaryMemberSurface == other.IsSecondaryMemberSurface
            && MemberSurfaceDeclaredElsewhere == other.MemberSurfaceDeclaredElsewhere
            && MemberSurfacePolyfillsMissing == other.MemberSurfacePolyfillsMissing
            && MemberSurfaceRefStructOverloadsMissing == other.MemberSurfaceRefStructOverloadsMissing
            && EmitsSharedMemberSurface == other.EmitsSharedMemberSurface
            && CollidesWith == other.CollidesWith
            && SecondaryMemberIdMaps.Equals(other.SecondaryMemberIdMaps);
    }

    /// <summary>
    /// Shallow hash over the identity and shape of the model. The deep member arrays are left to
    /// <see cref="Equals(MockTypeModel?)"/>: hashing them walked every member, parameter and
    /// nested array of every model on each dedup pass, while the identity fields alone already
    /// separate distinct models. Everything hashed here is also compared by Equals, so equal
    /// models still hash equally.
    /// </summary>
    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + FullyQualifiedName.GetHashCode();
            hash = hash * 31 + OpenGenericTypeOfExpression.GetHashCode();
            hash = hash * 31 + IsPartialMock.GetHashCode();
            hash = hash * 31 + IsDelegateType.GetHashCode();
            hash = hash * 31 + IsWrapMock.GetHashCode();
            hash = hash * 31 + IsPublic.GetHashCode();
            hash = hash * 31 + UseFallbackNamespace.GetHashCode();
            hash = hash * 31 + TypeParameters.Length;
            hash = hash * 31 + Methods.Length;
            hash = hash * 31 + Properties.Length;
            hash = hash * 31 + Events.Length;
            hash = hash * 31 + AdditionalInterfaceNames.GetHashCode();
            hash = hash * 31 + HasStaticAbstractMembers.GetHashCode();
            hash = hash * 31 + IsSecondaryMemberSurface.GetHashCode();
            hash = hash * 31 + MemberSurfaceDeclaredElsewhere.GetHashCode();
            hash = hash * 31 + MemberSurfacePolyfillsMissing.GetHashCode();
            hash = hash * 31 + MemberSurfaceRefStructOverloadsMissing.GetHashCode();
            hash = hash * 31 + (CollidesWith?.GetHashCode() ?? 0);
            hash = hash * 31 + SecondaryMemberIdMaps.Length;
            return hash;
        }
    }
}

/// <summary>
/// Equatable model for a constructor of a mocked class.
/// </summary>
internal sealed record MockConstructorModel : IEquatable<MockConstructorModel>
{
    public EquatableArray<MockParameterModel> Parameters { get; init; } = EquatableArray<MockParameterModel>.Empty;

    /// <summary>
    /// Whether generated constructor convenience overloads may remain public without exposing a
    /// less-accessible parameter type.
    /// </summary>
    public bool HasPubliclyAccessibleParameterTypes { get; init; }

    public bool Equals(MockConstructorModel? other)
    {
        if (other is null)
        {
            return false;
        }

        return Parameters.Equals(other.Parameters)
            && HasPubliclyAccessibleParameterTypes == other.HasPubliclyAccessibleParameterTypes;
    }

    public override int GetHashCode()
    {
        unchecked
        {
            return (Parameters.GetHashCode() * 397) ^ HasPubliclyAccessibleParameterTypes.GetHashCode();
        }
    }
}
