using System.Reflection;
using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

/// <summary>
/// <see cref="ObjectGraphDiscoverer.MayHaveNestedObjects"/> is a memoized pre-check that lets callers skip
/// graph construction. It must never return <c>false</c> for a type whose full traversal would find
/// something. These tests compare the gated path against the ungated core traversal for edge cases
/// where a property's declared type differs from the runtime value's type.
/// </summary>
public class ObjectGraphDiscovererPreCheckTests
{
    [Test]
    public async Task PlainClass_HasNoNestedObjects()
    {
        await AssertParity(new PlainHolder(), expectedMayHaveNested: false, expectedNested: []);
    }

    [Test]
    public async Task ObjectTypedProperty_WithInitializerRuntimeValue_IsNotTraversed()
    {
        // Declared type 'object' is not IAsyncInitializer-assignable, so neither the source-gen registry
        // nor the reflection fallback reads the getter (avoids getter side effects, see #4049).
        await AssertParity(new ObjectTypedHolder(), expectedMayHaveNested: false, expectedNested: []);
    }

    [Test]
    public async Task NonInitializerInterfaceProperty_WithInitializerRuntimeValue_IsNotTraversed()
    {
        await AssertParity(new MarkerInterfaceHolder(), expectedMayHaveNested: false, expectedNested: []);
    }

    [Test]
    public async Task NonInitializerBaseClassProperty_WithInitializerRuntimeValue_IsNotTraversed()
    {
        await AssertParity(new NonInitializerBaseHolder(), expectedMayHaveNested: false, expectedNested: []);
    }

