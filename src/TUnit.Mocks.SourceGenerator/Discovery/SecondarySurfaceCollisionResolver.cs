using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TUnit.Mocks.SourceGenerator.Builders;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Discovery;

/// <summary>
/// Disambiguates colliding setup extensions across multiple secondary member surfaces that target
/// the same primary <c>Mock&lt;T1&gt;</c> (for example <c>Mock.Of&lt;IA, IB, IC&gt;()</c> where
/// both <c>IB</c> and <c>IC</c> declare <c>int Get(int x)</c> — CS0121, #8273).
/// <para>
/// Secondary surfaces for one primary are processed in deterministic ordinal order of their
/// additional interface FQN: the first surface keeps the unprefixed name so <c>mock.Get(1)</c>
/// resolves unambiguously, and any later colliding surface gets a unique interface-prefixed name
/// (<c>mock.IC_Get(1)</c>).
/// </para>
/// </summary>
internal static class SecondarySurfaceCollisionResolver
{
    internal static List<MockGenerationRequest> Resolve(List<MockGenerationRequest> requests)
    {
        // Fast path: only needed when 2+ secondary surfaces share the same primary type.
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < requests.Count; i++)
        {
            var model = requests[i].Model;
            if (!model.IsSecondaryMemberSurface || model.AdditionalInterfaceNames.Length == 0) continue;

            if (!groups.TryGetValue(model.FullyQualifiedName, out var list))
            {
                groups[model.FullyQualifiedName] = list = new List<int>();
            }
            list.Add(i);
        }

        if (!groups.Values.Any(g => g.Count > 1))
        {
            return requests;
        }

        var updated = new List<MockGenerationRequest>(requests);
        Dictionary<string, string>? delegateRenames = null;

        foreach (var kvp in groups)
        {
            var indices = kvp.Value;
            if (indices.Count < 2) continue;

            // Deterministic order across compilations and syntax-tree ordering.
            indices.Sort((a, b) => StringComparer.Ordinal.Compare(
                updated[a].Model.AdditionalInterfaceNames[0],
                updated[b].Model.AdditionalInterfaceNames[0]));

            var claimedMethodKeys = new HashSet<string>(StringComparer.Ordinal);
            var claimedNonMethodNames = new HashSet<string>(StringComparer.Ordinal);
            var claimedAllNames = new HashSet<string>(StringComparer.Ordinal);
            var claimedIndexerGetters = new HashSet<string>(StringComparer.Ordinal);
            var claimedIndexerSetters = new HashSet<string>(StringComparer.Ordinal);
            var claimedEventNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (var idx in indices)
            {
                var req = updated[idx];
                var model = req.Model;
                var shortName = MockImplBuilder.StripNamespaceFromFqn(model.AdditionalInterfaceNames[0]);

                // Include this surface's own declared names so any prefix we pick doesn't collide
                // with another member on the same surface either.
                var localReserved = new HashSet<string>(claimedAllNames, StringComparer.Ordinal);
                foreach (var m in model.Methods) localReserved.Add(m.Name);
                foreach (var p in model.Properties)
                {
                    if (p.IsConfigurableSurfaceProperty) localReserved.Add(p.Name);
                }
                foreach (var e in model.Events)
                {
                    localReserved.Add(e.Name);
                    localReserved.Add($"Raise{e.Name}");
                }

                var changed = false;

                // Methods
                var newMethods = ImmutableArray.CreateBuilder<MockMemberModel>(model.Methods.Length);
                foreach (var m in model.Methods)
                {
                    var effectiveKey = EffectiveMethodKey(m);
                    if (claimedMethodKeys.Contains(effectiveKey) || claimedNonMethodNames.Contains(m.Name))
                    {
                        var renamedName = SecondarySurfaceFactory.ChooseUniquePrefixedName(shortName, m.Name, localReserved);
                        var renamed = m with { Name = renamedName };
                        RecordDelegateRenames(model, m, renamed, ref delegateRenames);
                        newMethods.Add(renamed);
                        claimedMethodKeys.Add(EffectiveMethodKey(renamed));
                        claimedAllNames.Add(renamed.Name);
                        changed = true;
                    }
                    else
                    {
                        newMethods.Add(m);
                        claimedMethodKeys.Add(effectiveKey);
                        claimedAllNames.Add(m.Name);
                    }
                }

                // Properties & indexers
                var newProps = ImmutableArray.CreateBuilder<MockMemberModel>(model.Properties.Length);
                foreach (var p in model.Properties)
                {
                    if (p.IsIndexer)
                    {
                        var getterKey = $"{p.IndexerSurfacePrefix}Item|{p.IndexerParamsKey}";
                        var setterKey = $"{p.IndexerSurfacePrefix}SetItem|{p.IndexerParamsKey}|{p.ReturnType}";
                        var collides = (p.HasGetter && claimedIndexerGetters.Contains(getterKey))
                            || (p.HasSetter && claimedIndexerSetters.Contains(setterKey));
                        if (collides)
                        {
                            var prefix = SecondarySurfaceFactory.ChooseUniqueIndexerPrefix(shortName, localReserved);
                            var renamed = p with { IndexerSurfacePrefix = prefix };
                            newProps.Add(renamed);
                            if (renamed.HasGetter) claimedIndexerGetters.Add($"{prefix}Item|{renamed.IndexerParamsKey}");
                            if (renamed.HasSetter) claimedIndexerSetters.Add($"{prefix}SetItem|{renamed.IndexerParamsKey}|{renamed.ReturnType}");
                            claimedAllNames.Add($"{prefix}Item");
                            claimedAllNames.Add($"{prefix}SetItem");
                            changed = true;
                        }
                        else
                        {
                            newProps.Add(p);
                            if (p.HasGetter) claimedIndexerGetters.Add(getterKey);
                            if (p.HasSetter) claimedIndexerSetters.Add(setterKey);
                            claimedAllNames.Add($"{p.IndexerSurfacePrefix}Item");
                            claimedAllNames.Add($"{p.IndexerSurfacePrefix}SetItem");
                        }
                        continue;
                    }

                    if (p.IsConfigurableSurfaceProperty && claimedAllNames.Contains(p.Name))
                    {
                        var renamedName = SecondarySurfaceFactory.ChooseUniquePrefixedName(shortName, p.Name, localReserved);
                        var renamed = p with { Name = renamedName };
                        newProps.Add(renamed);
                        claimedNonMethodNames.Add(renamed.Name);
                        claimedAllNames.Add(renamed.Name);
                        changed = true;
                    }
                    else
                    {
                        newProps.Add(p);
                        if (p.IsConfigurableSurfaceProperty)
                        {
                            claimedNonMethodNames.Add(p.Name);
                            claimedAllNames.Add(p.Name);
                        }
                    }
                }

                // Events
                var newEvents = ImmutableArray.CreateBuilder<MockEventModel>(model.Events.Length);
                foreach (var e in model.Events)
                {
                    if (claimedEventNames.Contains(e.Name))
                    {
                        changed = true;
                        continue;
                    }
                    newEvents.Add(e);
                    claimedEventNames.Add(e.Name);
                    claimedNonMethodNames.Add(e.Name);
                    claimedAllNames.Add(e.Name);
                    claimedAllNames.Add($"Raise{e.Name}");
                }

                if (changed)
                {
                    updated[idx] = req with
                    {
                        Model = model with
                        {
                            Methods = new EquatableArray<MockMemberModel>(newMethods.MoveToImmutable()),
                            Properties = new EquatableArray<MockMemberModel>(newProps.MoveToImmutable()),
                            Events = new EquatableArray<MockEventModel>(newEvents.ToImmutable())
                        }
                    };
                }
            }
        }

