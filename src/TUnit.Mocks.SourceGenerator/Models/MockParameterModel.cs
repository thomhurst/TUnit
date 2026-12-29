using System;

namespace TUnit.Mocks.SourceGenerator.Models;

internal sealed record MockParameterModel : IEquatable<MockParameterModel>
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string FullyQualifiedType { get; init; } = "";
    public ParameterDirection Direction { get; init; } = ParameterDirection.In;
    public bool HasDefaultValue { get; init; }
    public string? DefaultValueExpression { get; init; }
    public bool IsValueType { get; init; }
    public bool IsRefStruct { get; init; }

    /// <summary>
    /// For ReadOnlySpan&lt;T&gt; or Span&lt;T&gt; parameters, the fully qualified element type (e.g. "byte").
    /// Null for non-span parameters. Used to support out/ref span parameters via array conversion.
    /// </summary>
    public string? SpanElementType { get; init; }

    /// <summary>
    /// True for a ref struct that is not <see cref="Span{T}"/>/<see cref="ReadOnlySpan{T}"/>. Such
    /// values can't be boxed into <c>OutRefContext</c>, so out/ref params of this kind use the
    /// delegate-setter path instead of the array-conversion path.
    /// </summary>
    public bool IsNonSpanRefStruct => IsRefStruct && SpanElementType is null;

    /// <summary>
    /// For <c>params T[]</c> parameters, the fully qualified element type with nullability (e.g.
    /// "global::System.Object"). Null for non-params parameters and for params collections that
    /// are not single-dimensional arrays. Non-null implies the parameter is a params array — there
    /// is no separate flag. Used to emit the params-expanded setup overload that accepts
    /// per-element <c>Arg&lt;T&gt;</c> matchers. Only populated for methods: indexers cannot
    /// declare <c>params</c> parameters that surface in setups, and delegate parameters are only
    /// used for event raising.
    /// </summary>
    public string? ParamsElementType { get; init; }

    /// <summary>
    /// Only set on a multi-type mock's own model, for non-span ref-struct out/ref parameters: the
    /// setter delegate types the combo's setup surfaces (the primary's, and each pair's) store for
    /// this parameter. The combo declares no delegate of its own, so its implementation reads the
    /// configured value back through these.
    /// </summary>
    public EquatableArray<string> SetterDelegateTypes { get; init; } = EquatableArray<string>.Empty;

    public bool Equals(MockParameterModel? other)
    {
        if (other is null) return false;
        return Name == other.Name
            && Type == other.Type
            && FullyQualifiedType == other.FullyQualifiedType
            && Direction == other.Direction
            && IsValueType == other.IsValueType
            && IsRefStruct == other.IsRefStruct
            && SpanElementType == other.SpanElementType
            && ParamsElementType == other.ParamsElementType
            && SetterDelegateTypes.Equals(other.SetterDelegateTypes);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + Name.GetHashCode();
            hash = hash * 31 + Type.GetHashCode();
            hash = hash * 31 + (int)Direction;
            hash = hash * 31 + IsValueType.GetHashCode();
            hash = hash * 31 + IsRefStruct.GetHashCode();
            hash = hash * 31 + (SpanElementType?.GetHashCode() ?? 0);
            hash = hash * 31 + (ParamsElementType?.GetHashCode() ?? 0);
            return hash;
        }
    }
}

internal enum ParameterDirection
{
    In,
    Out,
    Ref,
    In_Readonly // in keyword
}

internal static class ParameterDirectionExtensions
{
    public static string KeywordPrefix(this ParameterDirection direction) => direction switch
    {
        ParameterDirection.Out => "out ",
        ParameterDirection.Ref => "ref ",
        ParameterDirection.In_Readonly => "in ",
        _ => ""
    };

    /// <summary>Lower-case C# keyword for an out/ref direction. Only valid when <paramref name="d"/> is Out or Ref.</summary>
    public static string RefKeyword(this ParameterDirection d) => d == ParameterDirection.Out ? "out" : "ref";

    /// <summary>Pascal-case label (Out/Ref) used in generated identifier names.</summary>
    public static string PascalLabel(this ParameterDirection d) => d == ParameterDirection.Out ? "Out" : "Ref";
}
