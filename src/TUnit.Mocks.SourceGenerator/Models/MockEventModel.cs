using System;
using System.Linq;

namespace TUnit.Mocks.SourceGenerator.Models;

internal sealed record MockEventModel : IEquatable<MockEventModel>
{
    public bool HasRefStructParams => RaiseParameterList.Any(p => p.IsRefStruct);

    public bool RequiresTypedRaise => HasRefStructParams
        || RaiseParameterList.Any(p => p.Direction != ParameterDirection.In);

    public string Name { get; init; } = "";
    /// <summary>
    /// The fully qualified event handler type, with nullable annotations
    /// preserved from the declaring interface. Used when emitting explicit
    /// interface event implementations so that nullability matches the
    /// interface declaration (otherwise CS8615 is emitted, see issue #5424).
    /// For the always-nullable backing delegate field, use
    /// <see cref="EventHandlerTypeNonNullable"/> and append <c>?</c>.
    /// </summary>
    public string EventHandlerType { get; init; } = "";

    /// <summary>The handler type with any trailing nullable annotation removed.</summary>
    public string EventHandlerTypeNonNullable => EventHandlerType.TrimEnd('?');

    /// <summary>
    /// The handler type without nullable reference annotations anywhere in the type
    /// (preserving <c>Nullable&lt;T&gt;</c> value types), used to match compatible CLR event slots.
    /// </summary>
    public string EventHandlerIdentity { get; init; } = "";

    /// <summary>
    /// When non-null, this explicit event reuses another event's backing field (e.g. two compatible
    /// explicit events on a multi-type mock whose name collides with a primary method) and emits no
    /// separate backing field, raise helper, or dispatch case (#8273).
    /// </summary>
    public string? SharedBackingFieldName { get; init; }

    public bool IsSharedEventAlias => SharedBackingFieldName is not null;

    /// <summary>
    /// The argument expression for invoking the backing delegate.
    /// E.g., "this, args" for EventHandler&lt;string&gt;, or "arg1, arg2" for Action&lt;string, int&gt;.
    /// </summary>
    public string InvokeArgs { get; init; } = "";

    /// <summary>
    /// The event args type for MockRaiseBuilder extension method parameter.
    /// </summary>
    public string EventArgsType { get; init; } = "";

    public string? ExplicitInterfaceName { get; init; }
    /// <summary>
    /// The fully qualified name of the interface that declares this event.
    /// Used by the wrapper type builder for correct explicit interface forwarding.
    /// </summary>
    public string? DeclaringInterfaceName { get; init; }

    /// <summary>
    /// Extra interface FQNs whose identically-named event slot this event also satisfies but
    /// which the generated wrapper must forward explicitly. Populated when a base-interface
    /// event is hidden by a <c>new</c> event (or inherited from multiple interfaces). See
    /// <see cref="MockMemberModel.AdditionalExplicitSlots"/> (#6252). Events have no asymmetric
    /// accessors, so this stays a plain name list (unlike the property/method slot model).
    /// </summary>
    public EquatableArray<string> AdditionalExplicitInterfaceNames { get; init; } = EquatableArray<string>.Empty;
    public string OverrideAccessModifier { get; init; } = "public";
    public bool IsStaticAbstract { get; init; }

    /// <summary>
    /// Whether non-derived generated code in the consumer assembly can name the event handler
    /// type. Inaccessible events remain implemented but get no typed raise surface.
    /// </summary>
    public bool IsSignatureAccessibleFromAssembly { get; init; } = true;

    /// <summary>
    /// Which type in a multi-type mock owns this event: 0 = the primary type,
    /// n = 1-based index into <see cref="MockTypeModel.AdditionalInterfaceNames"/>.
    /// </summary>
    public int OwnerTypeIndex { get; init; }

