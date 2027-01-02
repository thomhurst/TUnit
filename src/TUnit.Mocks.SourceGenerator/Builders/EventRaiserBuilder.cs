using System.Linq;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Builders;

/// <summary>
/// Connects the member surface to file-local implementations without boxing event arguments.
/// Each event uses its primary or secondary surface's identity so the same raise extension
/// works with single-type, multi-type, partial, and wrap mocks.
/// </summary>
internal static class EventRaiserBuilder
{
    internal static bool NeedsInterface(MockEventModel evt)
        => evt.RequiresTypedRaise && evt.IsSignatureAccessibleFromAssembly && !evt.IsStaticAbstract;

    private static IEnumerable<MockEventModel> GetDistinctTypedEvents(MockTypeModel model)
    {
        if (model.IsSecondaryMemberSurface)
        {
            var seen = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var evt in model.Events)
            {
                if (evt.IsStaticAbstract || evt.IsSharedEventAlias || !seen.Add(evt.Name)) continue;
                if (NeedsInterface(evt))
                {
                    yield return evt;
                }
            }
            yield break;
        }

        // Primary events suppress identically named secondary events on the pair surfaces
        // (SecondarySurfaceFactory.BuildPairModel), so only secondary events without a primary
        // event of the same name have pair-surface raiser interfaces to implement.
        var primaryEventNames = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var evt in model.Events)
        {
            if (!evt.IsStaticAbstract && evt.OwnerTypeIndex == 0)
            {
                primaryEventNames.Add(evt.Name);
            }
        }

        var seenPrimary = new HashSet<string>(System.StringComparer.Ordinal);
        var seenSecondary = new HashSet<(int OwnerTypeIndex, string Name)>();
        foreach (var evt in model.Events)
        {
            if (evt.IsStaticAbstract || evt.IsSharedEventAlias) continue;
            if (evt.OwnerTypeIndex == 0)
            {
                if (!seenPrimary.Add(evt.Name)) continue;
            }
            else
            {
                if (primaryEventNames.Contains(evt.Name)) continue;
                if (!seenSecondary.Add((evt.OwnerTypeIndex, evt.Name))) continue;
            }

            if (NeedsInterface(evt))
            {
                yield return evt;
            }
        }
    }

    /// <summary>The raiser interface's name without its type parameter list.</summary>
    private static string GetInterfaceBaseName(MockTypeModel model, MockEventModel evt, int? ownerTypeIndexOverride = null)
    {
        var surfaceName = IdentifierEscaping.StripAliasQualifier(model.FullyQualifiedName);
        if (model.IsSecondaryMemberSurface)
        {
            surfaceName += "_" + IdentifierEscaping.StripAliasQualifier(model.AdditionalInterfaceNames[0]);
        }
        else
        {
            var ownerIndex = ownerTypeIndexOverride ?? evt.OwnerTypeIndex;
            if (ownerIndex > 0)
            {
                surfaceName += "_" + IdentifierEscaping.StripAliasQualifier(model.AdditionalInterfaceNames[ownerIndex - 1]);
            }
        }

        return $"{MockImplBuilder.GetSafeName(surfaceName)}_{evt.Name}_Raiser";
    }

    public static string GetInterfaceName(MockTypeModel model, MockEventModel evt)
        => GetInterfaceBaseName(model, evt) + MockImplBuilder.GetTypeParameterList(model);

    private static IEnumerable<string> GetAllInterfaceTypes(MockTypeModel model, MockEventModel evt)
    {
        yield return GetInterfaceType(model, evt);
        if (!model.IsSecondaryMemberSurface)
        {
            foreach (var extraOwnerIndex in evt.AdditionalOwnerTypeIndices)
            {
                var name = GetInterfaceBaseName(model, evt, extraOwnerIndex) + MockImplBuilder.GetTypeParameterList(model);
                yield return $"global::{MockImplBuilder.MemberSurfaceNamespace}.{name}";
            }
        }
    }

    /// <summary>
    /// The metadata name (<c>TUnit.Mocks.Generated.IName`arity</c>) a referenced assembly's raiser
    /// interface is found under — the consumer's implementation implements that interface by name
    /// when the surface is reused, because the reused raise extensions cast to the producing
    /// assembly's interface (same-named interfaces in different assemblies are different types).
    /// </summary>
    public static string GetInterfaceMetadataName(MockTypeModel model, MockEventModel evt)
    {
        var arity = model.TypeParameters.Length;
        return $"TUnit.Mocks.Generated.{GetInterfaceBaseName(model, evt)}{(arity > 0 ? "`" + arity.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}";
    }

    public static string GetInterfaceType(MockTypeModel model, MockEventModel evt)
        => $"global::{MockImplBuilder.MemberSurfaceNamespace}.{GetInterfaceName(model, evt)}";

    public static string GetBaseInterfaces(MockTypeModel model)
        => string.Concat(GetDistinctTypedEvents(model)
            .SelectMany(evt => GetAllInterfaceTypes(model, evt))
            .Select(iface => ", " + iface));

    public static string GetParameters(MockEventModel evt)
        => string.Join(", ", evt.RaiseParameterList.Select(p => $"{p.Direction.KeywordPrefix()}{p.FullyQualifiedType} {p.Name}"));

    public static string GetArguments(MockEventModel evt)
        => string.Join(", ", evt.RaiseParameterList.Select(p => p.Direction.KeywordPrefix() + p.Name));

    public static void EmitInterfaces(CodeWriter writer, MockTypeModel model)
    {
        // When the member surface is reused from a referenced assembly, its raise extensions cast
        // to THAT assembly's raiser interfaces; the implementation then satisfies those by name and
        // local copies must not exist — a same-named local declaration would shadow the referenced
        // interface in this compilation and unbind the implementation's explicit implementations.
        // Interfaces over publicly-nameable parameters are public (not internal) precisely so
        // referenced consumers can implement them; names are per mocked type + event, so the
        // widened visibility creates no collisions.
        if (model.MemberSurfaceDeclaredElsewhere)
        {
            return;
        }

        foreach (var evt in GetDistinctTypedEvents(model))
        {
            // A raise parameter whose type (or a type argument of it) is internal cannot appear on
            // a public interface member (CS0051), and neither can a constraint clause naming an
            // internal type (CS0703) — the clauses are copied from the mocked type's own type
            // parameters — so such contracts stay internal. An internal contract cannot be
            // implemented from another assembly, but reuse is then refused by
            // MockSurfaceReuse.RaiserInterfacesAccessible, and the consumer emits its own.
            var visibility = evt.RaiseParametersPubliclyNameable
                && model.TypeParameters.All(tp => tp.ConstraintsPubliclyNameable)
                ? "public"
                : "internal";
            using (writer.Block($"{visibility} interface {MockImplBuilder.GetGeneratedTypeDeclaration(GetInterfaceBaseName(model, evt), model)}{MockImplBuilder.GetConstraintClauses(model)}"))
            {
                writer.AppendLine($"void Raise({GetParameters(evt)});");
            }
            writer.AppendLine();
        }
    }

    public static void EmitImplementations(CodeWriter writer, MockTypeModel model)
    {
        foreach (var evt in GetDistinctTypedEvents(model))
        {
            var raiseMethodName = MockImplBuilder.GetEventRaiseMethodName(model, evt);
            foreach (var iface in GetAllInterfaceTypes(model, evt))
            {
                writer.AppendLine($"void {iface}.Raise({GetParameters(evt)}) => {raiseMethodName}({GetArguments(evt)});");
                writer.AppendLine();
            }
        }
    }
}
