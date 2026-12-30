using System;

namespace TUnit.Mocks.SourceGenerator.Models;

/// <summary>
/// A distinct interface slot that a single shared member also satisfies, but which the generated
/// wrapper type must implement with its own explicit interface forward (#6252). Carries the slot's
/// own accessor presence so the forward emits only the accessors that <i>this</i> interface declares:
/// when a base property is hidden by a <c>new</c> member with a different accessor set (e.g. base
/// <c>{ get; }</c>, derived <c>new { get; set; }</c>), the shared model holds the <em>merged</em>
/// accessors for the implicit impl, but each explicit forward must match its own slot exactly or the
/// build fails with CS0550 (#6263). For methods these flags are unused.
/// </summary>
internal sealed record MockExplicitInterfaceSlot : IEquatable<MockExplicitInterfaceSlot>
{
    public string InterfaceName { get; init; } = "";
    public bool HasGetter { get; init; }
    public bool HasSetter { get; init; }
    /// <summary>Whether this slot's setter is an <c>init</c> accessor (#6829).</summary>
    public bool IsInitOnly { get; init; }
    /// <summary>
    /// For methods, the <see cref="MockTypeParameterModel.DynamicallyAccessedMembersAttribute"/> of each
    /// type parameter as <i>this</i> slot declares it: the trimmer wants every implementation to repeat
    /// exactly the annotations of the slot it implements (IL2095).
    /// </summary>
    public EquatableArray<string> TypeParameterAttributes { get; init; } = EquatableArray<string>.Empty;

    public bool Equals(MockExplicitInterfaceSlot? other)
    {
        if (other is null) return false;
        return InterfaceName == other.InterfaceName
            && HasGetter == other.HasGetter
            && HasSetter == other.HasSetter
            && IsInitOnly == other.IsInitOnly
            && TypeParameterAttributes.Equals(other.TypeParameterAttributes);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + InterfaceName.GetHashCode();
            hash = hash * 31 + HasGetter.GetHashCode();
            hash = hash * 31 + HasSetter.GetHashCode();
            hash = hash * 31 + IsInitOnly.GetHashCode();
            hash = hash * 31 + TypeParameterAttributes.GetHashCode();
            return hash;
        }
    }
}