    [Test]
    public async Task InitializerInterfaceProperty_IsTraversed()
    {
        var holder = new InitializerInterfaceHolder();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Value]);
    }

    [Test]
    public async Task InheritedInitializerProperty_IsTraversed()
    {
        var holder = new DerivedHolder();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Value]);
    }

    [Test]
    public async Task GeneratedInitializerProperties_IncludePropertiesFromANonInitializerBase()
    {
        var holder = new DerivedInitializer();
        if (TUnit.Core.SourceRegistrar.IsEnabled)
        {
            await Assert.That(InitializerPropertyRegistry.HasRegistration(typeof(DerivedInitializer))).IsTrue();
        }
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Own, holder.Value]);
    }

    [Test]
    public async Task HiddenInitializerIsNotRestoredFromAnIntermediateRegistration()
    {
        var leaf = new HidingLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.LeafOwn, leaf.Own]);
    }

    [Test]
    public async Task HidingWithoutOwnInitializerStillExcludesTheHiddenGetter()
    {
        var leaf = new HidingLeafWithoutOwnInitializer();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task UnregisteredLeafDoesNotRestoreHiddenGetter()
    {
        var leaf = new PrivateLeaf();
        await Assert.That(InitializerPropertyRegistry.HasRegistration(typeof(PrivateLeaf))).IsFalse();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task PrivateSetterHidesGetterOnlyOnDeclaringType()
    {
        var owner = new PrivateSetterOwner();
        await AssertParity(owner, expectedMayHaveNested: true, expectedNested: [owner.Own]);
        var descendant = new PrivateSetterDescendant();
        await AssertParity(descendant, expectedMayHaveNested: true, expectedNested: [descendant.Own, ((InitializerTypedBase)descendant).Value]);
    }

    [Test]
    public async Task UnregisteredPrivateSetterHidesGetter()
    {
        var leaf = new UnregisteredPrivateSetter();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task ProtectedSetterHidesGetterForDescendants()
    {
        var leaf = new ProtectedSetterDescendant();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.LeafOwn]);
    }

    [Test]
    public async Task SetterOverrideDoesNotRestoreHiddenGetterFromUnregisteredParent()
    {
        var leaf = new OverrideSetterLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task SetterHidesOnlyMatchingRegisteredSignature()
    {
        var leaf = new SignatureLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [((InitializerHolderWithMixedProperties)leaf).Typed]);
    }

    [Test]
    public async Task SetterRevealsAlternateSignatureFromPlainBase()
    {
        var leaf = new AlternateLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [((InitializerTypedBase)leaf).Value]);
    }

    [Test]
    public async Task ProtectedSetterDoesNotRedirectAlternateGetter()
    {
        var leaf = new ProtectedAlternateLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, ((InitializerTypedBase)leaf).Value]);
    }

    [Test]
    public async Task UnregisteredLeafKeepsSyntheticInitializerDelegate()
    {
        var leaf = new ManualLeaf();
        InitializerPropertyRegistry.Register(typeof(ManualParent),
        [
            new InitializerPropertyInfo { PropertyName = "Value", PropertyType = typeof(MarkerInitializer), GetValue = _ => throw new InvalidOperationException() },
            new InitializerPropertyInfo { PropertyName = "Synthetic", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((ManualParent)obj).Dependency }
        ]);
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Dependency]);
    }

    [Test]
    public async Task DifferentReturnTypeDoesNotExcludeRegisteredBaseGetter()
    {
        var holder = new DifferentReturnLeaf();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [((InitializerHolderWithMixedProperties)holder).Typed]);
    }

    [Test]
    public async Task DifferentReturnTypeKeepsGetterFromAnIntermediateRegistration()
    {
        var leaf = new DifferentReturnWithOwnInitializer();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.LeafOwn, leaf.Own, ((InitializerTypedBase)leaf).Value]);
    }

    [Test]
    public async Task DifferentSetterTypeDoesNotExcludeRegisteredBaseGetter()
    {
        var holder = new DifferentSetterLeaf();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [((InitializerHolderWithMixedProperties)holder).Typed]);
    }

    [Test]
    public async Task InheritedRefReturnGettersAreNotRead()
    {
        var holder = new RefReturnLeaf();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Own]);
    }

    [Test]
    public async Task FieldDoesNotExcludeRegisteredBaseGetter()
    {
        var holder = new FieldOnlyLeaf();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [((InitializerHolderWithMixedProperties)holder).Typed]);
    }

    [Test]
    public async Task FieldDoesNotReplaceInheritedGetterInDerivedRegistration()
    {
        var holder = new FieldWithOwnInitializer();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Own, ((InitializerTypedBase)holder).Value]);
    }

    [Test]
    public async Task PrivateHidingMemberDoesNotBlockAccessibleBaseGetter()
    {
        var holder = new PrivateHidingInitializer();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Own, ((InitializerTypedBase)holder).Value]);
    }

    [Test]
    public async Task InheritedOnlyInitializer_KeepsNonPublicPropertiesInReflectionFallback()
    {
        var holder = new InheritedOnlyInitializer();
        await Assert.That(InitializerPropertyRegistry.HasRegistration(typeof(InheritedOnlyInitializer))).IsFalse();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Value, holder.GetProtectedValue()]);
    }

    [Test]
    public async Task StaticInitializerProperty_IsNotTraversedAsNested()
    {
        // Static properties are handled by StaticPropertyHandler, not instance graph traversal.
        await AssertParity(new StaticHolder(), expectedMayHaveNested: false, expectedNested: []);
    }

    [Test]
    public async Task InitializerType_WithSourceGenRegisteredProperties_IsTraversed()
    {
        // The holder itself implements IAsyncInitializer, so in source-gen mode its initializer
        // properties come from InitializerPropertyRegistry (the flattened branch of the pre-check).
        var holder = new InitializerHolderWithMixedProperties();
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Typed]);
    }

    [Test]
    public async Task DataSourceInjectedProperty_DeclaredAsNonInitializerInterface_IsTraversed()
    {
        // Injectable (data-source) properties are traversed regardless of declared type, so an
        // IAsyncInitializer runtime value behind a plain interface is still discovered.
        var holder = new InjectedMarkerInterfaceHolder { Value = new MarkerInitializer() };
        await AssertParity(holder, expectedMayHaveNested: true, expectedNested: [holder.Value]);
    }

    private static async Task AssertParity(object root, bool expectedMayHaveNested, object[] expectedNested)
    {
        var mayHaveNested = ObjectGraphDiscoverer.MayHaveNestedObjects(root.GetType());
        var gated = NestedObjects(new ObjectGraphDiscoverer().DiscoverNestedObjectGraph(root));
        var ungated = DiscoverUngated(root);

        await Assert.That(mayHaveNested).IsEqualTo(expectedMayHaveNested);
        await Assert.That(gated).IsEquivalentTo(ungated);
        await Assert.That(gated).IsEquivalentTo(expectedNested);

        if (!mayHaveNested)
        {
            await Assert.That(ungated).IsEmpty();
        }
    }

    private static List<object> NestedObjects(ObjectGraph graph)
    {
        var result = new List<object>();
        foreach (var depth in graph.GetDepthsDescending())
        {
            if (depth > 0)
            {
                result.AddRange(graph.GetObjectsAtDepth(depth));
            }
        }

        return result;
    }

    /// <summary>
    /// Runs the core traversal for the root without the <see cref="ObjectGraphDiscoverer.MayHaveNestedObjects"/> gate.
    /// </summary>
    private static List<object> DiscoverUngated(object root)
    {
        var core = typeof(ObjectGraphDiscoverer).GetMethod("DiscoverNestedObjectsCore", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("DiscoverNestedObjectsCore not found");

        var objectsByDepth = new Dictionary<int, HashSet<object>>();
        var visited = new HashSet<object>(TUnit.Core.Helpers.ReferenceEqualityComparer<object>.Instance) { root };
        core.Invoke(new ObjectGraphDiscoverer(), [root, objectsByDepth, visited, 1, CancellationToken.None]);

        return objectsByDepth.Where(kvp => kvp.Key > 0).SelectMany(kvp => kvp.Value).ToList();
    }

    public interface IMarker;

    public interface IInitializerMarker : IAsyncInitializer;

    public class NonInitializerBase;

    public class MarkerInitializer : NonInitializerBase, IMarker, IInitializerMarker
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class PlainHolder
    {
        public string Name { get; } = "plain";
        public int Number { get; } = 1;
    }

    public class ObjectTypedHolder
    {
        public object Value { get; } = new MarkerInitializer();
    }

    public class MarkerInterfaceHolder
    {
        public IMarker Value { get; } = new MarkerInitializer();
    }

    public class NonInitializerBaseHolder
    {
        public NonInitializerBase Value { get; } = new MarkerInitializer();
    }

    public class InitializerInterfaceHolder
    {
        public IInitializerMarker Value { get; } = new MarkerInitializer();
    }

    public class InitializerTypedBase
    {
        public MarkerInitializer Value { get; } = new();
    }

    public class DerivedHolder : InitializerTypedBase;

    public class DerivedInitializer : InitializerTypedBase, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();

        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class HidingLeaf : DerivedInitializer
    {
        public new MarkerInitializer Value { set { } }
        public MarkerInitializer LeafOwn { get; } = new();
    }

    public class HidingLeafWithoutOwnInitializer : DerivedInitializer
    {
        public new MarkerInitializer Value { set { } }
    }

    private sealed class PrivateLeaf : DerivedInitializer
    {
        public new MarkerInitializer Value { set { } }
    }

    public class PrivateSetterOwner : InitializerTypedBase, IAsyncInitializer
    {
        private new MarkerInitializer Value { set { } }
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class PrivateSetterDescendant : PrivateSetterOwner;

    private sealed class UnregisteredPrivateSetter : DerivedInitializer
    {
        private new MarkerInitializer Value { set { } }
    }

    public class ProtectedSetterOwner : DerivedInitializer
    {
        protected new MarkerInitializer Value { set { } }
    }

    public class ProtectedSetterDescendant : ProtectedSetterOwner
    {
        public MarkerInitializer LeafOwn { get; } = new();
    }

    private class NewSetterMiddle : DerivedInitializer
    {
        public new virtual MarkerInitializer Value { set { } }
    }

    private sealed class OverrideSetterLeaf : NewSetterMiddle
    {
        public override MarkerInitializer Value { set { } }
    }

    public class SignatureMiddle : InitializerHolderWithMixedProperties
    {
        public new IAsyncInitializer Typed => throw new InvalidOperationException();
    }

    public class SignatureLeaf : SignatureMiddle
    {
        public new IAsyncInitializer Typed { set { } }
    }

    public class AlternateMiddle : InitializerTypedBase, IAsyncInitializer
    {
        public new IAsyncInitializer Value => throw new InvalidOperationException();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class AlternateLeaf : AlternateMiddle
    {
        public new IAsyncInitializer Value { set { } }
    }

    public class ProtectedAlternateLeaf : AlternateMiddle
    {
        protected new IAsyncInitializer Value { set { } }
        public MarkerInitializer Own { get; } = new();
    }

    private class ManualParent : InitializerTypedBase, IAsyncInitializer
    {
        public readonly MarkerInitializer Dependency = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class ManualLeaf : ManualParent
    {
        public new MarkerInitializer Value { set { } }
    }

    public class DifferentReturnLeaf : InitializerHolderWithMixedProperties
    {
        public new string Typed => "";
    }

    public class DifferentReturnWithOwnInitializer : DerivedInitializer
    {
        public new string Value => "";
        public MarkerInitializer LeafOwn { get; } = new();
    }

    public class DifferentSetterLeaf : InitializerHolderWithMixedProperties
    {
        public new IAsyncInitializer Typed { set { } }
    }

    public class RefReturnParent
    {
        public ref IAsyncInitializer Child => throw new InvalidOperationException();
        public ref readonly IAsyncInitializer Other => throw new InvalidOperationException();
    }

    public class RefReturnLeaf : RefReturnParent, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class FieldOnlyLeaf : InitializerHolderWithMixedProperties
    {
        public new string Typed = "";
    }

    public class FieldWithOwnInitializer : InitializerTypedBase, IAsyncInitializer
    {
        public new MarkerInitializer Value = new();
        public MarkerInitializer Own { get; } = new();

        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class PrivateHidingInitializer : InitializerTypedBase, IAsyncInitializer
    {
        private new string Value => "";
        public MarkerInitializer Own { get; } = new();

        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class MixedVisibilityBase : InitializerTypedBase
    {
        protected MarkerInitializer Other { get; } = new();
        public MarkerInitializer GetProtectedValue() => Other;
    }

    public class InheritedOnlyInitializer : MixedVisibilityBase, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class StaticHolder
    {
        public static MarkerInitializer Shared { get; } = new();
    }

    public class InitializerHolderWithMixedProperties : IAsyncInitializer
    {
        public MarkerInitializer Typed { get; } = new();
        public object Untyped { get; } = new MarkerInitializer();

        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class InjectedMarkerInterfaceHolder
    {
        [ClassDataSource<MarkerInitializer>]
        public required IMarker Value { get; init; }
    }
}
