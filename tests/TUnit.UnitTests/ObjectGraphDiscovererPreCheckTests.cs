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
    public async Task SetterOverrideDoesNotExposeInheritedGetter()
    {
        var leaf = new SetterOverrideLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task ProtectedGetterDoesNotExposeHiddenPublicGetter()
    {
        var leaf = new ProtectedGetterLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.Replacement]);
    }

    [Test]
    public async Task ClosedGenericKeepsRestoredPublicGetter()
    {
        var leaf = new ClosedRestoredGetter();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.Child]);
    }

    [Test]
    public async Task PrivateSetterPrecedesProtectedReplacementOnItsOwner()
    {
        var owner = new PrivateSetterOverGetter();
        await AssertParity(owner, expectedMayHaveNested: true, expectedNested: [owner.Own]);
        var leaf = new InheritProtectedReplacement();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.Replacement]);
    }

    [Test]
    public async Task ProtectedReplacementPrecedesAlternateSignature()
    {
        var leaf = new AlternateReplacement();
        // --reflection still loads generated registrations. Only a build without metadata
        // exposes both differently typed properties instead of selecting the first by name.
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: InitializerPropertyRegistry.HasRegistration(typeof(AlternateReplacement))
            ? [leaf.Own, leaf.Replacement]
            : [leaf.Own, leaf.Replacement, ((InitializerTypedBase)leaf).Value]);
    }

    [Test]
    public async Task UnregisteredGetterDoesNotExposeHiddenPublicGetter()
    {
        var leaf = new UnregisteredGetterLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.Replacement]);
    }

    [Test]
    public async Task UnregisteredOverridesRespectGetterAvailability()
    {
        var writeOnly = new UnregisteredSetterOverride();
        await AssertParity(writeOnly, expectedMayHaveNested: true, expectedNested: [writeOnly.Own]);
        var readable = new UnregisteredReadableOverride();
        await AssertParity(readable, expectedMayHaveNested: true, expectedNested: [readable.Own, readable.Child]);
    }

    [Test]
    public async Task PrivateAccessorIsReadableOnlyOnDeclaringType()
    {
        var owner = new PrivateAccessorOwner();
        await AssertParity(owner, expectedMayHaveNested: true, expectedNested: [owner.Own, owner.Replacement]);
        var leaf = new PrivateAccessorLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.LeafOwn]);
    }

    [Test]
    public async Task ReplacementGetterPreservesCancellation()
    {
        InitializerPropertyRegistry.Register(typeof(CancellationParent),
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), GetValue = _ => throw new InvalidOperationException() }
        ], []);
        var discoverer = new ObjectGraphDiscoverer();
        await Assert.That(() => discoverer.DiscoverNestedObjectGraph(new CancellationLeaf()))
            .Throws<OperationCanceledException>().WithMessage("Cancelled by the replacement getter");
    }

    [Test]
    public async Task Override_Of_Obsolete_Getter_Preserves_Cancellation()
    {
        var discoverer = new ObjectGraphDiscoverer();
        await Assert.That(() => discoverer.DiscoverNestedObjectGraph(new CancellationOverride()))
            .Throws<OperationCanceledException>().WithMessage("Cancelled by the override");
        if (InitializerPropertyRegistry.GetProperties(typeof(CancellationOverride)) is { } registered)
        {
            var getter = registered.Single(p => p.PropertyName == nameof(CancellationOverride.Child));
            await Assert.That(() => getter.GetValue(new CancellationOverride()))
                .Throws<OperationCanceledException>().WithMessage("Cancelled by the override");
        }
    }

    [Test]
    public async Task ReadableOverrideRestoresExcludedSignature()
    {
        var leaf = new ReadableAgain();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.Child]);
    }

    [Test]
    public async Task LegacyLeafRegistrationStillHonorsItsOwnSetter()
    {
        var leaf = new LegacyLeaf();
        InitializerPropertyRegistry.Register(typeof(LegacyBase),
        [
            new InitializerPropertyInfo { PropertyName = "Value", PropertyType = typeof(MarkerInitializer), GetValue = _ => throw new InvalidOperationException() }
        ], []);
        InitializerPropertyRegistry.Register(typeof(LegacyLeaf),
        [
            new InitializerPropertyInfo { PropertyName = "Own", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((LegacyLeaf)obj).Own }
        ]);
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task ManualDelegateWinsOverMatchingReadableDeclaration()
    {
        var leaf = new ExplicitChoiceLeaf();
        InitializerPropertyRegistry.Register(typeof(ExplicitChoiceBase),
        [
            new InitializerPropertyInfo { PropertyName = "Value", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((ExplicitChoiceBase)obj).Selection },
            new InitializerPropertyInfo { PropertyName = "Other", PropertyType = typeof(MarkerInitializer), IsFallback = true, GetValue = obj => ((ExplicitChoiceBase)obj).Alternative }
        ]);
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Selection, leaf.Alternative]);
    }

    [Test]
    public async Task SetterAndRestoredGetterPreserveExplicitBaseSelection()
    {
        InitializerPropertyRegistry.Register(typeof(ExplicitVirtualBase),
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), GetValue = obj => ((ExplicitVirtualBase)obj).Selection }
        ]);
        var registered = InitializerPropertyRegistry.HasRegistration(typeof(ExplicitSetter));
        foreach (var fixture in new ExplicitSetter[] { new ExplicitRestoredGetter(), new ExplicitSetter() })
        {
            await AssertParity(fixture, expectedMayHaveNested: true, expectedNested: registered
                ? [fixture.Own, fixture.Selection]
                : [fixture.Selection]);
        }
    }

    [Test]
    public async Task ClosedGenericKeepsNearerGetterWithDifferentSignature()
    {
        var leaf = new ClosedLeaf();
        if (InitializerPropertyRegistry.HasRegistration(typeof(ClosedContainer<int>)))
        {
            // A referenced assembly supplies the root registration but none for the middle type.
            InitializerPropertyRegistry.Register(typeof(ClosedRoot),
            [
                new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), GetValue = obj => ((ClosedRoot)obj).Child }
            ], []);
        }
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, leaf.Child]);
    }

    [Test]
    public async Task ClosedGenericKeepsNearerGetterWhenReferenceOmitsRootSignature()
    {
        // The root's own generator sees the internal getter. The consumer sees the public getters on either side.
        InitializerPropertyRegistry.Register(typeof(InternalRoot),
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), DeclaringType = typeof(InternalRoot), GetValue = obj => ((InternalRoot)obj).Child }
        ], []);
        InitializerPropertyInfo[] copies =
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(MarkerInitializer), DeclaringType = typeof(PublicMiddle), IsFallback = true, GetValue = obj => ((PublicMiddle)obj).Child },
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IInitializerMarker), DeclaringType = typeof(Oldest), IsFallback = true, GetValue = obj => ((Oldest)obj).Child }
        ];
        InitializerPropertyRegistry.Register(typeof(ClosedConsumer<int>), copies, []);
        InitializerPropertyRegistry.Register(typeof(BlockedConsumer<int>), copies, []);
        var fixture = new ClosedConsumer<int>();
        await AssertParity(fixture, expectedMayHaveNested: true, expectedNested: [fixture.Child]);

        // If a second omitted declaration hides the middle getter, keep the registered root over the oldest copy.
        await AssertParity(new BlockedConsumer<int>(), expectedMayHaveNested: true, expectedNested: []);

        // The outer plan omitted the obsolete signature. Its older copy would win any deferred replay.
        InitializerPropertyRegistry.Register(typeof(OuterConsumer<int>), [copies[1]], []);
        await AssertParity(new OuterConsumer<int>(), expectedMayHaveNested: true, expectedNested: []);

        InitializerPropertyRegistry.Register(typeof(RestoringConsumer<int>), copies, []);
        var restored = new RestoringConsumer<int>();
        await AssertParity(restored, expectedMayHaveNested: true, expectedNested: [restored.Child]);
    }

    [Test]
    public async Task ClosedGenericDoesNotPromoteOlderCopyWithMatchingSignature()
    {
        InitializerPropertyRegistry.Register(typeof(EqualRoot),
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), DeclaringType = typeof(EqualRoot), GetValue = obj => ((EqualRoot)obj).Child }
        ], []);
        var same = new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), DeclaringType = typeof(VirtualGetterBase), IsFallback = true, GetValue = obj => ((VirtualGetterBase)obj).Child };
        var other = new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IInitializerMarker), DeclaringType = typeof(OlderCandidate), IsFallback = true, GetValue = obj => ((OlderCandidate)obj).Child };
        var setter = typeof(EarlierSetter).GetProperty("Child", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        InitializerPropertyRegistry.Register(typeof(EqualConsumer<int>), [same], []);
        InitializerPropertyRegistry.Register(typeof(EqualConsumer<byte>), [other, same], [("Child", typeof(IAsyncInitializer), false, setter)]);

        await AssertParity(new EqualConsumer<int>(), expectedMayHaveNested: true, expectedNested: []);
        await AssertParity(new EqualConsumer<byte>(), expectedMayHaveNested: true, expectedNested: []);
    }

    [Test]
    public async Task CopiedGetterHonorsExclusionFromImplementationAssembly()
    {
        // The reference assembly omits LibraryBase's internal setter. The consumer sees
        // the plain getter, but the library's own registration knows it is hidden.
        InitializerPropertyInfo[] copies =
        [
            new InitializerPropertyInfo { PropertyName = "Own", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((ReferenceLeaf)obj).Own },
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), IsFallback = true, GetValue = obj => ((VirtualGetterBase)obj).Child }
        ];
        InitializerPropertyRegistry.Register(typeof(ReferenceLeaf), copies, []);
        InitializerPropertyRegistry.Register(typeof(GenericReferenceLeaf<int>), copies, []);
        InitializerPropertyRegistry.Register(typeof(LibraryBase), [], [("Child", typeof(IAsyncInitializer), false, null)]);
        foreach (var leaf in new ReferenceLeaf[] { new ReferenceLeaf(), new GenericReferenceLeaf<int>() })
            await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own]);
    }

    [Test]
    public async Task CopiedGetterHonorsUnregisteredBaseMembers()
    {
        var leaf = new TrailingLeaf();
        // Neither the plain base nor the intermediate class supplies a registration.
        // The reference assembly exposes only the two throwing public getters.
        InitializerPropertyRegistry.Register(typeof(TrailingLeaf),
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), IsFallback = true, GetValue = obj => ((VirtualGetterBase)obj).Child },
            new InitializerPropertyInfo { PropertyName = "Other", PropertyType = typeof(IAsyncInitializer), IsFallback = true, GetValue = obj => ((TrailingBase)obj).Other }
        ], []);
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Replacement]);
    }

    [Test]
    public async Task NearerImplementationMemberWinsOverCopiedProtectedGetter()
    {
        // The reference assembly exposes the protected getter but omits both internal declarations.
        var inherited = typeof(ProtectedGetterMiddle).GetProperty("Child", BindingFlags.Instance | BindingFlags.NonPublic);
        InitializerPropertyInfo[] copies =
        [
            new InitializerPropertyInfo { PropertyName = "Child", PropertyType = typeof(IAsyncInitializer), DeclaringType = typeof(VirtualGetterBase), IsFallback = true, GetValue = obj => ((VirtualGetterBase)obj).Child }
        ];
        foreach (var type in new[] { typeof(SetterConsumer), typeof(ReaderConsumer), typeof(RegisteredSetterConsumer) })
            InitializerPropertyRegistry.Register(type, copies, [("Child", typeof(IAsyncInitializer), false, inherited)]);
        InitializerPropertyRegistry.Register(typeof(RegisteredSetter), [], [("Child", typeof(IAsyncInitializer), false, null)]);

        await AssertParity(new SetterConsumer(), expectedMayHaveNested: false, expectedNested: []);
        await AssertParity(new RegisteredSetterConsumer(), expectedMayHaveNested: false, expectedNested: []);
        var reader = new ReaderConsumer();
        await AssertParity(reader, expectedMayHaveNested: true, expectedNested: [reader.Child]);
    }

    [Test]
    public async Task CopiedGetterDoesNotDisplaceExplicitBaseSelection()
    {
        InitializerPropertyRegistry.Register(typeof(CopiedGetterBase),
        [
            new InitializerPropertyInfo { PropertyName = "Value", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((CopiedGetterBase)obj).Selection },
            new InitializerPropertyInfo { PropertyName = "Other", PropertyType = typeof(MarkerInitializer), IsFallback = true, GetValue = obj => ((CopiedGetterBase)obj).Alternate }
        ]);
        var leaf = new CopiedGetterLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: InitializerPropertyRegistry.HasRegistration(typeof(CopiedGetterLeaf))
            ? [leaf.Own, leaf.Selection, leaf.Alternate]
            : [leaf.Selection, leaf.Alternate]);
        var closed = new ClosedCopiedGetter();
        await AssertParity(closed, expectedMayHaveNested: true, expectedNested: [closed.Selection, closed.Alternate]);
    }

    [Test]
    public async Task ObsoleteGetterDoesNotPromoteOlderAlternateSignature()
    {
        var middle = new ObsoleteAlternateMiddle();
        var registered = InitializerPropertyRegistry.HasRegistration(typeof(AlternateParent));
        await AssertParity(middle, expectedMayHaveNested: true, expectedNested: registered
            ? [((AlternateParent)middle).Value]
            : [((AlternateParent)middle).Value, ((InitializerTypedBase)middle).Value]);
        var leaf = new ObsoleteAlternateLeaf();
        var preferred = ((AlternateParent)leaf).Value;
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: registered
            ? [leaf.Own, preferred]
            : [leaf.Own, preferred, ((InitializerTypedBase)leaf).Value]);
        var closed = new ClosedObsolete();
        var selected = ((AlternateParent)closed).Value;
        await AssertParity(closed, expectedMayHaveNested: true, expectedNested: registered
            ? [closed.Own, selected]
            : [closed.Own, selected, ((InitializerTypedBase)closed).Value]);
    }

    [Test]
    public async Task ObsoleteGetterKeepsDistinctSignatureWhenAllBasesArePlain()
    {
        var leaf = new PlainAlternateLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, ((InitializerTypedBase)leaf).Value]);
    }

    [Test]
    public async Task InitializerWithoutRegistrationKeepsOlderDistinctSignature()
    {
        var leaf = new BridgeLeaf();
        await Assert.That(InitializerPropertyRegistry.HasRegistration(typeof(InitializerBridge))).IsFalse();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Own, ((InitializerTypedBase)leaf).Value]);
    }

    [Test]
    public async Task ManualLeafDoesNotBypassIntermediateSetter()
    {
        var leaf = new ManualRegisteredLeaf();
        InitializerPropertyRegistry.Register(typeof(ManualRegisteredBase),
        [
            new InitializerPropertyInfo { PropertyName = "Value", PropertyType = typeof(MarkerInitializer), GetValue = _ => throw new InvalidOperationException() },
            new InitializerPropertyInfo { PropertyName = "Own", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((ManualRegisteredBase)obj).Own }
        ], []);
        InitializerPropertyRegistry.Register(typeof(ManualRegisteredLeaf),
        [
            new InitializerPropertyInfo { PropertyName = "Synthetic", PropertyType = typeof(MarkerInitializer), GetValue = obj => ((ManualRegisteredLeaf)obj).Dependency }
        ]);
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.Dependency, leaf.Own]);
    }

    [Test]
    public async Task UnregisteredObsoleteOverrideBlocksInheritedVirtualGetter()
    {
        var unregistered = new PrivateRetiredOverride();
        await AssertParity(unregistered, expectedMayHaveNested: true, expectedNested: [unregistered.Own]);
        var hidden = new HiddenRetiredOverride();
        await AssertParity(hidden, expectedMayHaveNested: true, expectedNested: [hidden.Own]);
    }

    [Test]
    public async Task InheritedObsoleteOverrideAllowsANearerImplementationGetter()
    {
        // The reference assembly contains the retired override but omits the internal getter.
        if (InitializerPropertyRegistry.HasRegistration(typeof(VirtualGetterMiddle)))
        {
            var retired = typeof(PrivateRetiredOverride).GetProperty("Child");
            foreach (var type in new[] { typeof(StillRetiredConsumer), typeof(RestoredConsumer) })
                InitializerPropertyRegistry.Register(type, [], [("Child", typeof(IAsyncInitializer), false, retired)]);
        }

        var blocked = new StillRetiredConsumer();
        await AssertParity(blocked, expectedMayHaveNested: true, expectedNested: [blocked.Own]);
        var restored = new RestoredConsumer();
        await AssertParity(restored, expectedMayHaveNested: true, expectedNested: [restored.Own, restored.Child]);
    }

    [Test]
    public async Task RegisteredObsoleteOverrideBlocksInheritedVirtualGetter()
    {
        var registered = new RegisteredRetiredOverride();
        await AssertParity(registered, expectedMayHaveNested: true, expectedNested: [registered.Own, registered.LeafOwn]);
    }

    [Test]
    public async Task ObsoleteCovariantOverrideBlocksOnlyItsOwnSlot()
    {
        var unregistered = new PrivateCovariantOverride();
        await AssertParity(unregistered, expectedMayHaveNested: true, expectedNested: [unregistered.Own]);
        var registered = new RegisteredCovariantOverride();
        await AssertParity(registered, expectedMayHaveNested: true, expectedNested: [registered.Own, registered.LeafOwn]);
        var hidden = new IndependentCovariantHider();
        await AssertParity(hidden, expectedMayHaveNested: true, expectedNested: [hidden.Own, hidden.Original]);
    }

    [Test]
    public async Task ObsoleteGetterDoesNotRemovePreviouslyRegisteredDependency()
    {
        var leaf = new ObsoleteGetterLeaf();
        await AssertParity(leaf, expectedMayHaveNested: true, expectedNested: [leaf.LeafOwn, leaf.Own, ((InitializerTypedBase)leaf).Value]);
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
        ], []);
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

    public class VirtualGetterBase
    {
        public virtual IAsyncInitializer Child { get => throw new InvalidOperationException(); set { } }
    }

    public class VirtualGetterRoot
    {
        public readonly MarkerInitializer Original = new();
        public virtual IAsyncInitializer Child => Original;
    }

    public class VirtualGetterMiddle : VirtualGetterRoot, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private class PrivateRetiredOverride : VirtualGetterMiddle
    {
        public override IAsyncInitializer Child { [Obsolete("Retired", true)] get => throw new InvalidOperationException(); }
    }

    private sealed class StillRetiredConsumer : PrivateRetiredOverride;

    private class RestoredImplementation : PrivateRetiredOverride
    {
        internal new IAsyncInitializer Child => Original;
    }

    private sealed class RestoredConsumer : RestoredImplementation;

    private sealed class HiddenRetiredOverride : PrivateRetiredOverride
    {
        [Obsolete("Hidden", true)]
        public new IAsyncInitializer? Child => null;
    }

    public sealed class RegisteredRetiredOverride : VirtualGetterMiddle
    {
        [Obsolete("Retired", true)]
        public override IAsyncInitializer Child => throw new InvalidOperationException();
        public MarkerInitializer LeafOwn { get; } = new();
    }

    private sealed class PrivateCovariantOverride : VirtualGetterMiddle
    {
        [Obsolete("Retired", true)]
        public override MarkerInitializer Child => throw new InvalidOperationException();
    }

    public sealed class RegisteredCovariantOverride : VirtualGetterMiddle
    {
        public override MarkerInitializer Child { [Obsolete("Retired", true)] get => throw new InvalidOperationException(); }
        public MarkerInitializer LeafOwn { get; } = new();
    }

    private sealed class IndependentCovariantHider : VirtualGetterMiddle
    {
        [Obsolete("Retired", true)]
        public new MarkerInitializer? Child => null;
    }

    public class SetterOverrideLeaf : VirtualGetterBase, IAsyncInitializer
    {
        public override IAsyncInitializer Child { set => base.Child = value; }
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class ProtectedGetterMiddle : VirtualGetterBase
    {
        public readonly MarkerInitializer Replacement = new();
        protected new IAsyncInitializer Child => Replacement;
    }

    public class ProtectedGetterLeaf : ProtectedGetterMiddle, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class RestoredGetter : ProtectedGetterLeaf
    {
        public new IAsyncInitializer Child { get; } = new MarkerInitializer();
    }

    public class GenericRestoredGetter<T> : RestoredGetter;
    public class ClosedRestoredGetter : GenericRestoredGetter<int>;

    public class PrivateSetterOverGetter : ProtectedGetterMiddle, IAsyncInitializer
    {
        private new IAsyncInitializer Child { set { } }
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class InheritProtectedReplacement : PrivateSetterOverGetter;

    public class AlternateReplacement : AlternateMiddle
    {
        public readonly MarkerInitializer Replacement = new();
        protected new IAsyncInitializer Value => Replacement;
        public MarkerInitializer Own { get; } = new();
    }

    private sealed class UnregisteredGetterLeaf : DerivedInitializer
    {
        public readonly MarkerInitializer Replacement = new();
        private new MarkerInitializer Value => Replacement;
    }

    public class RegisteredVirtualParent : VirtualGetterBase, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class UnregisteredSetterOverride : RegisteredVirtualParent
    {
        public override IAsyncInitializer Child { set => base.Child = value; }
    }

    private sealed class UnregisteredReadableOverride : RegisteredVirtualParent
    {
        public override IAsyncInitializer Child { get; set; } = new MarkerInitializer();
    }

    public class PrivateAccessorOwner : VirtualGetterBase, IAsyncInitializer
    {
        public readonly MarkerInitializer Replacement = new();
        public new IAsyncInitializer Child { private get => Replacement; set { } }
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class PrivateAccessorLeaf : PrivateAccessorOwner
    {
        public MarkerInitializer LeafOwn { get; } = new();
    }

    public class RemovedAccessor
    {
        public virtual IAsyncInitializer Child { [Obsolete("removed", true)] get; set; } = null!;
    }

    public sealed class CancellationOverride : RemovedAccessor, IAsyncInitializer
    {
        public override IAsyncInitializer Child => throw new OperationCanceledException("Cancelled by the override");
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private class CancellationParent : VirtualGetterBase, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class CancellationLeaf : CancellationParent
    {
        public override IAsyncInitializer Child => throw new OperationCanceledException("Cancelled by the replacement getter");
    }

    private sealed class ReadableAgain : SetterOverrideLeaf
    {
        public override IAsyncInitializer Child { get; set; } = new MarkerInitializer();
    }

    private class LegacyBase : InitializerTypedBase, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class LegacyLeaf : LegacyBase
    {
        public new MarkerInitializer Value { set { } }
        public MarkerInitializer Own { get; } = new();
    }

    private class ExplicitChoiceBase : InitializerTypedBase, IAsyncInitializer
    {
        public readonly MarkerInitializer Selection = new();
        public readonly MarkerInitializer Alternative = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class ExplicitChoiceLeaf : ExplicitChoiceBase
    {
        public new MarkerInitializer Value { get; } = new();
        public MarkerInitializer Other { get; } = new();
    }

    public class ExplicitVirtualBase : VirtualGetterBase, IAsyncInitializer
    {
        public readonly MarkerInitializer Selection = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class ExplicitSetter : ExplicitVirtualBase
    {
        public override IAsyncInitializer Child { set => base.Child = value; }
        public MarkerInitializer Own { get; } = new();
    }

    private sealed class ExplicitRestoredGetter : ExplicitSetter
    {
        public override IAsyncInitializer Child { get; set; } = new MarkerInitializer();
    }

    public class ClosedRoot
    {
        public IAsyncInitializer? Child => null;
    }

    public class ClosedMiddle : ClosedRoot
    {
        public new MarkerInitializer Child { get; } = new();
    }

    public class ClosedContainer<T> : ClosedMiddle, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public sealed class ClosedLeaf : ClosedContainer<int>;

    private class Oldest
    {
        public IInitializerMarker Child { get; } = new MarkerInitializer();
    }

    private class InternalRoot : Oldest, IAsyncInitializer
    {
        internal new IAsyncInitializer? Child => null;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private class PublicMiddle : InternalRoot
    {
        public new MarkerInitializer Child { get; } = new();
    }

    private class ClosedConsumer<T> : PublicMiddle;

    private class ObsoleteConsumer : ClosedConsumer<int>
    {
        [Obsolete("Do not emit this getter.", true)]
        public new MarkerInitializer Child => base.Child;
    }

    private sealed class OuterConsumer<T> : ObsoleteConsumer;

    private class HiddenMiddle : PublicMiddle
    {
        internal new MarkerInitializer Child { set { } }
    }

    private sealed class BlockedConsumer<T> : HiddenMiddle;

    private class RestoringMiddle : PublicMiddle
    {
        internal new IAsyncInitializer Child { get; } = new MarkerInitializer();
    }

    private sealed class RestoringConsumer<T> : RestoringMiddle;

    private class OlderCandidate : VirtualGetterBase
    {
        public new IInitializerMarker Child { get; } = new MarkerInitializer();
    }

    private class EarlierSetter : OlderCandidate
    {
        protected new IAsyncInitializer Child { set { } }
    }

    private class EqualRoot : EarlierSetter, IAsyncInitializer
    {
        internal new IAsyncInitializer? Child => null;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class EqualConsumer<T> : EqualRoot;

    private class LibraryBase : VirtualGetterBase, IAsyncInitializer
    {
        internal new IAsyncInitializer Child { set { } }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private class ReferenceLeaf : LibraryBase
    {
        public MarkerInitializer Own { get; } = new();
    }

    private sealed class GenericReferenceLeaf<T> : ReferenceLeaf;

    private class TrailingBase : VirtualGetterBase
    {
        public IAsyncInitializer Other => throw new InvalidOperationException();
    }

    private class TrailingMiddle : TrailingBase
    {
        public readonly MarkerInitializer Replacement = new();
        internal new IAsyncInitializer Child { set { } }
        internal new IAsyncInitializer Other => Replacement;
    }

    private sealed class TrailingLeaf : TrailingMiddle, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private class InternalSetter : ProtectedGetterMiddle
    {
        internal new IAsyncInitializer Child { set { } }
    }

    private class InternalReader : ProtectedGetterMiddle
    {
        internal new IAsyncInitializer Child { get; } = new MarkerInitializer();
    }

    private sealed class SetterConsumer : InternalSetter, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class ReaderConsumer : InternalReader, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private class RegisteredSetter : ProtectedGetterMiddle
    {
        internal new IAsyncInitializer Child { set { } }
    }

    private sealed class RegisteredSetterConsumer : RegisteredSetter, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class CopiedGetterBase : IAsyncInitializer
    {
        public readonly MarkerInitializer Selection = new();
        public readonly MarkerInitializer Alternate = new();
        public MarkerInitializer Value => throw new InvalidOperationException();
        public MarkerInitializer Other => throw new InvalidOperationException();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class GenericCopiedGetter<T> : CopiedGetterBase;

    public sealed class ClosedCopiedGetter : GenericCopiedGetter<int>;

    public class CopiedGetterLeaf : CopiedGetterBase
    {
        public MarkerInitializer Own { get; } = new();
    }

    public class ProtectedAlternateBase : InitializerTypedBase
    {
        protected new MarkerInitializer Value => base.Value;
    }

    public class AlternateParent : ProtectedAlternateBase, IAsyncInitializer
    {
        public new IAsyncInitializer Value { get; } = new MarkerInitializer();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class ObsoleteAlternateMiddle : AlternateParent
    {
        [Obsolete("Do not emit this getter.", true)]
        public new IAsyncInitializer Value => base.Value;
    }

    public class ObsoleteAlternateLeaf : ObsoleteAlternateMiddle
    {
        public MarkerInitializer Own { get; } = new();
    }

    public class GenericObsolete<T> : ObsoleteAlternateMiddle
    {
        public MarkerInitializer Own { get; } = new();
    }

    public sealed class ClosedObsolete : GenericObsolete<int>;

    public class PlainAlternateParent : InitializerTypedBase
    {
        public new IAsyncInitializer? Value => null;
    }

    public class PlainObsoleteMiddle : PlainAlternateParent
    {
        [Obsolete("Do not emit this getter.", true)]
        public new IAsyncInitializer? Value => null;
    }

    public class PlainAlternateLeaf : PlainObsoleteMiddle, IAsyncInitializer
    {
        public MarkerInitializer Own { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class InitializerBridge : PlainAlternateParent, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class BridgeMiddle : InitializerBridge
    {
        [Obsolete("Do not emit this getter.", true)]
        public new IAsyncInitializer? Value => null;
    }

    public class BridgeLeaf : BridgeMiddle
    {
        public MarkerInitializer Own { get; } = new();
    }

    private class ManualRegisteredBase : DerivedInitializer;

    private class ManualRegisteredMiddle : ManualRegisteredBase
    {
        public new MarkerInitializer Value { set { } }
    }

    private sealed class ManualRegisteredLeaf : ManualRegisteredMiddle
    {
        public readonly MarkerInitializer Dependency = new();
    }

    public class ObsoleteGetterMiddle : DerivedInitializer
    {
        [Obsolete("Do not emit this getter.", true)]
        public new MarkerInitializer Value => ((InitializerTypedBase)this).Value;
    }

    public class ObsoleteGetterLeaf : ObsoleteGetterMiddle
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
