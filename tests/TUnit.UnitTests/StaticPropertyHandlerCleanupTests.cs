using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Core.StaticProperties;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class StaticPropertyHandlerCleanupTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Lease_Refreshes_Existing_Ownership(bool nested)
    {
        var service = new ChangingOwnedService();
        var scopes = new DataRowScopeCollection();
        var owner = scopes.Register(new OwnershipScope());
        scopes.RegisterObject(owner, service);
        scopes.CaptureOwnership();
        var secondScopes = new DataRowScopeCollection();
        var secondOwner = secondScopes.Register(new OwnershipScope());
        secondScopes.RegisterObject(secondOwner, service);
        secondScopes.CaptureOwnership();
        var previous = service.Child;
        service.Child = new NestedLeaseFixture();
        object root = nested ? new SharedServiceFixture { Service = service } : service;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(ChangingOwnedService), PropertyName = "SharedChangingService" + nested,
            PropertyType = root.GetType(), InitializerAsync = () => Task.FromResult<object?>(root)
        };
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var handler = CreateInitializingHandler(CreateSession(), tracker);
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, metadata);
            await Assert.That(owner.Owns(service.Child)).IsTrue();
            await Assert.That(secondOwner.Owns(service.Child)).IsTrue();
            await Assert.That(ExternalObjectOwnership.IsOwned(service.Child)).IsTrue();
            await Assert.That(ExternalObjectOwnership.IsOwned(previous)).IsTrue();
            await handler.DisposeStaticPropertiesAsync([], []);
            await Assert.That(service.DisposeCount).IsEqualTo(0);
            await Assert.That(service.Child.DisposeCount).IsEqualTo(0);
            service.Dispose(); // The container remains responsible for its changed graph.
            await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await tracker.DisposeAndClearStaticTrackingAsync();
            GC.KeepAlive(scopes);
            GC.KeepAlive(secondScopes);
        }
    }

    private sealed class ChangingOwnedService : IDisposable, IAsyncInitializer
    {
        public NestedLeaseFixture Child { get; set; } = new();
        public int DisposeCount;
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose() { DisposeCount++; Child.Dispose(); }
    }

    private sealed class SharedServiceFixture
    {
        public required ChangingOwnedService Service { get; init; }
    }

    [Test]
    public async Task Static_Callbacks_Belong_To_Their_Session_Including_Failed_Initialization()
    {
        var first = CreateSession();
        var firstContext = TestSessionContext.GlobalStaticPropertyContext;
        var firstHandler = CreateHandler(first);
        var firstCount = 0;
        firstContext.Events.OnDispose += (_, _) => { firstCount++; return default; };

        var second = CreateSession();
        var secondContext = TestSessionContext.GlobalStaticPropertyContext;
        var secondHandler = CreateHandler(second);
        var secondCount = 0;
        secondContext.Events.OnDispose += (_, _) => { secondCount++; return default; };

        // Cleanup must use the handler's owner even while another session is ambient.
        await firstHandler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await firstHandler.DisposeStaticPropertiesAsync([], []);
        await Assert.That(firstCount).IsEqualTo(1);
        await Assert.That(secondCount).IsEqualTo(0);
        await Assert.That(ReferenceEquals(firstContext, secondContext)).IsFalse();

        await secondHandler.DisposeStaticPropertiesAsync([], []);
        await secondHandler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(secondCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Fixtures_Dispose_Before_Their_Scopes_Even_When_Teardown_Throws(bool throws)
    {
        var session = CreateSession();
        var fixture = new Fixture { Throws = throws };
        var provider = new TrackableObjectGraphProvider(new FixtureDiscoverer(fixture));
        var tracker = new ObjectTracker(provider, GlobalContext.Current.Disposer);
        var handler = new StaticPropertyHandler(null!, tracker, provider, null!, null!, session);
        var current = TestContext.Current!;
        var context = new TestContext(nameof(StaticPropertyHandlerCleanupTests), current.ServiceProvider, current.ClassContext,
            new TestBuilderContext { TestMetadata = current.TestDetails.MethodMetadata }, CancellationToken.None)
        {
            TestDetails = current.TestDetails
        };
        tracker.TrackObjects(context);
        var scopesDisposed = 0;
        session.StaticPropertyContext.Events.OnDispose += (_, _) =>
        {
            fixture.ScopeDisposed = true;
            scopesDisposed++;
            return default;
        };
        var exceptions = new List<Exception>();
        if (throws)
        {
            await Assert.That(() => handler.DisposeStaticPropertiesAsync(exceptions, [fixture])).Throws<AggregateException>();
        }
        else
        {
            await handler.DisposeStaticPropertiesAsync(exceptions, [fixture]);
        }
        await Assert.That(fixture.DisposedWithLiveScope).IsTrue();
        await Assert.That(scopesDisposed).IsEqualTo(1);
        await Assert.That(exceptions.Count).IsEqualTo(throws ? 1 : 0);
    }

    [Test]
    public async Task Property_Metadata_Uses_Explicit_Owner_Events_Without_Method_Metadata()
    {
        var owner = CreateSession();
        var events = owner.StaticPropertyContext.Events;
        var bag = new System.Collections.Concurrent.ConcurrentDictionary<string, object?>();
        CreateSession(); // Another session is ambient while metadata is constructed.
        var property = new PropertyMetadata
        {
            Type = typeof(bool), Name = nameof(Fixture.ScopeDisposed), ReflectionInfo = null!,
            IsStatic = false, Getter = _ => false, ClassMetadata = null!, ContainingTypeMetadata = null!
        };
        var metadata = DataGeneratorMetadataCreator.CreateForPropertyInjection(
            property, null, new ArgumentsAttribute(false), owner.Id, events: events, objectBag: bag);
        await Assert.That(ReferenceEquals(metadata.TestBuilderContext.Current.Events, events)).IsTrue();
        await Assert.That(ReferenceEquals(metadata.TestBuilderContext.Current.StateBag, bag)).IsTrue();
    }

    [Test]
    public async Task Failed_Retired_Getter_Assignment_Releases_The_Static_Dependency()
    {
        var fixture = new PropertyInjectorTests.ThrowingOverride();
        var handler = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ThrowingOverride", PropertyType = fixture.GetType(),
                InitializerAsync = () => Task.FromResult<object?>(fixture)
            })).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failed");
            await Assert.That(fixture.Peek()!.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Peek()!.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Failed_Retired_Getter_Assignment_Releases_The_Child_Before_Its_Dependencies()
    {
        var fixture = new PropertyInjectorTests.RetiredGraphFixture { Throw = true };
        var handler = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ThrowingGraph", PropertyType = fixture.GetType(),
                InitializerAsync = () => Task.FromResult<object?>(fixture)
            })).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await fixture.Assigned.Single().AssertDisposedAsync();
        await Assert.That(fixture.Assigned.Single().ReadFailures).IsGreaterThan(0);
    }

    [Test]
    public async Task Static_Fixture_Uses_The_Private_Provider_On_The_Declaring_Type()
    {
        var fixture = new InheritedProvider();
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "InheritedProvider",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            });
            await Assert.That(fixture.Value).IsEqualTo(42);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
    }

    public class PrivateProvider
    {
        [MethodDataSource(nameof(Create))]
        public int Value { get; set; }
        private static int Create => 42;
    }

    public sealed class InheritedProvider : PrivateProvider;

    [Test]
    public async Task Hidden_Injection_Uses_The_Provider_On_The_Annotated_Declaration()
    {
        var fixture = new ProviderHider();
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ProviderHider",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            });
            await Assert.That(((ProviderBase)fixture).Value).IsEqualTo("base");
            await Assert.That(fixture.Value).IsNull();
            await Assert.That(fixture.ReceiverValue).IsEqualTo(nameof(ProviderHider));
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
    }

    public class ProviderBase
    {
        [MethodDataSource(nameof(Rows))]
        public string? Value { get; set; }
        public static string Rows() => "base";

        [InstanceMethodDataSource(nameof(InstanceRows))]
        public string? ReceiverValue { get; set; }
        public string InstanceRows() => GetType().Name;
    }

    public sealed class ProviderHider : ProviderBase
    {
        public new string? Value { get; set; }
        public new static string Rows() => "derived";
    }

    [Test]
    public async Task Abstract_Base_Can_Use_A_Provider_Declared_Only_On_The_Concrete_Fixture()
    {
        var fixture = new ConcreteProvider();
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ConcreteProvider",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            });
            await Assert.That(fixture.Value).IsEqualTo(49);
            await Assert.That(fixture.FromBase).IsEqualTo(50);
            await Assert.That(fixture.FromField).IsEqualTo(51);
            await Assert.That(fixture.FromVisible).IsEqualTo(52);
            await Assert.That(fixture.FromHidden).IsEqualTo(53);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
    }

    public abstract class AbstractProvider
    {
        [MethodDataSource("Rows")]
        public int Value { get; set; }

        [MethodDataSource(nameof(PrivateValue))]
        public int FromBase { get; set; }
        private static int PrivateValue => 50;

        [MethodDataSource(nameof(PrivateField))]
        public int FromField { get; set; }
        private const int PrivateField = 51;

        [MethodDataSource(nameof(VisibleValue))]
        public int FromVisible { get; set; }
        public static int VisibleValue => 52;

        [MethodDataSource(nameof(HiddenValue))]
        public int FromHidden { get; set; }
        public static int HiddenValue => -1;
    }

    public sealed class ConcreteProvider : AbstractProvider
    {
        public static int Rows() => 49;
        public static int PrivateValue(int ignored) => 0;
        public new static int VisibleValue(int ignored) => 0;
        public new static int[] HiddenValue => [53];
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Write_Only_Injection_Requires_A_Getter_Before_Acquiring_The_Resource(bool nested)
    {
        object root = nested ? new WriteOnlyParent() : new WriteOnlyFixture();
        var handler = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = root.GetType(), PropertyName = "WriteOnly",
                PropertyType = root.GetType(), InitializerAsync = () => Task.FromResult<object?>(root)
            })).Throws<InvalidOperationException>();
            await Assert.That(failure!.ToString()).Contains("WriteOnlyFixture.Resource' requires a getter");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
    }

    public sealed class WriteOnlyParent
    {
        [ClassDataSource<WriteOnlyFixture>]
        public WriteOnlyFixture? Branch { get => null; set { } }
    }

    public sealed class WriteOnlyFixture
    {
        [ClassDataSource<WriteOnlyResource>]
        public WriteOnlyResource Resource { set => throw new InvalidOperationException("Unexpected assignment"); }
    }

    public sealed class WriteOnlyResource : IDisposable
    {
        public WriteOnlyResource() => throw new InvalidOperationException("Unexpected acquisition");
        public void Dispose() { }
    }

    [Test]
    public async Task Static_Discovery_Does_Not_Lose_An_Injected_Base_Getter_Hidden_By_A_Generic()
    {
        var fixture = new ClosedInjectedGetter();
        var graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(graph[1].Count).IsEqualTo(1);
    }

    public class GenericInjectedGetter<T> : InjectedGetterBase, IAsyncInitializer
    {
        public new object? Child { get; set; }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class ClosedInjectedGetter : GenericInjectedGetter<int>;

    [Test]
    [NotInParallel]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Reflection_Static_Scopes_Drain_Without_Handlers_And_After_Failures(bool failFactory, bool throwHandler)
    {
        var session = CreateSession();
        ReflectionScopeSourceAttribute.FailFactory = failFactory;
        ReflectionScopeSourceAttribute.ThrowHandler = throwHandler;
        if (failFactory)
        {
            await Assert.That(() => StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ReflectionScopeFixture)))
                .Throws<InvalidOperationException>();
        }
        else
        {
            await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ReflectionScopeFixture));
        }
        var scope = ReflectionScopeSourceAttribute.LastScope!;
        var handler = CreateHandler(session);
        await Assert.That(scope.DisposeCount).IsEqualTo(0);
        if (throwHandler)
        {
            await Assert.That(() => handler.DisposeStaticPropertiesAsync([], []))
                .Throws<AggregateException>();
        }
        else
        {
            await handler.DisposeStaticPropertiesAsync([], []);
        }
        await handler.DisposeStaticPropertiesAsync([], []);
        await Assert.That(scope.DisposeCount).IsEqualTo(1);
    }

    internal sealed class ReflectionScopeFixture
    {
        [ReflectionScopeSource]
        public static Resource? Resource { get; set; }
    }

    [Test]
    public async Task Closed_Generic_Visits_An_Inherited_Injected_Getter_Once()
    {
        var fixture = new InheritedGenericGetter<int>();
        var graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(graph[1].Count).IsEqualTo(1);
    }

    public class InheritedGenericGetter<T> : InjectedGetterBase, IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    public async Task Closed_Generic_Hider_Does_Not_Replace_The_Injected_Base_Property()
    {
        var fixture = new HidingGenericGetter<int>();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        var injected = ((StoringGetterBase)fixture).Child;
        await Assert.That(injected).IsNotNull();
        await Assert.That(fixture.Child).IsNull();

        var graph = new ObjectGraphDiscoverer().DiscoverNestedObjectGraph(fixture);
        await Assert.That(graph.GetObjectsAtDepth(1).Single()).IsSameReferenceAs(injected);
    }

    public class StoringGetterBase
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer? Child { get; set; }
    }

    public class HidingGenericGetter<T> : StoringGetterBase
    {
        // A writable field hides the name in generated code without introducing another injectable property.
        public new object? Child;
    }

    public class GenericGetterConsumer
    {
        [ClassDataSource<HidingGenericGetter<int>>]
        public HidingGenericGetter<int>? Hider { get; set; }
        [ClassDataSource<InheritedGenericGetter<int>>]
        public InheritedGenericGetter<int>? Value { get; set; }
    }

    [Test]
    public async Task Ordinary_Discovery_Reads_The_Same_Injected_Initializer_Once()
    {
        var fixture = new InheritedInjectedGetter();
        var graph = new ObjectGraphDiscoverer().DiscoverNestedObjectGraph(fixture);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(graph.GetObjectsAtDepth(1).Count()).IsEqualTo(1);
    }

    [Test]
    public async Task Static_Discovery_Reads_The_Same_Injected_Initializer_Once()
    {
        var fixture = new InheritedInjectedGetter();
        var graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(graph[1].Count).IsEqualTo(1);
    }

    public class InjectedGetterBase
    {
        public int Reads;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Child
        {
            get
            {
                Reads++;
                return new();
            }
            set { }
        }
    }

    public class InheritedInjectedGetter : InjectedGetterBase, IAsyncInitializer
    {
        public IAsyncInitializer? Own => null;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    public async Task Static_Discovery_Keeps_Distinct_Getters_With_The_Same_Signature()
    {
        var fixture = new HiddenInjectedGetter();
        var graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(graph[1].Contains(fixture.Child)).IsTrue();

        var selected = new ExternalObjectOwnershipTests.Initializer();
        InitializerPropertyRegistry.Register(typeof(ExplicitStaticGetter),
        [
            new InitializerPropertyInfo
            {
                DeclaringType = typeof(InjectedGetterBase), PropertyName = nameof(InjectedGetterBase.Child),
                PropertyType = typeof(ExternalObjectOwnershipTests.Initializer), GetValue = _ => selected
            }
        ]);
        graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(new ExplicitStaticGetter(), default);
        await Assert.That(graph[1].Contains(selected)).IsTrue();
    }

    public class HiddenInjectedGetter : InjectedGetterBase, IAsyncInitializer
    {
        public new ExternalObjectOwnershipTests.Initializer Child { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class ExplicitStaticGetter : InjectedGetterBase;

    public sealed class ReflectionScopeSourceAttribute : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }
        internal static bool FailFactory;
        internal static bool ThrowHandler;
        internal static ReflectionScope? LastScope;

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            LastScope = new ReflectionScope();
            metadata.TestBuilderContext.Current.Events.GetOrCreateDataRowScopes().Register(LastScope);
            if (ThrowHandler)
                metadata.TestBuilderContext.Current.Events.OnDispose += (_, _) => throw new InvalidOperationException("callback failure");
            yield return () => FailFactory
                ? throw new InvalidOperationException("factory failure")
                : Task.FromResult<object?[]?>([new Resource()]);
            await Task.CompletedTask;
        }
    }

    internal sealed class ReflectionScope : IAsyncDisposable
    {
        internal int DisposeCount;
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            DisposeCount++;
        }
    }

    [Test]
    public async Task Reflection_Static_Properties_Reinitialize_For_The_Next_Session()
    {
        var first = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ReflectionFixture));
        var firstResource = ReflectionFixture.Resource!;
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ReflectionFixture));
        await Assert.That(ReferenceEquals(firstResource, ReflectionFixture.Resource)).IsTrue();

        await CreateHandler(first).DisposeStaticPropertiesAsync([], []);
        await Assert.That(firstResource.Disposed).IsTrue();

        var second = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ReflectionFixture));
        var secondResource = ReflectionFixture.Resource!;
        await Assert.That(ReferenceEquals(firstResource, secondResource)).IsFalse();
        await Assert.That(secondResource.Disposed).IsFalse();
        await CreateHandler(second).DisposeStaticPropertiesAsync([], []);
        await Assert.That(secondResource.Disposed).IsTrue();
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Overlapping_Reflection_Sessions_Keep_Static_Resources_Alive(bool finishFirstSessionFirst)
    {
        var first = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(OverlappingReflectionFixture));
        var resource = OverlappingReflectionFixture.Resource!;

        var second = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(OverlappingReflectionFixture));
        await Assert.That(ReferenceEquals(resource, OverlappingReflectionFixture.Resource)).IsTrue();
        // Repeated discovery in one session must not acquire another claim.
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(OverlappingReflectionFixture));

        var earlier = finishFirstSessionFirst ? first : second;
        var later = finishFirstSessionFirst ? second : first;
        await CreateHandler(earlier).DisposeStaticPropertiesAsync([], []);
        await Assert.That(resource.Disposed).IsFalse();
        await Assert.That(ReferenceEquals(resource, OverlappingReflectionFixture.Resource)).IsTrue();
        await CreateHandler(later).DisposeStaticPropertiesAsync([], []);
        await Assert.That(resource.Disposed).IsTrue();
        await Assert.That(resource.DisposeCount).IsEqualTo(1);

        var next = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(OverlappingReflectionFixture));
        var nextResource = OverlappingReflectionFixture.Resource!;
        await Assert.That(ReferenceEquals(resource, nextResource)).IsFalse();
        await Assert.That(nextResource.Disposed).IsFalse();
        await CreateHandler(next).DisposeStaticPropertiesAsync([], []);
        await Assert.That(nextResource.Disposed).IsTrue();
    }

    [Test]
    [NotInParallel]
    public async Task Failed_Reflection_Initialization_Releases_Its_Claim_And_Allows_A_Fresh_Session()
    {
        FailingReflectionFixture.FailNextAssignment = true;
        var first = CreateSession();
        await Assert.That(() => StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(FailingReflectionFixture)))
            .Throws<InvalidOperationException>();
        var failedResource = FailingReflectionFixture.Resource!;
        await Assert.That(failedResource.Disposed).IsFalse();
        // A repeated discovery in this same session must still report the original failure.
        await Assert.That(() => StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(FailingReflectionFixture)))
            .Throws<InvalidOperationException>();

        // Provider disposal uses this path when initialization fails before scheduling.
        await CreateHandler(first).ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(failedResource.DisposeCount).IsEqualTo(1);
        await CreateHandler(first).ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(failedResource.DisposeCount).IsEqualTo(1);

        var next = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(FailingReflectionFixture));
        var nextResource = FailingReflectionFixture.Resource!;
        await Assert.That(ReferenceEquals(failedResource, nextResource)).IsFalse();
        await Assert.That(nextResource.Disposed).IsFalse();
        await CreateHandler(next).DisposeStaticPropertiesAsync([], []);
        await Assert.That(nextResource.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Throwing_Reflection_Release_Continues_Resource_And_Session_Cleanup()
    {
        var session = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ThrowingReflectionFixture));
        var resource = ThrowingReflectionFixture.Resource!;
        var laterSessionCallback = 0;
        session.StaticPropertyContext.Events.OnDispose += (_, _) => { laterSessionCallback++; return default; };
        var errors = new List<Exception>();
        await Assert.That(() => CreateHandler(session).DisposeStaticPropertiesAsync(errors, []))
            .Throws<AggregateException>();
        await Assert.That(resource.DisposeCount).IsEqualTo(1);
        await Assert.That(laterSessionCallback).IsEqualTo(1);
        await Assert.That(errors.Count).IsEqualTo(1);
        await CreateHandler(session).DisposeStaticPropertiesAsync([], []);
        await Assert.That(resource.DisposeCount).IsEqualTo(1);

        var next = CreateSession();
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ThrowingReflectionFixture));
        await Assert.That(ReferenceEquals(resource, ThrowingReflectionFixture.Resource)).IsFalse();
        await Assert.That(() => CreateHandler(next).DisposeStaticPropertiesAsync([], []))
            .Throws<AggregateException>();
        await Assert.That(ThrowingReflectionFixture.Resource!.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Overlapping_Generated_Sessions_Keep_Fixtures_And_Scopes_Alive(bool finishFirstSessionFirst)
    {
        LeaseFixture? value = null;
        var initializations = 0;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(LeaseFixture), PropertyName = "GeneratedLease", PropertyType = typeof(LeaseFixture),
            InitializerAsync = () =>
            {
                initializations++;
                var resource = value = new LeaseFixture();
                TestSessionContext.GlobalStaticPropertyContext.Events.OnDispose += (_, _) =>
                {
                    resource.ScopeDisposed = true;
                    resource.ScopeDisposeCount++;
                    return default;
                };
                return Task.FromResult<object?>(resource);
            }
        };
        var first = CreateSession();
        var firstTracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var firstHandler = CreateInitializingHandler(first, firstTracker);
        await firstHandler.InitializeStaticPropertiesAsync([metadata], default);
        var resource = value!;
        await Assert.That(ExternalObjectOwnership.IsOwned(resource)).IsFalse();
        var second = CreateSession();
        var secondTracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var secondHandler = CreateInitializingHandler(second, secondTracker);
        await secondHandler.InitializeStaticPropertiesAsync([metadata], default);
        await secondHandler.InitializeStaticPropertiesAsync([metadata], default);
        await Assert.That(initializations).IsEqualTo(1);
        await Assert.That(ReferenceEquals(resource, value)).IsTrue();

        // A session's global tracker sweep must not dispose a fixture leased by another session.
        var provider = new TrackableObjectGraphProvider(new FixtureDiscoverer(resource));
        var tracker = new ObjectTracker(provider, GlobalContext.Current.Disposer);
        var current = TestContext.Current!;
        var context = new TestContext(nameof(StaticPropertyHandlerCleanupTests), current.ServiceProvider, current.ClassContext,
            new TestBuilderContext { TestMetadata = current.TestDetails.MethodMetadata }, CancellationToken.None)
        {
            TestDetails = current.TestDetails
        };
        tracker.TrackObjects(context);
        var earlier = finishFirstSessionFirst ? firstHandler : secondHandler;
        var later = finishFirstSessionFirst ? secondHandler : firstHandler;
        await earlier.DisposeStaticPropertiesAsync([], []);
        await (finishFirstSessionFirst ? firstTracker : secondTracker).DisposeAndClearStaticTrackingAsync();
        await tracker.UntrackObjects(context);
        // Exercise the same sweep operation on these fixtures without touching other tests' trackers.
        await tracker.DisposeUnleasedTrackedObjectAsync(resource);
        await tracker.DisposeUnleasedTrackedObjectAsync(resource.Child);
        await Assert.That(resource.Child.DisposeCount).IsEqualTo(0);
        await Assert.That(resource.Child.InitializeCount).IsEqualTo(1);
        await Assert.That(resource.DisposeCount).IsEqualTo(0);
        await Assert.That(resource.ScopeDisposeCount).IsEqualTo(0);
        await later.DisposeStaticPropertiesAsync([], []);
        await Assert.That(resource.DisposeCount).IsEqualTo(1);
        await Assert.That(resource.DisposedWithLiveScope).IsTrue();
        await Assert.That(resource.DisposedWithLiveChild).IsTrue();
        await Assert.That(resource.Child.DisposeCount).IsEqualTo(1);
        await Assert.That(resource.ScopeDisposeCount).IsEqualTo(1);
        await Assert.That(StaticPropertyRegistry.TryGetInitializedValue(typeof(LeaseFixture), "GeneratedLease", out _)).IsFalse();
        await later.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(resource.DisposeCount).IsEqualTo(1);

        var next = CreateInitializingHandler(CreateSession());
        await next.InitializeStaticPropertiesAsync([metadata], default);
        await Assert.That(initializations).IsEqualTo(2);
        await Assert.That(ReferenceEquals(resource, value)).IsFalse();
        await next.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(value!.DisposeCount).IsEqualTo(1);
        await Assert.That(value.ScopeDisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Generated_Initialization_Failure_And_External_Ownership_Cleanup(bool externallyOwned)
    {
        var resource = new LeaseFixture();
        var scopeDisposals = 0;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(LeaseFixture), PropertyName = "FailedLease", PropertyType = typeof(LeaseFixture),
            InitializerAsync = () =>
            {
                if (externallyOwned)
                {
                    var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                    var owner = scopes.Register(new OwnershipScope());
                    scopes.RegisterObject(owner, resource);
                }
                TestSessionContext.GlobalStaticPropertyContext.Events.OnDispose += (_, _) =>
                {
                    scopeDisposals++;
                    if (externallyOwned) resource.Dispose();
                    return default;
                };
                return Task.FromResult<object?>(resource);
            }
        };
        // Failure after the generated initializer returned must release both fixture and scope.
        var handler = new StaticPropertyHandler(null!, new ObjectTracker(new(), GlobalContext.Current.Disposer), null!,
            new Lazy<PropertyInjector>(() => throw new InvalidOperationException("property injection failed")), null!, CreateSession());
        await Assert.That(() => handler.InitializeStaticPropertiesAsync([metadata], default)).Throws<InvalidOperationException>();
        await Assert.That(() => handler.InitializeStaticPropertiesAsync([metadata], default)).Throws<InvalidOperationException>();
        await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(resource.DisposeCount).IsEqualTo(1);
        await Assert.That(scopeDisposals).IsEqualTo(1);
    }

    [Test]
    public async Task Concurrent_Static_Lease_Acquisition_And_Sweeps_Keep_The_Value_Alive()
    {
        var resource = new LeaseFixture();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackStaticLeaseObject(resource);
        await Task.WhenAll(Enumerable.Range(0, 512).Select(_ => Task.Run(async () =>
        {
            tracker.TrackStaticLeaseObject(resource);
            await tracker.DisposeUnleasedTrackedObjectAsync(resource);
            await tracker.ReleaseStaticLeaseObjectAsync(resource);
        })));
        await Assert.That(resource.DisposeCount).IsEqualTo(0);
        await tracker.ReleaseStaticLeaseObjectAsync(resource);
        await Assert.That(resource.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Sweep_Cannot_Dispose_Nested_Fixture_During_Async_Static_Teardown()
    {
        var resource = new AsyncLeaseFixture();
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(AsyncLeaseFixture), PropertyName = "AsyncLease", PropertyType = typeof(AsyncLeaseFixture),
            InitializerAsync = () => Task.FromResult<object?>(resource)
        };
        var handler = CreateInitializingHandler(CreateSession());
        await handler.InitializeStaticPropertiesAsync([metadata], default);
        var release = handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask();
        await resource.DisposalStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
            await tracker.DisposeUnleasedTrackedObjectAsync(resource);
            await tracker.DisposeUnleasedTrackedObjectAsync(resource.Child);
            await Assert.That(resource.Child.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            resource.FinishDisposal.SetResult();
            await release;
        }
        await Assert.That(resource.DisposedWithLiveChild).IsTrue();
        await Assert.That(resource.Child.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [NotInParallel]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Static_Properties_Sharing_A_Fixture_Retain_Its_Injected_Scope(bool shareNestedFixture, bool teardownThrows)
    {
        var shared = new SharedScopeFixture { TeardownThrows = teardownThrows };
        object firstValue = shareNestedFixture ? new SharedScopeRoot(shared) : shared;
        object secondValue = shareNestedFixture ? new SharedScopeRoot(shared) : shared;
        StaticPropertyMetadata Metadata(string name, object value) => new()
        {
            DeclaringType = typeof(SharedScopeFixture), PropertyName = name, PropertyType = value.GetType(),
            InitializerAsync = () => Task.FromResult<object?>(value)
        };
        var first = CreateInitializingHandler(CreateSession());
        await InitializeWithoutAmbientTestAsync(first, Metadata("SharedFirst", firstValue));
        var service = shared.Service;
        var second = CreateInitializingHandler(CreateSession());
        await InitializeWithoutAmbientTestAsync(second, Metadata("SharedSecond", secondValue));
        await Assert.That(ReferenceEquals(service, shared.Service)).IsTrue();

        await first.DisposeStaticPropertiesAsync([], []);
        await Assert.That(shared.DisposeCount).IsEqualTo(0);
        await Assert.That(service.DisposeCount).IsEqualTo(0);
        if (teardownThrows)
        {
            await Assert.That(() => second.DisposeStaticPropertiesAsync([], [])).Throws<AggregateException>();
        }
        else
        {
            await second.DisposeStaticPropertiesAsync([], []);
        }
        await Assert.That(shared.DisposeCount).IsEqualTo(1);
        await Assert.That(shared.DisposedWithLiveService).IsTrue();
        await Assert.That(service.DisposeCount).IsEqualTo(1);
        await first.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await second.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        await Assert.That(service.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [NotInParallel]
    public async Task Static_Callback_Registration_And_Fallback_Transfers_Share_Synchronization()
    {
        var previous = TestSessionContext.Current;
        TestSessionContext.Current = null;
        var context = TestSessionContext.GlobalStaticPropertyContext;
        var count = 0;
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 512).Select(i => Task.Run(() =>
            {
                if (i % 2 == 0)
                {
                    TestSessionContext.RegisterStaticOnDispose(context, (_, _) => { Interlocked.Increment(ref count); return default; });
                }
                else
                {
                    var source = new TestContextEvents();
                    source.OnDispose += (_, _) => { Interlocked.Increment(ref count); return default; };
                    TestSessionContext.DeferOnDisposeToSessionEnd(source);
                }
            })));
            var errors = new List<Exception>();
            await TUnit.Engine.Services.TestExecution.TestOnDisposeRaiser.RaiseForSessionAsync(context, errors);
            await Assert.That(errors).IsEmpty();
            await Assert.That(count).IsEqualTo(512);
        }
        finally
        {
            TestSessionContext.Current = previous;
        }
    }

    internal sealed class SharedScopeRoot(SharedScopeFixture child) : IDisposable
    {
        [ClassDataSource<SharedScopeFixture>]
        public SharedScopeFixture Child { get; set; } = child;
        public void Dispose() { }
    }

    internal sealed class SharedScopeFixture : IDisposable
    {
        [SharedScope]
        public SharedScopeService Service { get; set; } = null!;
        public int DisposeCount;
        public bool DisposedWithLiveService;
        public bool TeardownThrows;
        public void Dispose()
        {
            DisposedWithLiveService = Service.DisposeCount == 0;
            DisposeCount++;
            if (TeardownThrows) throw new InvalidOperationException("shared fixture teardown failed");
        }
    }

    public sealed class SharedScopeService : IDisposable
    {
        public int DisposeCount;
        public void Dispose() => DisposeCount++;
    }

    public sealed class SharedScopeAttribute : DependencyInjectionDataSourceAttribute<SharedScopeService>
    {
        public override SharedScopeService CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(SharedScopeService scope, Type type) => scope;
    }

    private sealed class AsyncLeaseFixture : IAsyncDisposable
    {
        public NestedLeaseFixture Child { get; } = new();
        public readonly TaskCompletionSource DisposalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource FinishDisposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool DisposedWithLiveChild;
        public async ValueTask DisposeAsync()
        {
            DisposalStarted.SetResult();
            await FinishDisposal.Task;
            DisposedWithLiveChild = Child.DisposeCount == 0;
        }
    }

    private sealed class LeaseFixture : IDisposable
    {
        public NestedLeaseFixture Child { get; } = new();
        public bool ScopeDisposed;
        public int ScopeDisposeCount;
        public int DisposeCount;
        public bool DisposedWithLiveScope;
        public bool DisposedWithLiveChild;
        public void Dispose()
        {
            DisposedWithLiveScope = !ScopeDisposed;
            DisposedWithLiveChild = Child.DisposeCount == 0;
            DisposeCount++;
        }
    }

    private sealed class NestedLeaseFixture : IDisposable, IAsyncInitializer
    {
        public int DisposeCount;
        public int InitializeCount;
        public Task InitializeAsync() { InitializeCount++; return Task.CompletedTask; }
        public void Dispose() { DisposeCount++; }
    }

    private static async Task InitializeWithoutAmbientTestAsync(StaticPropertyHandler handler, StaticPropertyMetadata metadata)
    {
        // Engine static initialization runs before any test is current. Avoid attaching the
        // injected scope to this unit test's OnDispose instead of the static value's context.
        var previous = TestContext.Current;
        var activity = System.Diagnostics.Activity.Current;
        AmbientContexts.SetTestOnly(null);
        System.Diagnostics.Activity.Current = null;
        try { await handler.InitializeStaticPropertiesAsync([metadata], default); }
        finally
        {
            AmbientContexts.SetTestOnly(previous);
            System.Diagnostics.Activity.Current = activity;
        }
    }

    private static StaticPropertyHandler CreateDiscoveryHandler()
    {
        var session = CreateSession();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), session.Id));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), tracker);
        return new StaticPropertyHandler(null!, tracker, null!, injector, new ObjectGraphDiscoveryService(), session);
    }

    private sealed class PassthroughInitializationCallback : IInitializationCallback
    {
        public ValueTask<T> EnsureInitializedAsync<T>(T obj,
            System.Collections.Concurrent.ConcurrentDictionary<string, object?>? objectBag = null,
            MethodMetadata? methodMetadata = null, TestContextEvents? events = null,
            CancellationToken cancellationToken = default) where T : notnull => new(obj);
    }

    private static StaticPropertyHandler CreateInitializingHandler(TestSessionContext session, ObjectTracker? tracker = null)
        => new(null!, tracker ?? new ObjectTracker(new(), GlobalContext.Current.Disposer), null!, new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), session.Id)),
            new ObjectGraphDiscoveryService(), session);

    internal sealed class ThrowingReflectionFixture
    {
        [ResourceSource(ThrowOnDispose = true)]
        public static Resource? Resource { get; set; }
    }

    internal sealed class FailingReflectionFixture
    {
        public static bool FailNextAssignment;
        private static Resource? _resource;

        [ResourceSource]
        public static Resource? Resource
        {
            get => _resource;
            set
            {
                _resource = value;
                if (FailNextAssignment)
                {
                    FailNextAssignment = false;
                    throw new InvalidOperationException("static initialization failed");
                }
            }
        }
    }

    internal sealed class OverlappingReflectionFixture
    {
        [ResourceSource]
        public static Resource? Resource { get; set; }
    }

    internal sealed class ReflectionFixture
    {
        [ResourceSource]
        public static Resource? Resource { get; set; }
    }

    public sealed class Resource
    {
        public bool Disposed { get; set; }
        public int DisposeCount { get; set; }
    }

    public sealed class ResourceSourceAttribute : Attribute, IDataSourceAttribute
    {
        public bool ThrowOnDispose { get; set; }
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }
        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            var resource = new Resource();
            if (ThrowOnDispose)
            {
                metadata.TestBuilderContext.Current.Events.OnDispose += (_, _) =>
                    throw new InvalidOperationException("resource cleanup failed");
            }
            metadata.TestBuilderContext.Current.Events.OnDispose += (_, _) =>
            {
                resource.Disposed = true;
                resource.DisposeCount++;
                return default;
            };
            yield return () => Task.FromResult<object?[]?>([resource]);
            await Task.CompletedTask;
        }
    }

    private static StaticPropertyHandler CreateHandler(TestSessionContext session) => new(null!, null!, null!, null!, null!, session);

    private static TestSessionContext CreateSession() => new(new TestDiscoveryContext(new BeforeTestDiscoveryContext { TestFilter = null }) { TestFilter = null })
    {
        Id = Guid.NewGuid().ToString(), TestFilter = null
    };

    private sealed class Fixture : IDisposable
    {
        public bool Throws { get; init; }
        public bool ScopeDisposed { get; set; }
        public bool DisposedWithLiveScope { get; private set; }
        public void Dispose()
        {
            DisposedWithLiveScope = !ScopeDisposed;
            if (Throws) throw new InvalidOperationException("fixture teardown failed");
        }
    }

    private sealed class FixtureDiscoverer(object fixture) : IObjectGraphDiscoverer
    {
        public SortedList<int, HashSet<object>> DiscoverAndTrackObjects(TestContext context, CancellationToken cancellationToken = default)
        {
            context.TrackedObjects[0] = [fixture];
            return context.TrackedObjects;
        }
        public SortedList<int, HashSet<object>> TrackRootObjects(TestContext context) => context.TrackedObjects;
        public ObjectGraph DiscoverObjectGraph(TestContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ObjectGraph DiscoverNestedObjectGraph(object root, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class OwnershipScope : IDisposable
    {
        public void Dispose() { }
    }
}
