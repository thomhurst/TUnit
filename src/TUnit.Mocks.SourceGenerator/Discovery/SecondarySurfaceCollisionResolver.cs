using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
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
/// (<c>mock.IC_Get(1)</c>) that also avoids colliding with primary-surface member names.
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

        // Collect primary-surface member names so generated prefixes never collide with a primary
        // member (e.g. IRoot declaring IC_Get alongside IB.Get and IC.Get).
        var primaryNamesByFqn = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (var i = 0; i < requests.Count; i++)
        {
            var model = requests[i].Model;
            if (model.IsSecondaryMemberSurface || model.AdditionalInterfaceNames.Length > 0) continue;
            if (!groups.ContainsKey(model.FullyQualifiedName)) continue;

            if (!primaryNamesByFqn.TryGetValue(model.FullyQualifiedName, out var names))
            {
                primaryNamesByFqn[model.FullyQualifiedName] = names = new HashSet<string>(StringComparer.Ordinal);
            }
            AddModelSurfaceNames(model, names);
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

            // Shared signature set across all extension methods emitted on Mock<T1>: ordinary
            // setup methods, indexer Item/SetItem helpers, and event Raise* helpers.
            var claimedMethodKeys = new HashSet<string>(StringComparer.Ordinal);
            var claimedNonMethodNames = new HashSet<string>(StringComparer.Ordinal);
            var claimedAllNames = primaryNamesByFqn.TryGetValue(kvp.Key, out var primaryNames)
                ? new HashSet<string>(primaryNames, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

            foreach (var idx in indices)
            {
                var req = updated[idx];
                var model = req.Model;
                var shortName = MockImplBuilder.StripNamespaceFromFqn(model.AdditionalInterfaceNames[0]);

                // Include primary names, previously claimed names, and this surface's own declared
                // names so any prefix we pick never collides with another member on the same surface.
                var localReserved = new HashSet<string>(claimedAllNames, StringComparer.Ordinal);
                AddModelSurfaceNames(model, localReserved);

                var changed = false;

                // Methods
                var newMethods = ImmutableArray.CreateBuilder<MockMemberModel>(model.Methods.Length);
                foreach (var m in model.Methods)
                {
                    var setupKey = SetupMethodKey(m);
                    if (claimedMethodKeys.Contains(setupKey) || claimedNonMethodNames.Contains(m.Name))
                    {
                        var renamedName = SecondarySurfaceFactory.ChooseUniquePrefixedName(shortName, m.Name, localReserved);
                        var renamed = m with { Name = renamedName };
                        RecordDelegateRenames(model, m, renamed, ref delegateRenames);
                        newMethods.Add(renamed);
                        claimedMethodKeys.Add(SetupMethodKey(renamed));
                        claimedAllNames.Add(renamed.Name);
                        changed = true;
                    }
                    else
                    {
                        newMethods.Add(m);
                        claimedMethodKeys.Add(setupKey);
                        claimedAllNames.Add(m.Name);
                    }
                }

                // Properties & indexers
                var newProps = ImmutableArray.CreateBuilder<MockMemberModel>(model.Properties.Length);
                foreach (var p in model.Properties)
                {
                    if (p.IsIndexer)
                    {
                        var itemName = $"{p.IndexerSurfacePrefix}Item";
                        var setItemName = $"{p.IndexerSurfacePrefix}SetItem";
                        var getterKey = IndexerGetterSetupKey(p, p.IndexerSurfacePrefix);
                        var setterKey = IndexerSetterSetupKey(p, p.IndexerSurfacePrefix);
                        var collides = (p.HasGetter && (claimedMethodKeys.Contains(getterKey) || claimedNonMethodNames.Contains(itemName)))
                            || (p.HasSetter && (claimedMethodKeys.Contains(setterKey) || claimedNonMethodNames.Contains(setItemName)));
                        if (collides)
                        {
                            var prefix = SecondarySurfaceFactory.ChooseUniqueIndexerPrefix(shortName, localReserved);
                            var renamed = p with { IndexerSurfacePrefix = prefix };
                            newProps.Add(renamed);
                            if (renamed.HasGetter) claimedMethodKeys.Add(IndexerGetterSetupKey(renamed, prefix));
                            if (renamed.HasSetter) claimedMethodKeys.Add(IndexerSetterSetupKey(renamed, prefix));
                            claimedAllNames.Add($"{prefix}Item");
                            claimedAllNames.Add($"{prefix}SetItem");
                            changed = true;
                        }
                        else
                        {
                            newProps.Add(p);
                            if (p.HasGetter) claimedMethodKeys.Add(getterKey);
                            if (p.HasSetter) claimedMethodKeys.Add(setterKey);
                            claimedAllNames.Add(itemName);
                            claimedAllNames.Add(setItemName);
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

                // Events: keep every event in model.Events so typed raiser interfaces required by
                // separate combos (e.g. Mock.Of<IRoot, IC>()) are still emitted; disambiguate only
                // the Raise* extension method name when its signature collides with an earlier event
                // or method.
                var newEvents = ImmutableArray.CreateBuilder<MockEventModel>(model.Events.Length);
                foreach (var e in model.Events)
                {
                    var raiseName = e.RaiseMethodNameOverride ?? $"Raise{e.Name}";
                    var raiseKey = EventRaiseSetupKey(e, raiseName);
                    if (claimedMethodKeys.Contains(raiseKey) || claimedNonMethodNames.Contains(raiseName))
                    {
                        var renamedRaise = SecondarySurfaceFactory.ChooseUniquePrefixedName(shortName, $"Raise{e.Name}", localReserved);
                        var renamed = e with { RaiseMethodNameOverride = renamedRaise };
                        newEvents.Add(renamed);
                        claimedMethodKeys.Add(EventRaiseSetupKey(renamed, renamedRaise));
                        claimedAllNames.Add(renamedRaise);
                        changed = true;
                    }
                    else
                    {
                        newEvents.Add(e);
                        claimedMethodKeys.Add(raiseKey);
                        claimedAllNames.Add(raiseName);
                    }
                }

                if (changed)
                {
                    updated[idx] = req with
                    {
                        Model = model with
                        {
                            Methods = new EquatableArray<MockMemberModel>(newMethods.MoveToImmutable()),
                            Properties = new EquatableArray<MockMemberModel>(newProps.MoveToImmutable()),
                            Events = new EquatableArray<MockEventModel>(newEvents.MoveToImmutable())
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

    private static void AddModelSurfaceNames(MockTypeModel model, HashSet<string> names)
    {
        foreach (var m in model.Methods)
        {
            if (MockMembersBuilder.IsConfigurableMethod(m)) names.Add(m.Name);
        }
        foreach (var p in model.Properties)
        {
            if (p.IsStaticAbstract || p.IsSharedSlotAlias) continue;
            if (p.IsIndexer)
            {
                names.Add($"{p.IndexerSurfacePrefix}Item");
                names.Add($"{p.IndexerSurfacePrefix}SetItem");
            }
            else if (p.IsConfigurableSurfaceProperty)
            {
                names.Add(p.Name);
            }
        }
        foreach (var e in model.Events)
        {
            if (e.IsStaticAbstract) continue;
            names.Add(e.Name);
            names.Add(e.RaiseMethodNameOverride ?? $"Raise{e.Name}");
        }
    }

    /// <summary>
    /// Computes the emitted setup extension signature key for <paramref name="method"/>, using
    /// positional generic type-parameter names (from <see cref="MockMemberModel.MethodKey"/>) and
    /// omitting <c>out</c> parameters (which setup extensions omit) so both <c>Get&lt;T&gt;(T)</c>
    /// vs <c>Get&lt;U&gt;(U)</c> and <c>Get(out int)</c> vs <c>Get()</c> are detected as colliding.
    /// </summary>
    private static string SetupMethodKey(MockMemberModel method)
    {
        var typeParams = method.TypeParameters.Length > 0
            ? $"`{method.TypeParameters.Length.ToString(CultureInfo.InvariantCulture)}"
            : "";

        var positionalParams = SplitMethodKeyParameters(method.MethodKey);
        if (positionalParams.Count == method.Parameters.Length)
        {
            var kept = new List<string>(method.Parameters.Length);
            for (var i = 0; i < method.Parameters.Length; i++)
            {
                if (method.Parameters[i].Direction == ParameterDirection.Out) continue;
                kept.Add(NormalizeSetupParamType(positionalParams[i].TrimEnd('&')));
            }
            return $"M:{method.Name}{typeParams}({string.Join(",", kept)})";
        }

        var fallback = string.Join(",", method.Parameters
            .Where(p => p.Direction != ParameterDirection.Out)
            .Select(p => NormalizeSetupParamType(p.FullyQualifiedType)));
        return $"M:{method.Name}{typeParams}({fallback})";
    }

    private static List<string> SplitMethodKeyParameters(string methodKey)
    {
        var result = new List<string>();
        var open = methodKey.IndexOf('(');
        var close = methodKey.LastIndexOf(')');
        if (open < 0 || close <= open + 1) return result;

        var start = open + 1;
        var depth = 0;
        for (var i = start; i < close; i++)
        {
            switch (methodKey[i])
            {
                case '<':
                case '(':
                case '[':
                    depth++;
                    break;
                case '>':
                case ')':
                case ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    result.Add(methodKey.Substring(start, i - start));
                    start = i + 1;
                    break;
            }
        }
        result.Add(methodKey.Substring(start, close - start));
        return result;
    }

    private static string IndexerGetterSetupKey(MockMemberModel indexer, string prefix)
    {
        var paramTypes = string.Join(",", indexer.Parameters
            .Select(p => NormalizeSetupParamType(p.FullyQualifiedType)));
        return $"M:{prefix}Item({paramTypes})";
    }

    private static string IndexerSetterSetupKey(MockMemberModel indexer, string prefix)
    {
        var parts = indexer.Parameters
            .Select(p => NormalizeSetupParamType(p.FullyQualifiedType))
            .Append(NormalizeSetupParamType(indexer.ReturnType));
        return $"M:{prefix}SetItem({string.Join(",", parts)})";
    }

    private static string EventRaiseSetupKey(MockEventModel evt, string raiseName)
    {
        var paramTypes = string.Join(",", evt.RaiseParameterList
            .Select(p => $"{p.Direction.KeywordPrefix()}{NormalizeSetupParamType(p.FullyQualifiedType)}"));
        return $"M:{raiseName}({paramTypes})";
    }

    private static string NormalizeSetupParamType(string typeName)
        => typeName.TrimEnd('?');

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