        if (delegateRenames is not null)
        {
            for (var i = 0; i < updated.Count; i++)
            {
                var model = updated[i].Model;
                if (model.IsSecondaryMemberSurface || model.AdditionalInterfaceNames.Length == 0) continue;

                var modelChanged = false;
                var rewrittenMethods = model.Methods.Select(method =>
                {
                    if (!method.Parameters.Any(p => p.SetterDelegateTypes.Length > 0)) return method;
                    var methodChanged = false;
                    var rewrittenParams = method.Parameters.Select(param =>
                    {
                        if (param.SetterDelegateTypes.Length == 0) return param;
                        var paramChanged = false;
                        var types = param.SetterDelegateTypes.Select(t =>
                        {
                            if (delegateRenames.TryGetValue(t, out var replacement))
                            {
                                paramChanged = true;
                                return replacement;
                            }
                            return t;
                        }).ToImmutableArray();
                        if (!paramChanged) return param;
                        methodChanged = true;
                        return param with { SetterDelegateTypes = new EquatableArray<string>(types) };
                    }).ToImmutableArray();
                    if (!methodChanged) return method;
                    modelChanged = true;
                    return method with { Parameters = new EquatableArray<MockParameterModel>(rewrittenParams) };
                }).ToImmutableArray();

                if (modelChanged)
                {
                    updated[i] = updated[i] with
                    {
                        Model = model with { Methods = new EquatableArray<MockMemberModel>(rewrittenMethods) }
                    };
                }
            }
        }

        return updated;
    }

    /// <summary>
    /// Computes the overload-collision key for <paramref name="method"/> using its current
    /// (possibly already prefixed) <see cref="MockMemberModel.Name"/> and original parameter shape.
    /// </summary>
    private static string EffectiveMethodKey(MockMemberModel method)
    {
        // MethodKey is "M:{originalName}[`arity]({params})". Replace the original name portion
        // with the current method.Name so already-prefixed methods compare by their emitted name.
        var key = method.MethodKey;
        var splitAt = key.IndexOf('`');
        var parenAt = key.IndexOf('(');
        var suffixStart = splitAt >= 0 && splitAt < parenAt ? splitAt : parenAt;
        return suffixStart >= 0 ? $"M:{method.Name}{key.Substring(suffixStart)}" : $"M:{method.Name}";
    }

    private static void RecordDelegateRenames(
        MockTypeModel surface, MockMemberModel original, MockMemberModel renamed,
        ref Dictionary<string, string>? renames)
    {
        if (original.IsStaticAbstract || !MockImplBuilder.SupportsClosedRefStructSetter(surface, original))
        {
            return;
        }

        foreach (var param in original.Parameters)
        {
            if (param.Direction is not (ParameterDirection.Out or ParameterDirection.Ref) || !param.IsNonSpanRefStruct)
            {
                continue;
            }
            var oldFqn = MockImplBuilder.GetOutRefSetterDelegateFqn(surface, original, param);
            var newFqn = MockImplBuilder.GetOutRefSetterDelegateFqn(surface, renamed, param);
            if (oldFqn != newFqn)
            {
                renames ??= new Dictionary<string, string>(StringComparer.Ordinal);
                renames[oldFqn] = newFqn;
            }
        }
    }
}