    /// <summary>
    /// Additional 1-based <see cref="MockTypeModel.AdditionalInterfaceNames"/> indices that
    /// declare the same event on a multi-type mock, so the combo implementation satisfies each
    /// secondary surface's typed raiser contract (#8273).
    /// </summary>
    public EquatableArray<int> AdditionalOwnerTypeIndices { get; init; } = EquatableArray<int>.Empty;

    /// <summary>
    /// Structured representation of raise parameters. Use this instead of parsing RaiseParameters
    /// by comma — which breaks for generic types like Func&lt;int, string&gt;.
    /// </summary>
    public EquatableArray<MockParameterModel> RaiseParameterList { get; init; } = EquatableArray<MockParameterModel>.Empty;

    /// <summary>
    /// Whether every raise-parameter type can legally appear in a <c>public</c> member declaration.
    /// False when a parameter's type (or a type argument of it) is internal — a public raiser
    /// interface would then fail with CS0051, so the contract must stay internal.
    /// </summary>
    public bool RaiseParametersPubliclyNameable { get; init; } = true;

    /// <summary>The C# attribute syntax to copy onto generated event forwards when the
    /// source event carries <see cref="System.ObsoleteAttribute"/>. Empty when not obsolete.</summary>
    public string ObsoleteAttribute { get; init; } = "";

    /// <summary>
    /// Optional override for the generated <c>Raise{Name}</c> extension method name when a secondary
    /// surface's raise helper would collide with another secondary surface's event or method (#8273).
    /// </summary>
    public string? RaiseMethodNameOverride { get; init; }

    public bool Equals(MockEventModel? other)
    {
        if (other is null) return false;
        return Name == other.Name
            && EventHandlerType == other.EventHandlerType
            && EventHandlerIdentity == other.EventHandlerIdentity
            && SharedBackingFieldName == other.SharedBackingFieldName
            && InvokeArgs == other.InvokeArgs
            && EventArgsType == other.EventArgsType
            && ExplicitInterfaceName == other.ExplicitInterfaceName
            && DeclaringInterfaceName == other.DeclaringInterfaceName
            && AdditionalExplicitInterfaceNames.Equals(other.AdditionalExplicitInterfaceNames)
            && OverrideAccessModifier == other.OverrideAccessModifier
            && IsStaticAbstract == other.IsStaticAbstract
            && IsSignatureAccessibleFromAssembly == other.IsSignatureAccessibleFromAssembly
            && RaiseParametersPubliclyNameable == other.RaiseParametersPubliclyNameable
            && OwnerTypeIndex == other.OwnerTypeIndex
            && AdditionalOwnerTypeIndices.Equals(other.AdditionalOwnerTypeIndices)
            && RaiseParameterList == other.RaiseParameterList
            && ObsoleteAttribute == other.ObsoleteAttribute
            && RaiseMethodNameOverride == other.RaiseMethodNameOverride;
    }

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + Name.GetHashCode();
            hash = hash * 31 + EventHandlerType.GetHashCode();
            hash = hash * 31 + EventHandlerIdentity.GetHashCode();
            hash = hash * 31 + (SharedBackingFieldName?.GetHashCode() ?? 0);
            hash = hash * 31 + RaiseParameterList.GetHashCode();
            hash = hash * 31 + (ExplicitInterfaceName?.GetHashCode() ?? 0);
            hash = hash * 31 + (DeclaringInterfaceName?.GetHashCode() ?? 0);
            hash = hash * 31 + AdditionalExplicitInterfaceNames.GetHashCode();
            hash = hash * 31 + OverrideAccessModifier.GetHashCode();
            hash = hash * 31 + IsSignatureAccessibleFromAssembly.GetHashCode();
            hash = hash * 31 + RaiseParametersPubliclyNameable.GetHashCode();
            hash = hash * 31 + ObsoleteAttribute.GetHashCode();
            hash = hash * 31 + (RaiseMethodNameOverride?.GetHashCode() ?? 0);
            hash = hash * 31 + OwnerTypeIndex;
            hash = hash * 31 + AdditionalOwnerTypeIndices.GetHashCode();
            return hash;
        }
    }
}
