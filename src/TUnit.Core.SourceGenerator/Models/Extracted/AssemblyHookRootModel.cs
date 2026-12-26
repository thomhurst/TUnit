namespace TUnit.Core.SourceGenerator.Models.Extracted;

/// <summary>
/// Primitive representation of one linker root the generated infrastructure declares for an
/// anchor-less assembly: a member in that assembly, addressed by the
/// <see cref="DynamicDependencyAttribute(string, string, string)"/> overload that names the
/// containing type and assembly. Rooting the member keeps its assembly under trimming/AOT
/// even when nothing in the consumer anchors a <c>typeof()</c> on it (#7968).
/// </summary>
public sealed class AssemblyHookRootModel : IEquatable<AssemblyHookRootModel>
{
    /// <summary>Name of the assembly that carries the member.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Metadata full name of the type containing the member.</summary>
    public required string TypeName { get; init; }

    /// <summary>Documentation-comment signature of the member without its declaring type, e.g. <c>Setup()</c>.</summary>
    public required string MemberSignature { get; init; }

    public bool Equals(AssemblyHookRootModel? other)
    {
        return other is not null
            && AssemblyName == other.AssemblyName
            && TypeName == other.TypeName
            && MemberSignature == other.MemberSignature;
    }

    public override bool Equals(object? obj) => Equals(obj as AssemblyHookRootModel);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            hash = hash * 31 + AssemblyName.GetHashCode();
            hash = hash * 31 + TypeName.GetHashCode();
            hash = hash * 31 + MemberSignature.GetHashCode();
            return hash;
        }
    }
}
