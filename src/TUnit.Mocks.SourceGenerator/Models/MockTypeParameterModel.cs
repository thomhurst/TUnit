using System;

namespace TUnit.Mocks.SourceGenerator.Models;

internal sealed record MockTypeParameterModel : IEquatable<MockTypeParameterModel>
{
    public string Name { get; init; } = "";
    public string Constraints { get; init; } = "";
    public string DynamicallyAccessedMembersAttribute { get; init; } = "";
    public bool HasReferenceTypeConstraint { get; init; }
    public bool IsReferenceType { get; init; }
    public bool HasValueTypeConstraint { get; init; }
    public bool HasAnnotatedNullableUsage { get; init; }
    /// <summary>
    /// Whether every type in this type parameter's constraint clause can appear on a public
    /// generated signature. Generated raiser interfaces copy the mocked type's constraint clauses
    /// verbatim, and a public interface whose constraint names an internal type fails with
    /// CS0703 — so a constraint that isn't publicly nameable forces the internal contract, the
    /// same way an internal raise parameter type does (#7974 review).
    /// </summary>
    public bool ConstraintsPubliclyNameable { get; init; } = true;

    public bool Equals(MockTypeParameterModel? other)
    {
        if (other is null) return false;
        return Name == other.Name
            && Constraints == other.Constraints
            && DynamicallyAccessedMembersAttribute == other.DynamicallyAccessedMembersAttribute
            && HasReferenceTypeConstraint == other.HasReferenceTypeConstraint
            && IsReferenceType == other.IsReferenceType
            && HasValueTypeConstraint == other.HasValueTypeConstraint
            && HasAnnotatedNullableUsage == other.HasAnnotatedNullableUsage
            && ConstraintsPubliclyNameable == other.ConstraintsPubliclyNameable;
    }

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + Name.GetHashCode();
            hash = hash * 31 + Constraints.GetHashCode();
            hash = hash * 31 + DynamicallyAccessedMembersAttribute.GetHashCode();
            hash = hash * 31 + HasReferenceTypeConstraint.GetHashCode();
            hash = hash * 31 + IsReferenceType.GetHashCode();
            hash = hash * 31 + HasValueTypeConstraint.GetHashCode();
            hash = hash * 31 + HasAnnotatedNullableUsage.GetHashCode();
            hash = hash * 31 + ConstraintsPubliclyNameable.GetHashCode();
            return hash;
        }
    }
}
