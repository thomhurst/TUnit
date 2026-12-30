using Microsoft.CodeAnalysis;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Extensions;

internal static class MethodSymbolExtensions
{
    // Light up the Roslyn 4.12+ API while retaining compatibility with older compiler hosts.
    // Cache an open delegate so symbol discovery does not perform reflection per parameter.
    private static readonly System.Func<ITypeParameterSymbol, bool>? AllowsRefLikeTypeGetter =
        CreateAllowsRefLikeTypeGetter();

    private static System.Func<ITypeParameterSymbol, bool>? CreateAllowsRefLikeTypeGetter()
    {
        var getter = typeof(ITypeParameterSymbol).GetProperty("AllowsRefLikeType")?.GetMethod;
        return getter is null
            ? null
            : System.Delegate.CreateDelegate(typeof(System.Func<ITypeParameterSymbol, bool>), getter,
                throwOnBindFailure: false) as System.Func<ITypeParameterSymbol, bool>;
    }

    public static bool AllowsRefStruct(this ITypeParameterSymbol typeParam)
        => AllowsRefLikeTypeGetter?.Invoke(typeParam) == true;

    /// <summary>
    /// Whether a value of <paramref name="type"/> may be a ref struct in a member the mock must
    /// implement: a ref struct itself, or a method type parameter with <c>allows ref struct</c>.
    /// The generated implementation cannot box such a value or store a configured one, so it is
    /// handled like a ref struct (#8169). A type parameter of the mocked type is not included:
    /// discovery drops its anti-constraint when a member uses it (#8166).
    /// </summary>
    public static bool MayBeRefStruct(this ITypeSymbol type)
        => type.IsRefLikeType
            || type is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } typeParam && typeParam.AllowsRefStruct();

    public static ParameterDirection GetParameterDirection(this IParameterSymbol param)
    {
        return param.RefKind switch
        {
            RefKind.Out => ParameterDirection.Out,
            RefKind.Ref => ParameterDirection.Ref,
            RefKind.In => ParameterDirection.In_Readonly,
            _ => ParameterDirection.In
        };
    }

    private static bool IsUnconstrained(this ITypeParameterSymbol typeParam, bool includeAllowsRefStruct) =>
        !typeParam.HasReferenceTypeConstraint &&
        !typeParam.HasValueTypeConstraint &&
        !typeParam.HasUnmanagedTypeConstraint &&
        !typeParam.HasNotNullConstraint &&
        typeParam.ConstraintTypes.Length == 0 &&
        !typeParam.HasConstructorConstraint &&
        !(includeAllowsRefStruct && typeParam.AllowsRefStruct());

    /// <param name="includeAllowsRefStruct">
    /// False to leave out the <c>allows ref struct</c> anti-constraint. Dropping it only narrows
    /// the generated type parameter, which still satisfies every place the original is used.
    /// </param>
    public static string GetGenericConstraints(this ITypeParameterSymbol typeParam, bool includeAllowsRefStruct = true)
    {
        if (typeParam.IsUnconstrained(includeAllowsRefStruct))
            return "";

        var constraints = new List<string>();

        if (typeParam.HasReferenceTypeConstraint)
            constraints.Add(typeParam.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated
                ? "class?"
                : "class");
        // Roslyn reports HasValueTypeConstraint for 'unmanaged' too, but C# forbids
        // combining 'struct' with 'unmanaged' (CS0449) — emit only 'unmanaged' (#6471)
        if (typeParam.HasValueTypeConstraint && !typeParam.HasUnmanagedTypeConstraint)
            constraints.Add("struct");
        if (typeParam.HasUnmanagedTypeConstraint)
            constraints.Add("unmanaged");
        if (typeParam.HasNotNullConstraint)
            constraints.Add("notnull");

        foreach (var constraintType in typeParam.ConstraintTypes)
        {
            constraints.Add(MethodTypeParameterRenames.ToDisplayString(constraintType, SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)));
        }

        if (typeParam.HasConstructorConstraint)
            constraints.Add("new()");

        if (includeAllowsRefStruct && typeParam.AllowsRefStruct())
            constraints.Add("allows ref struct");

        return string.Join(", ", constraints);
    }

    /// <summary>
    /// The type parameter's <c>[DynamicallyAccessedMembers]</c> as C# syntax, or an empty string when
    /// it has none or the generated code cannot name the attribute. The latter happens when the mocked
    /// type's assembly declares its own copy and the consumer targets a framework without it, such as
    /// netstandard2.0 or .NET Framework, where nothing is trimmed.
    /// </summary>
    public static string GetDynamicallyAccessedMembersAttribute(this ITypeParameterSymbol typeParam, Compilation compilation)
    {
        foreach (var attribute in typeParam.GetAttributes())
        {
            if (attribute.AttributeClass?.Name == "DynamicallyAccessedMembersAttribute"
                && attribute.AttributeClass.ContainingNamespace?.ToDisplayString() == "System.Diagnostics.CodeAnalysis"
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is int memberTypes
                && CanNameDynamicallyAccessedMembers(compilation))
            {
                // Parentheses because All is -1, which cannot follow a cast directly (CS0075).
                return "[global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers("
                    + $"(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes)({memberTypes.ToString(CultureInfo.InvariantCulture)}))]";
            }
        }

        return "";
    }

    /// <summary>
    /// Whether the attribute and the enum it takes both resolve, and to types that belong together: a
    /// reference or the consumer can declare its own copy of either one alone.
    /// </summary>
    private static bool CanNameDynamicallyAccessedMembers(Compilation compilation)
    {
        var memberTypes = compilation.GetNameableType("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes");
        return memberTypes is not null
            && compilation.GetNameableType("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembersAttribute") is { } attribute
            && attribute.InstanceConstructors.Any(constructor => constructor.Parameters.Length == 1
                && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, memberTypes));
    }

    /// <summary>The type that generated code reaches through <c>global::</c>, or null if there is none or it is ambiguous.</summary>
    public static INamedTypeSymbol? GetNameableType(this Compilation compilation, string metadataName)
    {
        INamedTypeSymbol? accessible = null;
        foreach (var candidate in compilation.GetTypesByMetadataName(metadataName))
        {
            // The compilation's own declaration wins over referenced ones.
            if (SymbolEqualityComparer.Default.Equals(candidate.ContainingAssembly, compilation.Assembly))
                return candidate;

            // global:: does not reach a reference that only has an extern alias (#7300).
            if (ExternAliasQualification.GetAlias(candidate) is null
                && compilation.IsSymbolAccessibleWithin(candidate, compilation.Assembly))
            {
                // Two accessible declarations are ambiguous (CS0433).
                if (accessible is not null) return null;
                accessible = candidate;
            }
        }

        return accessible;
    }

    public static bool NeedsDefaultConstraintForNullableUsage(this ITypeParameterSymbol typeParam, IMethodSymbol method)
    {
        // On overrides and explicit interface implementations, T? is parsed as Nullable<T>
        // unless T is known to be a reference/value type or a 'where T : default' clause is
        // present. Interface-only constraints (e.g. Kiota's 'where T : IParsable') leave T
        // unknown, so they need 'default' too — not just fully unconstrained parameters (#6456).
        if (typeParam.IsReferenceType || typeParam.IsValueType)
        {
            return false;
        }

        if (HasNullableTypeParameter(method.ReturnType, typeParam))
            return true;

        foreach (var param in method.Parameters)
        {
            if (HasNullableTypeParameter(param.Type, typeParam))
                return true;
        }

        return false;
    }

    private static bool HasNullableTypeParameter(ITypeSymbol type, ITypeParameterSymbol typeParam)
    {
        if (type is ITypeParameterSymbol tp &&
            SymbolEqualityComparer.Default.Equals(tp.OriginalDefinition, typeParam.OriginalDefinition) &&
            tp.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (HasNullableTypeParameter(arg, typeParam))
                    return true;
            }
        }

        if (type is IArrayTypeSymbol array)
        {
            if (HasNullableTypeParameter(array.ElementType, typeParam))
                return true;
        }

        return false;
    }

    public static string GetParameterList(this IMethodSymbol method)
    {
        return string.Join(", ", method.Parameters.Select(p =>
        {
            var direction = p.RefKind switch
            {
                RefKind.Out => "out ",
                RefKind.Ref => "ref ",
                RefKind.In => "in ",
                _ => ""
            };
            return $"{direction}{p.Type.GetFullyQualifiedNameWithNullability()} {p.Name}";
        }));
    }

    public static string GetTypeParameterList(this IMethodSymbol method)
    {
        if (method.TypeParameters.Length == 0) return "";
        return "<" + string.Join(", ", method.TypeParameters.Select(MethodTypeParameterRenames.GetName)) + ">";
    }

    public static string GetConstraintClauses(this IMethodSymbol method)
    {
        if (method.TypeParameters.Length == 0) return "";

        var sb = new StringBuilder();
        foreach (var tp in method.TypeParameters)
        {
            var constraints = tp.GetGenericConstraints();
            if (!string.IsNullOrEmpty(constraints))
            {
                sb.Append($" where {MethodTypeParameterRenames.GetName(tp)} : {constraints}");
            }
        }
        return sb.ToString();
    }
}
