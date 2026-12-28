using System.Threading.Tasks.Sources;
using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Core.StaticProperties;
using TUnit.Engine.Services;
using InjectionEdge = TUnit.Core.Discovery.ObjectGraphDiscoverer.StaticPropertyGraph.InjectionEdge;

namespace TUnit.UnitTests;

public class StaticPropertyHandlerCleanupTests
{
    [Test]
    [Arguments(48, false)]
    [Arguments(48, true)]
    [Arguments(49, false)]
    [Arguments(49, true)]
    public async Task Static_Scope_Disposes_Shared_Child_Once_Regardless_Of_Path_Order(int links, bool shortFirst)
    {
        var service = new ChangingOwnedService();
        var parent = new SharedPathNode(service.Child);
        IAsyncInitializer path = parent;
        for (var i = 0; i < links; i++) path = new SharedPathNode(path);
        var root = shortFirst ? new SharedPathNode(parent, path) : new SharedPathNode(path, parent);
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(SharedPathNode), PropertyName = "SharedChild" + links + shortFirst,
            PropertyType = typeof(SharedPathNode),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(service), root);
                return Task.FromResult<object?>(new SharedPathNode(service.Child));
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, metadata);
            await handler.DisposeStaticPropertiesAsync([], []);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }

        await Assert.That(service.DisposeCount).IsEqualTo(1);
        await Assert.That(service.Child.InitializeCount).IsEqualTo(1);
        await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
    }

    public sealed class SharedPathNode(IAsyncInitializer first, IAsyncInitializer? alias = null) : IAsyncInitializer
    {
        public IAsyncInitializer First => first;
        public IAsyncInitializer? Alias => alias;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Captured_Scope_Excludes_Injected_Alias_When_Another_Root_Reaches_The_Depth_Limit(bool injectorFirst)
    {
        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph();
        var injector = new object();
        var alias = new object();
        var child = new object();
        graph.Children[injector] = [(alias, true)];
        graph.Children[alias] = [(child, false)];

        // The injector is also a root. Reaching it first at the cutoff must not hide its injected edge.
        var path = injector;
        for (var i = 0; i < 49; i++)
        {
            var parent = new object();
            graph.Children[parent] = [(path, false)];
            path = parent;
        }
        var root = new object();
        graph.Children[root] = [(path, false), (alias, false)];
        object[] roots = injectorFirst ? [injector, root] : [root, injector];

        var owned = ObjectGraphDiscoverer.DiscoverOwnedObjects(roots, [], retainPartialGraphOnError: true, captured: graph);

        await Assert.That(owned.Contains(injector)).IsTrue();
        await Assert.That(owned.Contains(alias)).IsFalse();
        await Assert.That(owned.Contains(child)).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Lease_Releases_The_Inherited_Child_It_Initialized(bool failParent)
    {
        var root = new StaticInitializer(failParent);
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(StaticInitializer), PropertyName = "InheritedChild" + failParent,
            PropertyType = typeof(StaticInitializer), InitializerAsync = () => Task.FromResult<object?>(root)
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            if (failParent)
                await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            else
                await InitializeWithoutAmbientTestAsync(handler, metadata);
        }
        finally
        {
            if (failParent)
                await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            else
                await handler.DisposeStaticPropertiesAsync([], []);
        }

        var child = (NestedLeaseFixture)root.LastChild!;
        await Assert.That(child.InitializeCount).IsEqualTo(1);
        await Assert.That(child.DisposeCount).IsEqualTo(1);
        await Assert.That(root.Reads).IsEqualTo(1);
        var parent = (StaticParent)((StaticContainer)root.Branch).Parent;
        var shared = (NestedLeaseFixture)root.Direct;
        await Assert.That(parent.InitializedAfterChild).IsTrue();
        await Assert.That(parent.DisposedWithLiveChild).IsTrue();
        await Assert.That(shared.InitializeCount).IsEqualTo(1);
        await Assert.That(shared.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(48)]
    [Arguments(49)]
    public async Task Static_Alias_At_Depth_Limit_Still_Initializes_Child_First(int links)
    {
        var child = new NestedLeaseFixture();
        var parent = new StaticParent(child);
        IAsyncInitializer path = parent;
        for (var i = 0; i < links; i++) path = new ServiceLink(path);
        var root = new ServiceLink(parent) { Alias = path };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(ServiceLink), PropertyName = "DeepAlias" + links,
            PropertyType = typeof(ServiceLink), InitializerAsync = () => Task.FromResult<object?>(root)
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, metadata);
        }
        finally
        {
            await handler.DisposeStaticPropertiesAsync([], []);
        }
        await Assert.That(parent.InitializedAfterChild).IsTrue();
        await Assert.That(parent.DisposedWithLiveChild).IsTrue();
        await Assert.That(child.InitializeCount).IsEqualTo(1);
        await Assert.That(child.DisposeCount).IsEqualTo(1);
    }

    public class PlainStaticBase : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        internal int Reads;
        internal IAsyncInitializer? LastChild;
        public IAsyncInitializer Child
        {
            get
            {
                Reads++;
                return LastChild = new NestedLeaseFixture();
            }
        }
    }

    public class StaticInitializer : PlainStaticBase, IAsyncInitializer
    {
        private readonly bool _failParent;
        public IAsyncInitializer Direct { get; } = new NestedLeaseFixture();
        public IAsyncInitializer Branch { get; }

        public StaticInitializer(bool failParent)
        {
            _failParent = failParent;
            Branch = new StaticContainer(this, new StaticParent((NestedLeaseFixture)Direct));
        }

        public Task InitializeAsync() => _failParent ? throw new InvalidOperationException("Parent failed") : Task.CompletedTask;
    }

    private sealed class StaticContainer(StaticInitializer root, StaticParent parent) : IAsyncInitializer
    {
        public StaticInitializer BackReference => root;
        public StaticParent Parent => parent;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class StaticParent(NestedLeaseFixture child) : IAsyncInitializer, IDisposable
    {
        public NestedLeaseFixture Child => child;
        public bool InitializedAfterChild;
        public bool DisposedWithLiveChild;
        public Task InitializeAsync() { InitializedAfterChild = Child.InitializeCount == 1; return Task.CompletedTask; }
        public void Dispose() => DisposedWithLiveChild = Child.DisposeCount == 0;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Static_Discovery_Releases_Children_Already_Found(bool externallyOwned)
    {
        var fixture = new FailingStaticInitializer();
        var scopes = new DataRowScopeCollection();
        var owner = scopes.Register(new OwnershipScope());
        if (externallyOwned) scopes.RegisterObject(owner, fixture);
        object root = externallyOwned ? new ServiceContainer(fixture) : fixture;
        var service = new HiddenService();
        fixture.Shared = service.Child;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(FailingStaticInitializer), PropertyName = "PartialGraph" + externallyOwned,
            PropertyType = root.GetType(),
            InitializerAsync = () =>
            {
                var localScopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                localScopes.RegisterObject(localScopes.Register(service), service);
                return Task.FromResult<object?>(root);
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Inherited getter failed");
            await Assert.That(StaticPropertyRegistry.TryGetInitializedValue(metadata.DeclaringType, metadata.PropertyName, out _)).IsFalse();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }

        var child = (NestedLeaseFixture)fixture.Children[0];
        await Assert.That(child.InitializeCount).IsEqualTo(0);
        await Assert.That(child.DisposeCount).IsEqualTo(externallyOwned ? 0 : 1);
        await Assert.That(owner.Owns(child)).IsEqualTo(externallyOwned);
        await Assert.That(fixture.Children.Count).IsEqualTo(1);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
        GC.KeepAlive(scopes);
    }

    private sealed class ServiceContainer(FailingStaticInitializer service) : IAsyncInitializer
    {
        public FailingStaticInitializer Service => service;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    [Arguments(false, false, false)]
    [Arguments(true, false, false)]
    [Arguments(false, true, false)]
    [Arguments(false, true, true)]
    public async Task Static_Scope_Claims_Child_Before_Fixture_Getter_Can_Replace_It(bool throws, bool returnService, bool scopedFixture)
    {
        var service = new ReplacingService(throws);
        var fixture = new ReplacingFixture(service, returnService);
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(ReplacingFixture), PropertyName = "Replacing" + throws + returnService + scopedFixture,
            PropertyType = typeof(ReplacingFixture),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                var owner = scopes.Register(service);
                scopes.RegisterObject(owner, service);
                if (scopedFixture) scopes.RegisterObject(owner, fixture);
                return Task.FromResult<object?>(fixture);
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            if (throws)
            {
                var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Service getter failed");
            }
            else
            {
                await InitializeWithoutAmbientTestAsync(handler, metadata);
                await handler.DisposeStaticPropertiesAsync([], []);
            }
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(service.Original.DisposeCount).IsEqualTo(1);
        await Assert.That(service.Original.InitializeCount).IsEqualTo(throws || returnService ? 0 : 1);
        if (!throws)
        {
            await Assert.That(service.Replacement!.InitializeCount).IsEqualTo(returnService ? 1 : 0);
            await Assert.That(service.Replacement.DisposeCount).IsEqualTo(1);
        }
        await Assert.That(service.Reads).IsEqualTo(returnService ? 2 : 1);
        await Assert.That(fixture.Reads).IsEqualTo(throws ? 0 : 1);
    }

    private sealed class ReplacingService(bool throws) : IAsyncInitializer, IDisposable
    {
        internal readonly NestedLeaseFixture Original = new();
        internal NestedLeaseFixture? Replacement;
        internal int Reads;
        public IAsyncInitializer Current
        {
            get
            {
                Reads++;
                if (throws) throw new InvalidOperationException("Service getter failed");
                return Replacement ?? Original;
            }
        }
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose() { Original.Dispose(); Replacement?.Dispose(); }
    }

    private sealed class ReplacingFixture(ReplacingService service, bool returnService)
    {
        internal int Reads;
        public IAsyncInitializer Child
        {
            get
            {
                Reads++;
                service.Replacement = new();
                return returnService ? service : service.Original;
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Scope_Back_Reference_Respects_The_Fixtures_Injected_Subtree(bool failScope)
    {
        var service = new ReplacingService(failScope);
        var fixture = new InjectedSubtreeFixture { AlreadySet = service.Original, UseScopedChild = failScope };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(InjectedSubtreeFixture), PropertyName = "InjectedSubtree" + failScope,
            PropertyType = typeof(InjectedSubtreeFixture),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(new OwnershipScope()), new BackReferenceService(fixture));
                scopes.RegisterObject(scopes.Register(service), service);
                return Task.FromResult<object?>(fixture);
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            if (failScope)
            {
                var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Service getter failed");
            }
            else
            {
                await InitializeWithoutAmbientTestAsync(handler, metadata);
                await handler.DisposeStaticPropertiesAsync([], []);
            }
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Injected.DisposeCount).IsEqualTo(1);
        if (!failScope) await Assert.That(((ExternalObjectOwnershipTests.Initializer)fixture.Injected.Child).DisposeCount).IsEqualTo(1);
        await Assert.That(service.Original.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Scope_Considers_All_Roots_Before_Claiming_An_Injected_Subtree(bool injectorFirst)
    {
        var injector = new InjectedSubtreeFixture { Injected = new() };
        var fixture = new SharedPathNode(injector.Injected);
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(SharedPathNode), PropertyName = "InjectedRoot" + injectorFirst,
            PropertyType = typeof(SharedPathNode),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                var owner = scopes.Register(new OwnershipScope());
                scopes.RegisterObject(owner, injectorFirst ? injector : fixture);
                scopes.RegisterObject(owner, injectorFirst ? fixture : injector);
                return Task.FromResult<object?>(fixture);
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, metadata);
            await handler.DisposeStaticPropertiesAsync([], []);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }

        await Assert.That(injector.Injected.DisposeCount).IsEqualTo(1);
        await Assert.That(((ExternalObjectOwnershipTests.Initializer)injector.Injected.Child).DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, false, false)]
    [Arguments(true, false, false)]
    [Arguments(false, true, false)]
    [Arguments(true, true, false)]
    [Arguments(true, false, true)]
    public async Task Discovery_Initialized_Children_Of_Static_Injections_Are_Released(bool failSetter, bool scoped, bool foreign)
    {
        DiscoveryFixture fixture = scoped ? new ScopedDiscoveryFixture() : new ClassDiscoveryFixture();
        fixture.FailSetter = failSetter;
        if (foreign) fixture.Foreign = new();
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = fixture.GetType(), PropertyName = "Discovery" + failSetter + scoped + foreign,
            PropertyType = fixture.GetType(),
            InitializerAsync = () => Task.FromResult<object?>(fixture)
        };
        var handler = CreateDiscoveryHandler();
        try
        {
            if (failSetter)
            {
                var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failure");
            }
            else
            {
                await InitializeWithoutAmbientTestAsync(handler, metadata);
                await handler.DisposeStaticPropertiesAsync([], []);
            }
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }

        if (fixture.Foreign != null)
        {
            await Assert.That(((DiscoveryChild)fixture.Assigned.Stable).DisposeCount).IsEqualTo(0);
            await fixture.Foreign.CompleteAsync();
        }
        var initialized = fixture.Assigned.Created.Where(child => child.InitializeCount > 0).ToArray();
        await Assert.That(initialized.Length).IsGreaterThan(0);
        foreach (var child in initialized)
            await Assert.That(child.DisposeCount).IsEqualTo(1);
        var stable = (DiscoveryChild)fixture.Assigned.Stable;
        await Assert.That(stable.InitializeCount).IsEqualTo(1);
        await Assert.That(stable.DisposeCount).IsEqualTo(1);
        foreach (var child in initialized)
            await Assert.That(child.DisposedWithLiveLeaf).IsTrue();
        await Assert.That(fixture.Assigned.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Static_Data_Source_Does_Not_Reuse_An_Injected_Dependency_After_Release()
    {
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(SourceConsumer), PropertyName = "Consumer",
            PropertyType = typeof(SourceConsumer), InitializerAsync = () => Task.FromResult<object?>(new SourceConsumer())
        };
        for (var session = 0; session < 2; session++)
        {
            var handler = CreateDiscoveryHandler();
            ExternalObjectOwnershipTests.Initializer client;
            try
            {
                await InitializeWithoutAmbientTestAsync(handler, metadata);
                await Assert.That(StaticPropertyRegistry.TryGetInitializedValue(metadata.DeclaringType, metadata.PropertyName, out var value)).IsTrue();
                client = ((SourceConsumer)value!).Result.Client;
                await Assert.That(client.DisposeCount).IsEqualTo(0);
            }
            finally
            {
                await handler.DisposeStaticPropertiesAsync([], []);
            }
            await Assert.That(client.DisposeCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task Rejected_Discovery_Client_Is_Not_Returned_To_The_Next_Static_Fixture()
    {
        var fixture = new StatefulConsumer { Reject = true };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(StatefulConsumer), PropertyName = "Consumer",
            PropertyType = typeof(StatefulConsumer), InitializerAsync = () => Task.FromResult<object?>(fixture)
        };
        var first = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(first, metadata)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Rejected client");
        }
        finally
        {
            await first.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        var rejected = fixture.Seen;
        await Assert.That(rejected.DisposeCount).IsEqualTo(1);

        fixture = new StatefulConsumer();
        var second = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(second, metadata);
            await Assert.That(ReferenceEquals(fixture.Seen, rejected)).IsFalse();
            await Assert.That(fixture.Seen.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await second.DisposeStaticPropertiesAsync([], []);
        }
        await Assert.That(fixture.Seen.DisposeCount).IsEqualTo(1);
        await Assert.That(rejected.DisposeCount).IsEqualTo(1);
    }

    internal sealed class StatefulConsumer
    {
        internal bool Reject;
        internal DiscoveryChild Seen = null!;
        [StatefulSource]
        public DiscoveryChild? Client
        {
            get => Reject ? null : Seen;
            set
            {
                Seen = value!;
                if (Reject) throw new InvalidOperationException("Rejected client");
            }
        }
    }

    internal sealed class StatefulSourceAttribute : DataSourceGeneratorAttribute<DiscoveryChild>
    {
        private DiscoveryChild? _client;
        protected override IEnumerable<Func<DiscoveryChild>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
        {
            yield return () => _client ??= new DiscoveryChild();
        }
    }

    public sealed class SourceConsumer
    {
        [SourceWithClient]
        public SourceResult Result { get; set; } = null!;
    }

    public sealed class SourceResult(ExternalObjectOwnershipTests.Initializer client)
    {
        internal readonly ExternalObjectOwnershipTests.Initializer Client = client;
    }

    public sealed class SourceWithClientAttribute : DataSourceGeneratorAttribute<SourceResult>
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Client { get; set; } = null!;

        protected override IEnumerable<Func<SourceResult>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
        {
            yield return () => new SourceResult(Client);
        }
    }

    [Test]
    public async Task Discovery_Lease_Does_Not_Retain_An_Unrelated_Scope_Through_Shared_Scalars()
    {
        var scopes = new DataRowScopeCollection();
        var unrelated = new SharedScopeService();
        var owner = scopes.Register(unrelated);
        scopes.RegisterObject(owner, "shared");
        scopes.RegisterObject(owner, typeof(DiscoveryChild));
        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph();
        var discarded = new DiscoveryBranch();
        graph.Children[discarded] = [("shared", true), (typeof(DiscoveryChild), true)];

        var release = scopes.RetainDiscoveryScopes(graph.GetDependencies(discarded));
        try
        {
            await owner.DisposeAsync();
            await Assert.That(unrelated.DisposeCount).IsEqualTo(1);
        }
        finally
        {
            if (release != null) await release();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Discovery_Only_Child_Retains_Only_Its_Own_Scope(bool scoped)
    {
        DiscardedServiceFixture fixture = scoped ? new ScopedDiscard() : new TrackerDiscard();
        var handler = CreateDiscoveryHandler();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
        {
            DeclaringType = fixture.GetType(), PropertyName = "DiscardedService" + scoped,
            PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
        });
        var child = (DiscoveryChild)fixture.Rejected.Stable;
        tracker.TrackStaticLeaseObject(child);
        try
        {
            await handler.DisposeStaticPropertiesAsync([], []);
            await Assert.That(fixture.Unrelated.DisposeCount).IsEqualTo(1);
            await Assert.That(child.DisposeCount).IsEqualTo(0);
            if (scoped) await Assert.That(fixture.Rejected.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await tracker.ReleaseStaticLeaseObjectAsync(child);
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(child.DisposeCount).IsEqualTo(1);
        await Assert.That(fixture.Rejected.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Cancelled_Static_Fixture_Waits_For_Discovery_Scope_Without_Delaying_Unrelated_Scopes()
    {
        var cleanup = new DispatchedFixtureCleanup();
        var handler = CreateDiscoveryHandler(cleanup);
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var resource = new PendingInitializer();
        var fixture = new ScopedDiscard { Pending = resource };
        var unrelatedDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var servicesDisposed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var originalSession = new AsyncLocal<bool>();
        var disposedInOriginalSession = false;
        using var cancellation = new CancellationTokenSource();
        var acquisition = InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
        {
            DeclaringType = typeof(ScopedDiscard), PropertyName = "CancelledDiscard",
            PropertyType = typeof(ScopedDiscard), InitializerAsync = () => Task.FromResult<object?>(fixture)
        }, cancellation.Token);
        try
        {
            await resource.Started.Task.WaitAsync(TimeSpan.FromMinutes(1));
            fixture.Unrelated.OnDispose = () => unrelatedDisposed.SetResult();
            fixture.Rejected.OnDispose = () => disposedInOriginalSession = originalSession.Value;
            var child = (DiscoveryChild)fixture.Rejected.Stable;
            tracker.TrackStaticLeaseObject(child);
            try
            {
                cancellation.Cancel();
                await Assert.That(() => acquisition.WaitAsync(TimeSpan.FromMinutes(1))).Throws<InvalidOperationException>();
                originalSession.Value = true;
                await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
                originalSession.Value = false;
                cleanup.Defer(() =>
                {
                    servicesDisposed.SetResult(fixture.Rejected.DisposeCount);
                    return Task.CompletedTask;
                });
                resource.Finish.SetResult();
                await unrelatedDisposed.Task.WaitAsync(TimeSpan.FromMinutes(1));
                await Assert.That(fixture.Rejected.DisposeCount).IsEqualTo(0);
            }
            finally
            {
                await tracker.ReleaseStaticLeaseObjectAsync(child);
            }
            await Assert.That(await servicesDisposed.Task.WaitAsync(TimeSpan.FromMinutes(1))).IsEqualTo(1);
            await Assert.That(disposedInOriginalSession).IsTrue();
            await Assert.That(child.DisposeCount).IsEqualTo(1);
        }
        finally
        {
            resource.Finish.TrySetResult();
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
    }

    public abstract class DiscardedServiceFixture
    {
        internal DiscoveryBranch Rejected = null!;
        [SharedScope]
        public SharedScopeService Unrelated { get; set; } = null!;
    }

    public sealed class ScopedDiscard : DiscardedServiceFixture
    {
        public IAsyncInitializer? Pending { get; init; }
        [DiscoverySource]
        public DiscoveryBranch? Value { get => null; set => Rejected = value!; }
    }

    public sealed class TrackerDiscard : DiscardedServiceFixture
    {
        [ClassDataSource<DiscoveryBranch>]
        public DiscoveryBranch? Value { get => null; set => Rejected = value!; }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Discovery_Read_Is_Not_Retried_During_Ownership_Recovery(bool onlyInjection)
    {
        var handler = CreateDiscoveryHandler();
        object fixture = onlyInjection ? new SingleFailureFixture() : new DiscoveryFailureFixture();
        HiddenService? service = null;
        ObjectTracker? tracker = null;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = fixture.GetType(), PropertyName = "DiscoveryFailure",
            PropertyType = fixture.GetType(),
            InitializerAsync = () => Task.FromResult<object?>(fixture)
        };
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            var error = failure!.GetBaseException();
            await Assert.That(error.Message).IsEqualTo("Discovery getter failed");
            service = (HiddenService)error.Data["Service"]!;
            tracker = (ObjectTracker)error.Data["Tracker"]!;
            await Assert.That((int)error.Data["Reads"]!).IsEqualTo(1);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            if (tracker != null) await tracker.ReleaseStaticLeaseObjectAsync(service!.Child);
        }
        await Assert.That(service!.Child.DisposeCount).IsEqualTo(1);
    }

    public sealed class SingleFailureFixture
    {
        [DiscoveryFailureSource]
        public HiddenService Service { get; set; } = null!;
    }

    public sealed class DiscoveryFailureFixture
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Existing { get; set; } = new();
        [DiscoveryFailureSource]
        public HiddenService Service { get; set; } = null!;
    }

    public sealed class DiscoveryFailureSourceAttribute : DependencyInjectionDataSourceAttribute<HiddenService>
    {
        public override HiddenService CreateScope(DataGeneratorMetadata metadata)
        {
            var error = new InvalidOperationException("Discovery getter failed");
            var reads = 0;
            var service = new HiddenService { OnRead = () => { error.Data["Reads"] = ++reads; throw error; } };
            var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
            tracker.TrackStaticLeaseObject(service.Child);
            error.Data["Service"] = service;
            error.Data["Tracker"] = tracker;
            return service;
        }
        public override object Create(HiddenService scope, Type type) => scope;
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Failed_Discovery_Only_Leases_Borrowed_Initializers_That_Started(bool failDuringScan)
    {
        var fixture = new BorrowedFailureFixture(failDuringScan);
        var handler = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "BorrowedFailure",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            })).Throws<InvalidOperationException>();
            await Assert.That(failure!.GetBaseException().Message).IsEqualTo(failDuringScan ? "Failed during scan" : "Failed during initialization");
            await Assert.That(fixture.Branch).IsNull();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Source.InitializeCount).IsEqualTo(0);
        await Assert.That(fixture.Source.DisposeCount).IsEqualTo(0);
        await Assert.That(fixture.Source.Child.InitializeCount).IsEqualTo(failDuringScan ? 0 : 1);
        await Assert.That(fixture.Source.Child.DisposeCount).IsEqualTo(failDuringScan ? 0 : 1);
    }

    private sealed class BorrowedFailureFixture(bool failDuringScan)
    {
        internal readonly BorrowedBranch Source = new(failDuringScan);
        [InstanceMethodDataSource(nameof(Create))]
        public BorrowedBranch? Branch { get; set; }
        public BorrowedBranch Create() => Source;
    }

    public sealed class BorrowedBranch(bool failDuringScan) : IAsyncDiscoveryInitializer, IDisposable
    {
        internal int InitializeCount;
        internal int DisposeCount;
        public ThrowingDiscoveryChild Child { get; } = new();
        public IAsyncInitializer? Failure => failDuringScan ? throw new InvalidOperationException("Failed during scan") : null;
        public Task InitializeAsync() { InitializeCount++; return Task.CompletedTask; }
        public void Dispose() => DisposeCount++;
    }

    public sealed class ThrowingDiscoveryChild : IAsyncDiscoveryInitializer, IDisposable
    {
        internal int InitializeCount;
        internal int DisposeCount;
        public Task InitializeAsync()
        {
            InitializeCount++;
            throw new InvalidOperationException("Failed during initialization");
        }
        public void Dispose() => DisposeCount++;
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Discovery_Failure_Releases_Ordinary_Children_Of_Unshared_Class_Data_Only(bool owned)
    {
        object fixture = owned ? new UnsharedFixture() : new BorrowedFixture();
        var handler = CreateDiscoveryHandler();
        FailingDiscovery? branch = null;
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "OrdinaryChild",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            })).Throws<InvalidOperationException>();
            branch = (FailingDiscovery)failure!.GetBaseException().Data["Branch"]!;
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(branch!.Created).IsNotNull();
        await Assert.That(branch.Created!.Initialized).IsFalse();
        await Assert.That(branch.Created.DisposeCount).IsEqualTo(owned ? 1 : 0);
    }

    public sealed class UnsharedFixture
    {
        [ClassDataSource<FailingDiscovery>]
        public FailingDiscovery? Branch { get; set; }
    }

    public sealed class BorrowedFixture
    {
        [MethodDataSource(nameof(Create))]
        public FailingDiscovery? Branch { get; set; }
        public static FailingDiscovery Create() => new();
    }

    public class LazyBase : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        internal OrdinaryChild? Created;
        public OrdinaryChild LazyChild => Created ??= new();
    }

    public sealed class FailingDiscovery : LazyBase, IAsyncDiscoveryInitializer
    {
        public IAsyncInitializer? Optional => null;
        public Task InitializeAsync()
        {
            var error = new InvalidOperationException("Failed before assignment");
            error.Data["Branch"] = this;
            throw error;
        }
    }

    public sealed class OrdinaryChild : IAsyncInitializer, IDisposable
    {
        internal bool Initialized;
        internal int DisposeCount;
        public Task InitializeAsync() { Initialized = true; return Task.CompletedTask; }
        public void Dispose() => DisposeCount++;
    }

    [Test]
    public async Task Discovery_Failure_Before_Outer_Assignment_Releases_The_Nested_Assignment()
    {
        var fixture = new FailingBranchFixture();
        var handler = CreateDiscoveryHandler();
        FailingBranch? branch = null;
        ExternalObjectOwnershipTests.Initializer? child = null;
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "FailingBranch",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            })).Throws<InvalidOperationException>();
            var error = failure!.GetBaseException();
            await Assert.That(error.Message).IsEqualTo("Branch failed");
            branch = (FailingBranch)error.Data["Branch"]!;
            child = (ExternalObjectOwnershipTests.Initializer)error.Data["Child"]!;
            await Assert.That(fixture.Branch).IsNull();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(child!.DisposeCount).IsEqualTo(1);
        await Assert.That(branch!.DisposeCount).IsEqualTo(1);
        await Assert.That(branch.DisposedBeforeChild).IsTrue();
        await Assert.That(branch.Created!.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Discovery_Failure_Before_Assignment_Releases_A_Tracker_Owned_Service()
    {
        var fixture = new NonOwningFixture();
        var handler = CreateDiscoveryHandler();
        NonOwningScope? scope = null;
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "NonOwning",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            })).Throws<InvalidOperationException>();
            var error = failure!.GetBaseException();
            await Assert.That(error.Message).IsEqualTo("Service failed");
            scope = (NonOwningScope)error.Data["Scope"]!;
            await Assert.That(fixture.Service).IsNull();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(scope!.DisposeCount).IsEqualTo(1);
        await Assert.That(scope.Service.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Value_Tracks_The_Actual_Resource_Inside_An_Equal_Wrapper(bool replace)
    {
        var fixture = new WrapperFixture(replace);
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "Wrapper" + replace,
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            });
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(ReferenceEquals(fixture.Input.Inner.Counter, fixture.Resource.Inner.Counter)).IsEqualTo(!replace);
        await Assert.That(fixture.Input.Inner.Counter.DisposeCount).IsEqualTo(1);
        await Assert.That(fixture.Resource.Inner.Counter.DisposeCount).IsEqualTo(1);
    }

    public sealed class WrapperFixture(bool replace)
    {
        internal WrappedValue Input;
        [MethodDataSource(nameof(Create))]
        public WrappedValue Resource
        {
            get;
            set
            {
                Input = value;
                field = replace ? Create() : value;
            }
        }
        public static WrappedValue Create() => new(new(new()));
    }

    public readonly struct WrappedValue(DiscoveryValue inner) : IAsyncDiscoveryInitializer, IDisposable
    {
        internal readonly DiscoveryValue Inner = inner;
        public Task InitializeAsync() => Inner.InitializeAsync();
        public void Dispose() => Inner.Dispose();
    }

    [Test]
    public async Task Repeated_Static_Discovery_Uses_One_Box_Per_Unchanged_Value()
    {
        var fixture = new ValueBranchFixture();
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ValueBranch",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            });
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That((fixture.Branch.Child.Counter.DisposeCount, fixture.Branch.Input.Counter.DisposeCount,
            fixture.Branch.Replacement.Counter.DisposeCount)).IsEqualTo((1, 1, 1));
        await Assert.That(fixture.Branch.Mutable.Counter.DisposeCount).IsEqualTo(1);
        await Assert.That(fixture.Branch.Boxed.Counter.DisposeCount).IsEqualTo(1);
    }

    public sealed class ValueBranchFixture
    {
        [ClassDataSource<ValueBranch>]
        public ValueBranch Branch { get; set; } = null!;
    }

    public sealed class ValueBranch : IAsyncInitializer
    {
        public DiscoveryValue Child { get; } = new(new());
        public MutableDiscoveryValue Mutable { get; } = new();
        internal readonly DiscoveryValue Boxed = new(new());
        public IAsyncInitializer AsInterface => Boxed;
        internal DiscoveryValue Input;
        [ValueSource]
        public DiscoveryValue Replacement
        {
            get;
            set
            {
                Input = value;
                field = new(new());
            }
        }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public struct MutableDiscoveryValue() : IAsyncDiscoveryInitializer, IDisposable
    {
        internal readonly ExternalObjectOwnershipTests.Initializer Counter = new();
        private bool _initialized;
        public Task InitializeAsync()
        {
            _initialized = true;
            return Task.CompletedTask;
        }
        public void Dispose()
        {
            if (_initialized) Counter.Dispose();
        }
    }

    [Test]
    [Arguments("success")]
    [Arguments("replacement")]
    [Arguments("setter")]
    [Arguments("getter")]
    public async Task Static_Disposable_Value_Is_Released_Once_Per_Property(string scenario)
    {
        var fixture = new ValueFixture(scenario);
        var handler = CreateDiscoveryHandler();
        try
        {
            var metadata = new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "Value" + scenario,
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            };
            if (scenario is "success" or "replacement")
                await InitializeWithoutAmbientTestAsync(handler, metadata);
            else
            {
                var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
                await Assert.That(failure!.GetBaseException().Message).IsEqualTo(scenario);
            }
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Service.Counter.DisposeCount).IsEqualTo(1);
        if (scenario != "setter")
        {
            await Assert.That(fixture.Second.Counter.DisposeCount).IsEqualTo(1);
            await Assert.That(fixture.Third.Counter.DisposeCount).IsEqualTo(1);
            await Assert.That(fixture.Input.Counter.DisposeCount).IsEqualTo(1);
            await Assert.That(fixture.Wrapper.Inner.Counter.DisposeCount).IsEqualTo(1);
        }
    }

    public sealed class ValueFixture(string scenario) : IAsyncInitializer
    {
        private DisposableValue _service;

        [ValueSource]
        public DisposableValue Service
        {
            get => _service;
            set
            {
                _service = value;
                if (scenario == "setter") throw new InvalidOperationException("setter");
            }
        }

        [MethodDataSource(typeof(ValueFixture), nameof(CreateSecond))]
        public DisposableValue Second { get; set; }
        public static DisposableValue CreateSecond() => new(new());

        [MethodDataSource(typeof(ValueFixture), nameof(CreateWrapper))]
        public ValueContainer Wrapper { get; set; }
        public static ValueContainer CreateWrapper() => new();

        internal DiscoveryValue Input;
        [ValueSource]
        public DiscoveryValue Third
        {
            get;
            set
            {
                Input = value;
                field = scenario == "replacement" ? new DiscoveryValue(new()) : value;
            }
        }
        public IAsyncInitializer? Child => scenario == "getter" ? throw new InvalidOperationException("getter") : null;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public struct ValueContainer
    {
        [ValueSource]
        public DisposableValue Inner { get; set; }
    }

    public sealed class ValueSourceAttribute : DependencyInjectionDataSourceAttribute<object>
    {
        public override object CreateScope(DataGeneratorMetadata metadata) => new();
        protected override bool ScopeOwnsCreatedObjects(object scope) => false;
        public override object Create(object scope, Type type)
            => type == typeof(DiscoveryValue) ? new DiscoveryValue(new()) : new DisposableValue(new());
    }

    public readonly struct DiscoveryValue(ExternalObjectOwnershipTests.Initializer counter) : IAsyncDiscoveryInitializer, IDisposable
    {
        internal readonly ExternalObjectOwnershipTests.Initializer Counter = counter;
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose() => Counter.Dispose();
        public override bool Equals(object? obj) => obj is DiscoveryValue;
        public override int GetHashCode() => 0;
    }

    public readonly struct DisposableValue(ExternalObjectOwnershipTests.Initializer counter) : IDisposable
    {
        internal readonly ExternalObjectOwnershipTests.Initializer Counter = counter;
        public void Dispose() => Counter.Dispose();
        public override bool Equals(object? obj) => obj is DisposableValue;
        public override int GetHashCode() => 0;
    }

    public sealed class NonOwningFixture
    {
        [NonOwningSource]
        public FailingService? Service { get; set; }
    }

    public sealed class NonOwningSourceAttribute : DependencyInjectionDataSourceAttribute<NonOwningScope>
    {
        public override NonOwningScope CreateScope(DataGeneratorMetadata metadata) => new();
        protected override bool ScopeOwnsCreatedObjects(NonOwningScope scope) => false;
        public override object Create(NonOwningScope scope, Type type) => scope.Service;
    }

    public sealed class NonOwningScope : IDisposable
    {
        internal readonly FailingService Service;
        internal int DisposeCount;
        public NonOwningScope() => Service = new FailingService(this);
        public void Dispose() => DisposeCount++;
    }

    public class FailingServiceBase(NonOwningScope scope) : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        public IAsyncInitializer Child
        {
            get
            {
                var error = new InvalidOperationException("Service failed");
                error.Data["Scope"] = scope;
                throw error;
            }
        }
    }

    public sealed class FailingService(NonOwningScope scope) : FailingServiceBase(scope), IAsyncInitializer, IDisposable
    {
        internal int DisposeCount;
        public IAsyncInitializer? Optional => null;
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose() => DisposeCount++;
    }

    public sealed class FailingBranchFixture
    {
        [ClassDataSource<FailingBranch>]
        public FailingBranch? Branch { get; set; }
    }

    public class FailingBranchBase : LazyBase
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Child { get; set; } = null!;
        public IAsyncInitializer Failure
        {
            get
            {
                var error = new InvalidOperationException("Branch failed");
                error.Data["Branch"] = this;
                error.Data["Child"] = Child;
                throw error;
            }
        }
    }

    public sealed class FailingBranch : FailingBranchBase, IAsyncInitializer, IDisposable
    {
        internal int DisposeCount;
        internal bool DisposedBeforeChild;
        public IAsyncInitializer? Optional => null;
        public void Dispose()
        {
            DisposeCount++;
            DisposedBeforeChild = Child.DisposeCount == 0 && Created?.DisposeCount == 0;
        }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public abstract class DiscoveryFixture
    {
        internal bool FailSetter;
        internal DataRowScopeCollection? Foreign;
        internal DiscoveryBranch Assigned = null!;
        protected void Assign(DiscoveryBranch value)
        {
            Assigned = value;
            if (Foreign != null) Foreign.RegisterObject(Foreign.Register(new DiscoveryScope { Service = value }), value);
            if (FailSetter) throw new InvalidOperationException("Setter failure");
        }
    }

    public sealed class ClassDiscoveryFixture : DiscoveryFixture
    {
        [ClassDataSource<DiscoveryBranch>]
        public DiscoveryBranch Value { get => Assigned; set => Assign(value); }
    }

    public sealed class ScopedDiscoveryFixture : DiscoveryFixture
    {
        [DiscoverySource]
        public DiscoveryBranch Value { get => Assigned; set => Assign(value); }
    }

    public sealed class DiscoverySourceAttribute : DependencyInjectionDataSourceAttribute<DiscoveryScope>
    {
        public override DiscoveryScope CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(DiscoveryScope scope, Type type) => scope.Service;
    }

    public sealed class DiscoveryScope : IDisposable
    {
        internal DiscoveryBranch Service { get; init; } = new();
        public void Dispose()
        {
            Service.Dispose();
            foreach (var child in Service.Created) child.Dispose();
            ((DiscoveryChild)Service.Stable).Dispose();
        }
    }

    public class DiscoveryBase : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        internal readonly List<DiscoveryChild> Created = [];
        public IAsyncInitializer Stable { get; } = new DiscoveryChild();
        public IAsyncInitializer Child
        {
            get
            {
                var child = new DiscoveryChild { Leaf = Stable };
                Created.Add(child);
                return child;
            }
        }
    }

    public sealed class DiscoveryBranch : DiscoveryBase, IAsyncDiscoveryInitializer, IDisposable
    {
        public IAsyncInitializer? Optional => null;
        internal int DisposeCount;
        internal Action? OnDispose;
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose()
        {
            DisposeCount++;
            OnDispose?.Invoke();
        }
    }

    internal sealed class DiscoveryChild : IAsyncDiscoveryInitializer, IDisposable
    {
        public IAsyncInitializer? Leaf { get; set; }
        public bool DisposedWithLiveLeaf;
        public int InitializeCount;
        public int DisposeCount;
        public Task InitializeAsync() { InitializeCount++; return Task.CompletedTask; }
        public void Dispose()
        {
            DisposedWithLiveLeaf = Leaf is not DiscoveryChild leaf || leaf.DisposeCount == 0;
            DisposeCount++;
        }
    }

    public class InjectedSubtreeFixture : IAsyncInitializer
    {
        internal bool UseScopedChild;
        private InjectedBranch _injected = null!;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public IAsyncInitializer AlreadySet { get; set; } = null!;
        [ClassDataSource<InjectedBranch>]
        public InjectedBranch Injected
        {
            get => _injected;
            set
            {
                _injected = value;
                value.Child = UseScopedChild ? AlreadySet : new ExternalObjectOwnershipTests.Initializer();
            }
        }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class InjectedBranch : ExternalObjectOwnershipTests.Initializer
    {
        public IAsyncInitializer Child { get; set; } = null!;
    }

    private sealed class BackReferenceService(InjectedSubtreeFixture fixture) : IAsyncInitializer
    {
        public IAsyncInitializer Parent => fixture;
        public IAsyncInitializer Alias => fixture.Injected;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Scope_Discovery_Precedes_Fixture_Metadata_Failure(bool cancelAfterFailure)
    {
        var unrelated = new FailingStaticInitializer();
        using var cancellation = new CancellationTokenSource();
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(NonDisposableRoot), PropertyName = "NonDisposable" + cancelAfterFailure,
            PropertyType = typeof(NonDisposableRoot),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(new OwnershipScope()), unrelated);
                if (cancelAfterFailure)
                {
                    var service = new HiddenService { OnRead = cancellation.Cancel };
                    scopes.RegisterObject(scopes.Register(service), service);
                }
                return Task.FromResult<object?>(new NonDisposableRoot());
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Inherited getter failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(unrelated.Reads).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Nondisposable_Fixture_Preserves_Scope_Ownership_For_Another_Tracker(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var service = new HiddenService();
        if (cancel) service.OnRead = cancellation.Cancel;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(NonDisposableRoot), PropertyName = "OtherTracker" + cancel,
            PropertyType = typeof(NonDisposableRoot),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(service), service);
                return Task.FromResult<object?>(new NonDisposableRoot());
            }
        };
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackStaticLeaseObject(service.Child);
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token)).Throws<InvalidOperationException>();
            if (cancel)
                await Assert.That(failure?.GetBaseException()).IsTypeOf<OperationCanceledException>();
            else
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Failed to inspect hidden service");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await tracker.ReleaseStaticLeaseObjectAsync(service.Child);
        }

        await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments("before")]
    [Arguments("getter")]
    [Arguments("other scope")]
    public async Task Interrupted_Scoped_Fixture_Protects_Its_Unread_Child(string failurePoint)
    {
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        var service = new HiddenService { OnRead = () => { reads++; if (failurePoint == "getter") cancellation.Cancel(); } };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(HiddenService), PropertyName = "ScopedRoot" + failurePoint,
            PropertyType = typeof(HiddenService),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(service), service);
                if (failurePoint == "before") cancellation.Cancel();
                if (failurePoint == "other scope")
                    scopes.RegisterObject(scopes.Register(new OwnershipScope()), new NonDisposableRoot());
                return Task.FromResult<object?>(service);
            }
        };
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackStaticLeaseObject(service.Child);
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var token = failurePoint == "other scope" ? CancellationToken.None : cancellation.Token;
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata, token)).Throws<InvalidOperationException>();
            if (failurePoint == "other scope")
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Failed to inspect hidden service");
            else
                await Assert.That(failure?.GetBaseException()).IsTypeOf<OperationCanceledException>();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await tracker.ReleaseStaticLeaseObjectAsync(service.Child);
        }
        await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
        await Assert.That(reads).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Earlier_Scope_Protects_Its_Child_During_The_Next_Scope_Getter(bool returnFirst)
    {
        var first = new HiddenService();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackStaticLeaseObject(first.Child);
        Task? release = null;
        var second = new HiddenService { OnRead = () => release ??= tracker.ReleaseStaticLeaseObjectAsync(first.Child).AsTask() };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(HiddenService), PropertyName = "EarlierScope" + returnFirst,
            PropertyType = typeof(object),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(first), first);
                scopes.RegisterObject(scopes.Register(second), second);
                return Task.FromResult<object?>(returnFirst ? first : new object());
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, metadata);
            await release!.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(first.Child.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(first.Child.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, false, false)]
    [Arguments(false, true, false)]
    [Arguments(true, false, false)]
    [Arguments(true, true, false)]
    [Arguments(false, false, true)]
    public async Task Releasing_A_Scope_Child_During_Fixture_Discovery_Does_Not_Dispose_It(bool late, bool fail, bool failRelease)
    {
        var service = new HiddenService();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        if (!late) tracker.TrackStaticLeaseObject(service.Child);
        Task? release = null;
        var fixture = new ReleasingFixture(() =>
        {
            if (late) tracker.TrackStaticLeaseObject(service.Child);
            release = tracker.ReleaseStaticLeaseObjectAsync(service.Child,
                failRelease ? () => throw new InvalidOperationException("Other registration failed") : null).AsTask();
            if (fail) throw new InvalidOperationException("Fixture getter failed");
        }, () => failRelease ? Task.CompletedTask : release!.WaitAsync(TimeSpan.FromSeconds(10)));
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(ReleasingFixture), PropertyName = "Release" + late + fail + failRelease,
            PropertyType = typeof(ReleasingFixture),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(service), service);
                return Task.FromResult<object?>(fixture);
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            if (fail)
            {
                var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Fixture getter failed");
            }
            else await InitializeWithoutAmbientTestAsync(handler, metadata);
            if (failRelease)
            {
                var failure = await Assert.That(() => release!).Throws<AggregateException>();
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Other registration failed");
            }
            else await release!;
            await Assert.That(fixture.Initialized).IsEqualTo(!fail);
            await Assert.That(service.Child.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Overlapping_Snapshots_Defer_Only_An_Actual_Last_Release(bool reverse, bool parentOnly)
    {
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var parent = new LeaseFixture();
        var untouched = new ExternalObjectOwnershipTests.Initializer();
        ObjectTracker.ScopeSnapshotHold Protect()
        {
            var hold = new ObjectTracker.ScopeSnapshotHold();
            if (!parentOnly)
            {
                hold.Protect(parent.Child);
                hold.Protect(parent.Child);
            }
            hold.Protect(parent);
            hold.Protect(untouched);
            return hold;
        }
        var callbacks = "";
        using var first = Protect();
        tracker.TrackStaticLeaseObject(parent);
        tracker.TrackStaticLeaseObject(parent.Child);
        async Task ReleaseInOrderAsync()
        {
            await tracker.ReleaseStaticLeaseObjectAsync(parent, () => { callbacks += "P"; return default; });
            await tracker.ReleaseStaticLeaseObjectAsync(parent.Child, () => { callbacks += "C"; return default; });
        }
        var release = ReleaseInOrderAsync();
        using var second = Protect();

        (reverse ? second : first).Dispose();
        await Assert.That(release.IsCompleted).IsFalse();
        await Assert.That(parent.DisposeCount).IsEqualTo(0);
        await Assert.That(parent.Child.DisposeCount).IsEqualTo(0);
        await Assert.That(callbacks).IsEqualTo("");
        (reverse ? first : second).Dispose();
        await release.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(parent.DisposeCount).IsEqualTo(1);
        await Assert.That(parent.DisposedWithLiveChild).IsTrue();
        await Assert.That(parent.Child.DisposeCount).IsEqualTo(1);
        await Assert.That(callbacks).IsEqualTo("PC");
        await Assert.That(untouched.DisposeCount).IsEqualTo(0);
    }

    [Test]
    public async Task Waiting_Release_Uses_Ownership_After_Injection_Exclusions()
    {
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var parent = new LeaseFixture();
        var scopes = new DataRowScopeCollection();
        scopes.RegisterObject(scopes.Register(parent), parent);
        scopes.CaptureOwnership();
        await Assert.That(ExternalObjectOwnership.IsOwned(parent.Child)).IsTrue();

        using var hold = new ObjectTracker.ScopeSnapshotHold();
        hold.Protect(parent.Child);
        tracker.TrackStaticLeaseObject(parent.Child);
        var release = tracker.ReleaseStaticLeaseObjectAsync(parent.Child).AsTask();
        await Assert.That(release.IsCompleted).IsFalse();
        scopes.CaptureOwnership([parent.Child]);
        hold.Dispose();
        await release.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(parent.Child.DisposeCount).IsEqualTo(1);
        GC.KeepAlive(scopes);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Replacement_Child_Is_Protected_During_The_Fixture_Walk(bool foreign)
    {
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        Task? release = null;
        var child = new ReleasingChild(item => release ??= tracker.ReleaseStaticLeaseObjectAsync(item).AsTask());
        tracker.TrackStaticLeaseObject(child);
        var scope = new HiddenService { Parent = child };
        var service = new ServiceLink(scope.Child);
        var scopes = foreign ? new DataRowScopeCollection() : null;
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = typeof(ReplacingRoot), PropertyName = "Replacement" + foreign,
                PropertyType = typeof(ReplacingRoot),
                InitializerAsync = () =>
                {
                    var owners = scopes ?? TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                    owners.RegisterObject(owners.Register(scope), service);
                    if (foreign) owners.CaptureOwnership();
                    return Task.FromResult<object?>(new ReplacingRoot(service, child));
                }
            });
            await release!.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(child.InitializedWhileAlive).IsTrue();
            await Assert.That(child.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            if (scopes != null) await scopes.CompleteAsync();
        }
        await Assert.That(child.DisposeCount).IsEqualTo(1);
    }

    private sealed class ReplacingRoot(ServiceLink service, ReleasingChild replacement)
    {
        public IAsyncInitializer Service
        {
            get
            {
                service.Service = replacement;
                return service;
            }
        }
    }

    [Test]
    public async Task Discovery_Protects_A_Child_Before_Reading_Its_Own_Getters()
    {
        var fixture = new ReleasingDiscoveryFixture();
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ReleasingDiscovery",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            });
            await fixture.Branch.Release!.WaitAsync(TimeSpan.FromSeconds(10));
            await fixture.Branch.OrdinaryRelease!.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(((ReleasingChild)fixture.Branch.Child).InitializedWhileAlive).IsTrue();
            await Assert.That(((ReleasingChild)fixture.Branch.Ordinary).InitializedWhileAlive).IsTrue();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(((ReleasingChild)fixture.Branch.Child).DisposeCount).IsEqualTo(1);
        await Assert.That(((ReleasingChild)fixture.Branch.Ordinary).DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Discovery_Protects_A_Scoped_Child_First_Leased_During_Initialization()
    {
        var fixture = new LateLeaseFixture();
        var handler = CreateDiscoveryHandler();
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "LateLease",
                PropertyType = fixture.GetType(), InitializerAsync = () => Task.FromResult<object?>(fixture)
            }).WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(((ReleasingChild)fixture.Service.Child).InitializedWhileAlive).IsTrue();
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(((ReleasingChild)fixture.Service.Child).DisposeCount).IsEqualTo(1);
    }

    public sealed class LateLeaseFixture
    {
        [LateLeaseSource]
        public LateLeaseService Service { get; set; } = null!;
    }

    public sealed class LateLeaseSourceAttribute : DependencyInjectionDataSourceAttribute<LateLeaseService>
    {
        public override LateLeaseService CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(LateLeaseService scope, Type type) => scope;
    }

    public sealed class LateLeaseService : IAsyncDiscoveryInitializer, IDisposable
    {
        public IAsyncInitializer Child { get; } = new ReleasingChild(_ => { });
        public async Task InitializeAsync()
        {
            var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
            tracker.TrackStaticLeaseObject(Child);
            await tracker.ReleaseStaticLeaseObjectAsync(Child);
        }
        public void Dispose() => ((IDisposable)Child).Dispose();
    }

    public sealed class ReleasingDiscoveryFixture
    {
        [ClassDataSource<ReleasingDiscoveryBranch>]
        public ReleasingDiscoveryBranch Branch { get; set; } = null!;
    }

    public class ReleasingDiscoveryBase : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        internal Task? Release;
        internal Task? OrdinaryRelease;
        public IAsyncInitializer Child { get; }
        public IAsyncInitializer Ordinary { get; }
        protected ReleasingDiscoveryBase()
        {
            var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
            Child = new EarlyChild(item => Release ??= tracker.ReleaseStaticLeaseObjectAsync(item).AsTask());
            Ordinary = new ReleasingChild(item => OrdinaryRelease ??= tracker.ReleaseStaticLeaseObjectAsync(item).AsTask());
            tracker.TrackStaticLeaseObject(Child);
            tracker.TrackStaticLeaseObject(Ordinary);
        }
    }

    public sealed class ReleasingDiscoveryBranch : ReleasingDiscoveryBase, IAsyncDiscoveryInitializer
    {
        public IAsyncInitializer? Optional => null;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class EarlyChild(Action<ReleasingChild> release) : ReleasingChild(release), IAsyncDiscoveryInitializer;

    private class ReleasingChild(Action<ReleasingChild> release) : IAsyncInitializer, IDisposable
    {
        public int DisposeCount;
        public bool InitializedWhileAlive;
        public IAsyncInitializer? Nested
        {
            get
            {
                release(this);
                return null;
            }
        }

        public Task InitializeAsync()
        {
            InitializedWhileAlive = DisposeCount == 0;
            return Task.CompletedTask;
        }

        public void Dispose() => DisposeCount++;
    }

    private sealed class ReleasingFixture(Action release, Func<Task> waitForRelease) : IAsyncInitializer
    {
        public bool Initialized;

        public async Task InitializeAsync()
        {
            // Ownership must be published before an initializer can await the other session.
            await waitForRelease();
            Initialized = true;
        }

        public IAsyncInitializer? Child
        {
            get
            {
                release();
                return null;
            }
        }
    }

    private sealed class NonDisposableRoot : IAsyncInitializer
    {
        public IAsyncInitializer Child { get; } = new InvalidMetadataChild();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    [Arguments("fixture")]
    [Arguments("cancel")]
    [Arguments("visit")]
    [Arguments("service")]
    [Arguments("setter")]
    [Arguments("scope")]
    public async Task Static_Discovery_Does_Not_Dispose_The_Child_Of_A_Hidden_Injected_Service_Twice(string failurePoint)
    {
        using var cancellation = new CancellationTokenSource();
        var root = new HiddenServiceRoot { FailurePoint = failurePoint, Cancellation = cancellation };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(HiddenServiceRoot), PropertyName = "HiddenService" + failurePoint,
            PropertyType = typeof(HiddenServiceRoot), InitializerAsync = () => Task.FromResult<object?>(root)
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token)).Throws<InvalidOperationException>();
            if (failurePoint is "cancel" or "visit" or "setter" or "service")
                await Assert.That(failure?.GetBaseException()).IsTypeOf<OperationCanceledException>();
            else
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo(failurePoint == "fixture" ? "Inherited getter failed" : "Failed to inspect hidden service");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(root.ScopeDisposals).IsEqualTo(1);
        await Assert.That(root.DisposeCount).IsEqualTo(1);
        await Assert.That(root.Child.DisposeCount).IsEqualTo(1);
        await Assert.That(root.Reads).IsEqualTo(failurePoint is "fixture" or "cancel" ? 1 : 0);
        if (failurePoint == "service") await Assert.That(root.ServiceReads).IsEqualTo(1);
    }

    public class HiddenServiceBase : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        internal string FailurePoint = null!;
        internal CancellationTokenSource Cancellation = null!;
        public int Reads;
        public IAsyncInitializer? Inherited
        {
            get
            {
                Reads++;
                if (FailurePoint == "fixture") throw new InvalidOperationException("Inherited getter failed");
                if (FailurePoint == "cancel") Cancellation.Cancel();
                Cancellation.Token.ThrowIfCancellationRequested();
                return null;
            }
        }
    }

    public class HiddenServiceRoot : HiddenServiceBase, IAsyncInitializer, IDisposable
    {
        public int ScopeDisposals;
        public int ServiceReads;
        public int DisposeCount;
        public void Dispose() => DisposeCount++;
        private HiddenService? _resolved;
        public ExternalObjectOwnershipTests.Initializer Child { get; private set; } = null!;
        public IAsyncInitializer? CancelledVisit
        {
            get
            {
                if (FailurePoint == "service") return _resolved;
                if (FailurePoint != "visit") return null;
                Cancellation.Cancel();
                return _resolved;
            }
        }
        [HiddenServiceSource]
        public HiddenService? Service
        {
            get => null;
            set
            {
                _resolved = value!;
                Child = _resolved.Child = new();
                _resolved.Disposed = () => ScopeDisposals++;
                if (FailurePoint == "scope") _resolved.Other = new InvalidMetadataChild();
                if (FailurePoint == "service")
                    _resolved.OnRead = () => { ServiceReads++; Cancellation.Cancel(); };
                if (FailurePoint == "setter")
                {
                    _resolved.Parent = this;
                    Cancellation.Cancel();
                }
            }
        }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public sealed class HiddenService : IDisposable, IAsyncInitializer
    {
        public Action? Disposed;
        public Action? OnRead;
        public IAsyncInitializer? First
        {
            get
            {
                OnRead?.Invoke();
                return null;
            }
        }
        public ExternalObjectOwnershipTests.Initializer Child { get; set; } = new();
        public IAsyncInitializer? Parent { get; set; }
        public IAsyncInitializer? Other { get; set; }
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose()
        {
            Child.Dispose();
            (Parent as IDisposable)?.Dispose();
            Disposed?.Invoke();
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Failed_Static_Injection_Releases_Assignments_And_Preserves_The_First_Error(bool scoped, bool nested)
    {
        var fixture = new FailingInjectionFixture();
        object root = nested ? new NestedInjectionFixture { Child = fixture } : fixture;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = root.GetType(), PropertyName = "Injection" + scoped + nested,
            PropertyType = root.GetType(),
            InitializerAsync = () =>
            {
                if (scoped)
                {
                    var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                    fixture.Service = new HiddenService { Other = new InvalidMetadataChild() };
                    var owner = scopes.Register(fixture.Service);
                    scopes.RegisterObject(owner, fixture.Service);
                    scopes.RegisterObject(owner, fixture);
                    scopes.RegisterObject(owner, new SharedPathNode(fixture.Existing));
                }
                return Task.FromResult<object?>(root);
            }
        };
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var handler = CreateInitializingHandler(CreateSession(), tracker);
        tracker.TrackStaticLeaseObject(fixture.Existing);
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Post-assignment read failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await tracker.ReleaseStaticLeaseObjectAsync(fixture.Existing);
        }

        await Assert.That(fixture.Assigned!.DisposeCount).IsEqualTo(1);
        await Assert.That(fixture.Existing.DisposeCount).IsEqualTo(1);
        if (scoped) await Assert.That(fixture.FailedReads).IsEqualTo(1);
    }

    [Test]
    public async Task Assignment_Recovery_Orders_Leases_Through_Unleased_Parents_And_Ignores_Unrelated_Sources()
    {
        var root = new object();
        var parent = new object();
        var existing = new object();
        var child = new object();
        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph();
        var order = graph.RecoverAssignments(root, new(ReferenceEqualityComparer.Instance)
        {
            [existing] = [(child, InjectionEdge.Assigned)],
            [parent] = [(existing, InjectionEdge.Read)],
            [root] = [(child, InjectionEdge.Assigned), (parent, InjectionEdge.Assigned), (parent, InjectionEdge.Read)],
            [new object()] = [(new object(), InjectionEdge.Assigned)]
        });

        await Assert.That(graph.Levels[1].SetEquals([parent, child])).IsTrue();
        await Assert.That(order.Single(x => x.Value.Contains(parent)).Key).IsLessThan(order.Single(x => x.Value.Contains(child)).Key);

        var leases = new List<object> { root, child, parent };
        graph.OrderDiscoveryLeases(root, leases);
        await Assert.That(leases.IndexOf(parent)).IsLessThan(leases.IndexOf(child));
    }

    [Test]
    public async Task Merging_Concurrent_Discovery_Captures_Does_Not_Modify_Either_Input()
    {
        var shared = new object();
        var first = new ObjectGraphDiscoverer.StaticPropertyGraph();
        var second = new ObjectGraphDiscoverer.StaticPropertyGraph();
        first.Children[shared] = [(new object(), false)];
        second.Children[shared] = [(new object(), true)];
        var combined = new ObjectGraphDiscoverer.StaticPropertyGraph();
        combined.IncludeScopeOwnership(first);
        combined.IncludeScopeOwnership(second);

        await Assert.That(combined.Children[shared].Count).IsEqualTo(2);
        await Assert.That(first.Children[shared].Count).IsEqualTo(1);
        await Assert.That(second.Children[shared].Count).IsEqualTo(1);
    }

    [Test]
    public async Task Scope_Recovery_Does_Not_Repeat_A_First_Failing_Nested_Getter()
    {
        var fixture = new FirstReadFailure();
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(FirstReadParent), PropertyName = "FirstRead",
            PropertyType = typeof(FirstReadParent),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                scopes.RegisterObject(scopes.Register(new OwnershipScope()), fixture);
                return Task.FromResult<object?>(new FirstReadParent { Child = fixture });
            }
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("First read failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.FailedReads).IsEqualTo(1);
    }

    public sealed class FirstReadParent
    {
        [ClassDataSource<FirstReadFailure>]
        public required FirstReadFailure Child { get; set; }
    }

    public sealed class FirstReadFailure
    {
        internal int FailedReads;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Value
        {
            get { FailedReads++; throw new InvalidOperationException("First read failed"); }
            set { }
        }
    }

    public sealed class NestedInjectionFixture
    {
        [ClassDataSource<FailingInjectionFixture>]
        public required FailingInjectionFixture Child { get; set; }
    }

    public sealed class FailingInjectionFixture
    {
        internal HiddenService? Service;
        internal ExternalObjectOwnershipTests.Initializer? Assigned;
        internal int FailedReads;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer? Value
        {
            get
            {
                if (Assigned == null) return null;
                FailedReads++;
                throw new InvalidOperationException("Post-assignment read failed");
            }
            set
            {
                Assigned = value;
                if (Service != null) Service.Child = value!;
            }
        }

        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Existing { get; set; } = new();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Static_Discovery_Respects_A_Prepopulated_Injected_Alias(bool cancelDuringScopeScan)
    {
        using var cancellation = new CancellationTokenSource();
        var child = new ExternalObjectOwnershipTests.Initializer();
        object fixture = cancelDuringScopeScan
            ? new ExternalObjectOwnershipTests.InjectedHolder { Injected = child }
            : new InjectedSubtreeFixture { AlreadySet = child, UseScopedChild = true };
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = fixture.GetType(), PropertyName = "Prepopulated" + cancelDuringScopeScan,
            PropertyType = fixture.GetType(),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                var owner = scopes.Register(new OwnershipScope());
                scopes.RegisterObject(owner, fixture);
                scopes.RegisterObject(owner, cancelDuringScopeScan
                    ? new HiddenService { Child = child, OnRead = cancellation.Cancel }
                    : new SharedPathNode(child, new InvalidMetadataChild()));
                return Task.FromResult<object?>(fixture);
            }
        };
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var handler = CreateInitializingHandler(CreateSession(), tracker);
        tracker.TrackStaticLeaseObject(child);
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token)).Throws<InvalidOperationException>();
            if (cancelDuringScopeScan)
                await Assert.That(failure?.GetBaseException()).IsTypeOf<OperationCanceledException>();
            else
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Failed to inspect hidden service");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await tracker.ReleaseStaticLeaseObjectAsync(child);
        }

        await Assert.That(child.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, false, false)]
    [Arguments(true, false, false)]
    [Arguments(true, true, false)]
    [Arguments(false, false, true)]
    public async Task Failed_Static_Discovery_Respects_Ownership_Of_A_Discarded_Assignment(bool scoped, bool alreadyRegistered, bool cancelDuringScopeScan)
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new DiscardingFixture();
        var service = new HiddenService();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        ExternalObjectOwnershipTests.Initializer? assigned = null;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(DiscardingFixture), PropertyName = "Discarded" + scoped + alreadyRegistered + cancelDuringScopeScan,
            PropertyType = typeof(DiscardingFixture),
            InitializerAsync = () =>
            {
                var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                var owner = scopes.Register(service);
                scopes.RegisterObject(owner, service);
                fixture.OnAssignment = item =>
                {
                    assigned = item;
                    if (scoped) service.Child = item;
                    if (alreadyRegistered) scopes.CaptureOwnership();
                    scopes.RegisterObject(owner, fixture);
                    if (scoped) tracker.TrackStaticLeaseObject(item);
                    if (cancelDuringScopeScan) service.OnRead = cancellation.Cancel;
                    else service.Other = new InvalidMetadataChild();
                };
                return Task.FromResult<object?>(fixture);
            }
        };
        var handler = CreateInitializingHandler(CreateSession(), tracker);
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token)).Throws<InvalidOperationException>();
            if (cancelDuringScopeScan)
                await Assert.That(failure?.GetBaseException()).IsTypeOf<OperationCanceledException>();
            else
                await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Failed to inspect hidden service");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            if (scoped && assigned != null) await tracker.ReleaseStaticLeaseObjectAsync(assigned);
        }

        await Assert.That(assigned!.DisposeCount).IsEqualTo(1);
        await Assert.That(service.Child.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, "direct")]
    [Arguments(true, "direct")]
    [Arguments(true, "none")]
    [Arguments(true, "child")]
    [Arguments(true, "leaf")]
    [Arguments(true, "ordinary")]
    [Arguments(true, "unrelated")]
    [Arguments(true, "replacement")]
    public async Task Failed_Sibling_Injection_Respects_The_Value_Retained_By_A_Successful_Setter(bool retain, string alias)
    {
        var fixture = new SiblingFailure { Retain = retain, AliasKind = alias };
        var nested = alias is not ("direct" or "none");
        var handler = nested ? CreateDiscoveryHandler() : CreateInitializingHandler(CreateSession());
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        if (alias == "replacement")
        {
            fixture.Replacement = new SiblingValue();
            tracker.TrackStaticLeaseObject(fixture.Replacement);
        }
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = typeof(SiblingFailure), PropertyName = "SiblingFailure" + retain + alias,
                PropertyType = typeof(SiblingFailure),
                InitializerAsync = () =>
                {
                    var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                    scopes.RegisterObject(scopes.Register(fixture), fixture);
                    return Task.FromResult<object?>(fixture);
                }
            })).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Sibling failed");
        }
        finally
        {
            try
            {
                if (fixture.Replacement != null) await tracker.ReleaseStaticLeaseObjectAsync(fixture.Replacement);
            }
            finally
            {
                await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            }
        }
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(fixture.Assigned.DisposeCount).IsEqualTo(1);
        if (fixture.Replacement != null) await Assert.That(fixture.Replacement.DisposeCount).IsEqualTo(1);
        if (nested)
        {
            await Assert.That(fixture.Assigned.Child.DisposeCount).IsEqualTo(1);
            await Assert.That(fixture.Assigned.Middle.Injected.DisposeCount).IsEqualTo(1);
        }
        await Assert.That(fixture.PostAssignmentReads).IsEqualTo(alias is "direct" or "child" or "leaf" or "replacement" ? 1 : 0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Setter_Respects_The_Injected_Value_Visible_Through_An_Alias(bool retain)
    {
        var fixture = new ThrowingSetter(retain);
        var handler = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "ThrowingSetter" + retain, PropertyType = fixture.GetType(),
                InitializerAsync = () =>
                {
                    var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                    scopes.RegisterObject(scopes.Register(fixture), fixture);
                    return Task.FromResult<object?>(fixture);
                }
            })).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Assigned.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task Retired_Getter_Does_Not_Transfer_A_Failed_Assignment_To_The_Scope()
    {
        var fixture = new FailedAssignment();
        var handler = CreateDiscoveryHandler();
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = fixture.GetType(), PropertyName = "FailedAssignment", PropertyType = fixture.GetType(),
                InitializerAsync = () =>
                {
                    var scopes = TestSessionContext.GlobalStaticPropertyContext.Events.GetOrCreateDataRowScopes();
                    scopes.RegisterObject(scopes.Register(fixture), fixture);
                    return Task.FromResult<object?>(fixture);
                }
            })).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Assigned.DisposeCount).IsEqualTo(1);
    }

    public class FailedAssignmentBase : IDisposable
    {
        internal SiblingValue Assigned = null!;
        public IAsyncInitializer? Alias => Assigned;

        [ClassDataSource<SiblingValue>]
        public virtual SiblingValue? Value { get; set; }
        public void Dispose() { }
    }

    public sealed class FailedAssignment : FailedAssignmentBase
    {
        public override SiblingValue? Value
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException("Retired getter was invoked");
            set
            {
                Assigned = value!;
                throw new InvalidOperationException("Setter failed");
            }
        }
    }

    public sealed class ThrowingSetter(bool retain) : IDisposable
    {
        internal SiblingValue Assigned = null!;
        public IAsyncInitializer? Alias => Assigned;
        [ClassDataSource<SiblingValue>]
        public SiblingValue? Value
        {
            get => retain ? Assigned : null;
            set
            {
                Assigned = value!;
                throw new InvalidOperationException("Setter failed");
            }
        }

        public void Dispose()
        {
            if (!retain) Assigned.Dispose();
        }
    }

    public class SiblingValue : ExternalObjectOwnershipTests.Initializer;

    public sealed class SiblingBranch : SiblingValue
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Child { get; set; } = null!;
        public ExternalObjectOwnershipTests.InjectedHolder Middle { get; } = new() { Injected = new DiscoveryLeaf() };
    }

    public sealed class DiscoveryLeaf : ExternalObjectOwnershipTests.Initializer, IAsyncDiscoveryInitializer;

    public sealed class SiblingFailure : IDisposable
    {
        internal bool Retain;
        internal string AliasKind = null!;
        internal int PostAssignmentReads;
        internal int Reads;
        internal SiblingBranch Assigned = null!;
        internal SiblingValue? Replacement;
        [ClassDataSource<SiblingBranch>]
        public SiblingValue? Value
        {
            get
            {
                if (Assigned == null) return null;
                PostAssignmentReads++;
                return Retain ? Replacement ?? Assigned : null;
            }
            set => Assigned = (SiblingBranch)value!;
        }

        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Other
        {
            get
            {
                Reads++;
                throw new InvalidOperationException("Sibling failed");
            }
            set { }
        }

        public IAsyncInitializer? Alias => AliasKind switch
        {
            "direct" => Assigned,
            "child" => Assigned.Child,
            "leaf" => Assigned.Middle.Injected,
            "ordinary" => Assigned.Middle,
            "replacement" => Replacement,
            _ => null
        };
        public void Dispose()
        {
            if (!Retain) Assigned.Dispose();
        }
    }

    public sealed class DiscardingFixture
    {
        internal Action<ExternalObjectOwnershipTests.Initializer> OnAssignment = null!;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer? Value
        {
            get => null;
            set => OnAssignment(value!);
        }
    }

    [Test]
    public async Task Live_Ownership_Reports_The_Nested_Failure_Before_Reading_Later_Getters()
    {
        var root = new LiveFailureRoot();

        await Assert.That(() => ObjectGraphDiscoverer.DiscoverOwnedObjects([root], [])).Throws<DataSourceException>();

        await Assert.That(root.First.Reads).IsEqualTo(1);
        await Assert.That(root.Reads).IsEqualTo(0);
    }

    public sealed class LiveFailureRoot : ThrowingStaticBase
    {
        [ClassDataSource<FailingStaticInitializer>]
        public FailingStaticInitializer First { get; set; } = new();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Factory_Ownership_Keeps_Siblings_Of_A_Child_With_Invalid_Metadata(bool replay)
    {
        var child = new ExternalObjectOwnershipTests.Initializer();
        var root = new SharedPathNode(new InvalidMetadataChild(), new SharedPathNode(child));
        var path = root;
        if (replay)
            for (var i = 0; i < 49; i++) path = new SharedPathNode(path);
        object[] roots = replay ? [path, new SharedPathNode(root)] : [root];

        var owned = ObjectGraphDiscoverer.DiscoverOwnedObjects(roots, [], retainPartialGraphOnError: true);

        await Assert.That(owned.Contains(child)).IsTrue();
    }

    private sealed class InvalidMetadataChild : IAsyncInitializer
    {
        [InvalidMetadata]
        public string? Value { get; set; }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class InvalidMetadataAttribute : Attribute
    {
        public InvalidMetadataAttribute() => throw new InvalidOperationException("Failed to inspect hidden service");
    }

    public sealed class HiddenServiceSourceAttribute : DependencyInjectionDataSourceAttribute<HiddenService>
    {
        public override HiddenService CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(HiddenService scope, Type type) => scope;
    }

    [Test]
    public async Task Static_Discovery_Does_Not_Retry_A_Failing_Injected_Getter_As_An_Initializer()
    {
        var fixture = new ThrowingInjectedGetter();
        var discoverer = new ObjectGraphDiscoverer();
        var root = new InjectedAliasRoot(fixture);
        var graph = new ObjectGraphDiscoverer.StaticPropertyGraph();
        var failure = await Assert.That(() => discoverer.DiscoverStaticPropertyTrackableObjects(root, default, graph)).Throws<Exception>();
        await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Injected getter failed");
        await Assert.That(fixture.Reads).IsEqualTo(1);
        var scopes = new DataRowScopeCollection();
        var owner = scopes.Register(new OwnershipScope());
        scopes.RegisterObject(owner, root);
        owner.CaptureOwnershipFor(root, [], retainPartialGraphOnError: true, captured: graph);
        await Assert.That(owner.Owns(root.First)).IsFalse();
        GC.KeepAlive(scopes);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Injected_Getter_Retains_Unread_Service_Child_For_Ownership_Only(bool useOverride)
    {
        var fixture = useOverride ? new OverriddenInjectedGetter() : new ThrowingInjectedGetter();
        var scopes = new DataRowScopeCollection();
        var owner = scopes.Register(new OwnershipScope());
        scopes.RegisterObject(owner, fixture);
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(InjectedAliasRoot), PropertyName = "InjectedFailure" + useOverride,
            PropertyType = typeof(InjectedAliasRoot), InitializerAsync = () => Task.FromResult<object?>(new InjectedAliasRoot(fixture))
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Injected getter failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(fixture.Owned.DisposeCount).IsEqualTo(0);
        await Assert.That(owner.Owns(fixture.Owned)).IsTrue();
        await Assert.That(fixture.Later.DisposeCount).IsEqualTo(1);
        GC.KeepAlive(scopes);
    }

    public class InjectedAliasRoot(ThrowingInjectedGetter fixture)
    {
        public ExternalObjectOwnershipTests.Initializer First => fixture.Later;
        public ExternalObjectOwnershipTests.Initializer Shared => fixture.Owned;
        public ThrowingInjectedGetter Second => fixture;
    }

    public class ThrowingInjectedGetter : IAsyncInitializer
    {
        public int Reads;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public virtual ExternalObjectOwnershipTests.Initializer Child
        {
            get
            {
                Reads++;
                throw new InvalidOperationException("Injected getter failed");
            }
            set { }
        }
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Later { get; set; } = new();
        public ExternalObjectOwnershipTests.Initializer Owned { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class OverriddenInjectedGetter : ThrowingInjectedGetter
    {
        public override ExternalObjectOwnershipTests.Initializer Child
        {
            get => base.Child;
            set => base.Child = value;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Static_Discovery_Respects_A_Later_Injected_Alias(bool nested)
    {
        var fixture = new AliasedStaticInitializer();
        if (!nested) fixture.Later = new() { Injected = fixture.First };
        object root = nested ? new AliasedStaticRoot(fixture) : fixture;
        var scopes = new DataRowScopeCollection();
        var owner = scopes.Register(new OwnershipScope());
        scopes.RegisterObject(owner, root);
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(AliasedStaticInitializer), PropertyName = "AliasedChild" + nested,
            PropertyType = root.GetType(), InitializerAsync = () => Task.FromResult<object?>(root)
        };
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Inherited getter failed");
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }

        await Assert.That(fixture.First.DisposeCount).IsEqualTo(1);
        await Assert.That(owner.Owns(fixture.First)).IsFalse();
        await Assert.That(fixture.Reads).IsEqualTo(1);
        GC.KeepAlive(scopes);
    }

    public class AliasedStaticRoot(AliasedStaticInitializer fixture)
    {
        public AliasedStaticInitializer First => fixture;
        public ExternalObjectOwnershipTests.InjectedHolder Later { get; } = new() { Injected = fixture.First };
    }

    public class AliasedStaticInitializer : ThrowingStaticBase, IAsyncInitializer
    {
        public ExternalObjectOwnershipTests.Initializer First { get; } = new();
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class ThrowingStaticBase : IAsyncInitializer
    {
        Task IAsyncInitializer.InitializeAsync() => Task.CompletedTask;
        public int Reads;
        public IAsyncInitializer Inherited
        {
            get
            {
                Reads++;
                throw new InvalidOperationException("Inherited getter failed");
            }
        }
        public ExternalObjectOwnershipTests.InjectedHolder? Later { get; set; }
    }

    public class FailingStaticInitializer : ThrowingStaticBase, IAsyncInitializer
    {
        internal readonly List<IAsyncInitializer> Children = [];
        public IAsyncInitializer? Shared { get; set; }
        public IAsyncInitializer Own
        {
            get
            {
                var child = new NestedLeaseFixture();
                Children.Add(child);
                return child;
            }
        }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Static_Lease_Waits_For_Cancelled_Initialization_Before_Disposal(bool nested)
    {
        var resource = new PendingInitializer();
        object root = nested ? new PendingParent(resource) : resource;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(PendingInitializer), PropertyName = "Pending" + nested,
            PropertyType = root.GetType(), InitializerAsync = () => Task.FromResult<object?>(root)
        };
        var handler = CreateInitializingHandler(CreateSession());
        using var cancellation = new CancellationTokenSource();
        var acquisition = InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token);
        Task? cleanup = null;
        try
        {
            await resource.Started.Task.WaitAsync(TimeSpan.FromMinutes(1));
            cancellation.Cancel();
            await Assert.That(() => acquisition.WaitAsync(TimeSpan.FromMinutes(1))).Throws<InvalidOperationException>();
            cleanup = handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask();
            await cleanup.WaitAsync(TimeSpan.FromMinutes(1));
            await Assert.That(resource.DisposeCount).IsEqualTo(0);

            var other = CreateInitializingHandler(CreateSession());
            var replacement = new object();
            var registration = new StaticPropertyMetadata
            {
                DeclaringType = metadata.DeclaringType, PropertyName = metadata.PropertyName,
                PropertyType = typeof(object), InitializerAsync = () => Task.FromResult<object?>(replacement)
            };
            try
            {
                await InitializeWithoutAmbientTestAsync(other, registration);
                resource.Finish.TrySetResult();
                await resource.Disposed.Task.WaitAsync(TimeSpan.FromMinutes(1));
                await Assert.That(StaticPropertyRegistry.TryGetInitializedValue(metadata.DeclaringType, metadata.PropertyName, out var current)).IsTrue();
                await Assert.That(ReferenceEquals(current, replacement)).IsTrue();
            }
            finally
            {
                await other.DisposeStaticPropertiesAsync([], []);
            }
        }
        finally
        {
            resource.Finish.TrySetResult();
            await (cleanup ?? handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask());
        }
        await Assert.That(resource.DisposedAfterInitialization).IsTrue();
    }

    [Test]
    public async Task Initializer_Cancellation_Without_Session_Cancellation_Keeps_Inline_Cleanup()
    {
        var handler = CreateInitializingHandler(CreateSession());
        var resource = new PendingInitializer();
        resource.Finish.SetCanceled();
        var scope = new AsyncLeaseFixture();
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(PendingInitializer), PropertyName = "SelfCancelled",
            PropertyType = typeof(PendingInitializer), InitializerAsync = () =>
            {
                TestSessionContext.GlobalStaticPropertyContext.Events.OnDispose += (_, _) => scope.DisposeAsync();
                return Task.FromResult<object?>(resource);
            }
        };
        var failure = await Assert.That(() => InitializeWithoutAmbientTestAsync(handler, metadata)).Throws<InvalidOperationException>();
        await Assert.That(failure?.GetBaseException() is OperationCanceledException).IsTrue();
        var release = handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask();
        try
        {
            await scope.DisposalStarted.Task.WaitAsync(TimeSpan.FromMinutes(1));
            await Assert.That(release.IsCompleted).IsFalse();
        }
        finally
        {
            scope.FinishDisposal.TrySetResult();
            await release.WaitAsync(TimeSpan.FromMinutes(1));
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Cancelled_Static_Initialization_Does_Not_Block_Later_Callbacks_Or_The_Same_Registration(bool nested)
    {
        var session = CreateSession();
        var handler = CreateInitializingHandler(session);
        var rejected = CreateInitializingHandler(CreateSession());
        var other = CreateInitializingHandler(CreateSession());
        var resource = new PendingInitializer();
        var replacement = new PendingInitializer();
        replacement.Finish.SetResult();
        object first = nested ? new PendingParent(resource) : resource;
        object second = nested ? new PendingParent(replacement) : replacement;
        var callback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scopeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(PendingInitializer), PropertyName = "Reusable" + nested, PropertyType = first.GetType(),
            InitializerAsync = () =>
            {
                if (Interlocked.Increment(ref calls) != 1) return Task.FromResult<object?>(second);
                TestSessionContext.RegisterStaticOnDispose(TestSessionContext.GlobalStaticPropertyContext, (_, _) =>
                {
                    scopeReleased.SetResult();
                    return default;
                });
                return Task.FromResult<object?>(first);
            }
        };
        using var cancellation = new CancellationTokenSource();
        var acquisition = InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token);
        Task? cleanup = null;
        try
        {
            await resource.Started.Task.WaitAsync(TimeSpan.FromMinutes(1));
            cancellation.Cancel();
            await Assert.That(() => acquisition.WaitAsync(TimeSpan.FromMinutes(1))).Throws<InvalidOperationException>();
            // A session that observed the failure must not take over the pending release.
            await Assert.That(() => InitializeWithoutAmbientTestAsync(rejected, metadata)).Throws<InvalidOperationException>();
            TestSessionContext.RegisterStaticOnDispose(session.StaticPropertyContext, (_, _) =>
            {
                callback.SetResult();
                return default;
            });
            cleanup = handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask();
            await cleanup.WaitAsync(TimeSpan.FromMinutes(1));
            await callback.Task.WaitAsync(TimeSpan.FromMinutes(1));
            await InitializeWithoutAmbientTestAsync(other, metadata).WaitAsync(TimeSpan.FromMinutes(1));
            await Assert.That(calls).IsEqualTo(2);
            if (nested)
            {
                await Assert.That(((PendingParent)first).Label).IsEqualTo("shared label");
                await Assert.That(ReferenceEquals(((PendingParent)first).Label, ((PendingParent)second).Label)).IsTrue();
                await Assert.That(((PendingParent)first).Token).IsEqualTo(typeof(PendingParent));
                await Assert.That(ReferenceEquals(((PendingParent)first).Token, ((PendingParent)second).Token)).IsTrue();
            }
            await Assert.That(resource.DisposeCount).IsEqualTo(0);
            await Assert.That(scopeReleased.Task.IsCompleted).IsFalse();

            resource.Finish.SetResult();
            await scopeReleased.Task.WaitAsync(TimeSpan.FromMinutes(1));
            await Assert.That(resource.DisposedAfterInitialization).IsTrue();
            await Assert.That(resource.DisposeCount).IsEqualTo(1);
            await Assert.That(replacement.DisposeCount).IsEqualTo(0);
            await Assert.That(StaticPropertyRegistry.TryGetInitializedValue(metadata.DeclaringType, metadata.PropertyName, out var current)).IsTrue();
            await Assert.That(ReferenceEquals(current, second)).IsTrue();
        }
        finally
        {
            resource.Finish.TrySetResult();
            await (cleanup ?? handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask());
            await rejected.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await other.DisposeStaticPropertiesAsync([], []);
        }
        await Assert.That(replacement.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Cancelled_Static_Fixture_Retains_Shared_Child_And_Session_Services_Through_Late_Failure(bool replacementReleasesLast)
    {
        var session = CreateSession();
        var cleanup = new DispatchedFixtureCleanup();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), session.Id));
        var messages = new List<string>();
        var logger = ConstraintKeySchedulerTests.CreateRecordingLogger(message =>
        {
            messages.Add(message);
            return Task.CompletedTask;
        });
        var handler = new StaticPropertyHandler(logger, tracker, null!, injector, session, cleanup);
        var other = CreateInitializingHandler(CreateSession());
        var resource = new PendingInitializer();
        var shared = new DiscoveryChild();
        // The deeper resource is disposed after the original lease on the shared child is released.
        var root = new PendingParent(new PendingParent(resource)) { Shared = shared };
        PendingParent? replacement = null;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(PendingParent), PropertyName = "PendingWithSharedChild" + replacementReleasesLast,
            PropertyType = typeof(PendingParent), InitializerAsync = () =>
            {
                if (replacement != null) return Task.FromResult<object?>(replacement);
                TestSessionContext.GlobalStaticPropertyContext.Events.OnDispose += (_, _) => throw new InvalidOperationException("Late scope disposal failure");
                return Task.FromResult<object?>(root);
            }
        };
        var sharedMetadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(PendingParent), PropertyName = "SharedChild",
            PropertyType = typeof(DiscoveryChild), InitializerAsync = () => Task.FromResult<object?>(shared)
        };
        var servicesDisposed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        try
        {
            if (!replacementReleasesLast) await InitializeWithoutAmbientTestAsync(other, sharedMetadata);
            var acquisition = InitializeWithoutAmbientTestAsync(handler, metadata, cancellation.Token);
            await resource.Started.Task.WaitAsync(TimeSpan.FromMinutes(1));
            cancellation.Cancel();
            await Assert.That(() => acquisition.WaitAsync(TimeSpan.FromMinutes(1))).Throws<InvalidOperationException>();
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1));
            await Assert.That(cleanup.HasPending).IsTrue();
            cleanup.Defer(() =>
            {
                servicesDisposed.SetResult(shared.DisposeCount);
                return Task.CompletedTask;
            });
            if (replacementReleasesLast)
            {
                replacement = new PendingParent(new DiscoveryChild()) { Shared = shared };
                await InitializeWithoutAmbientTestAsync(other, metadata).WaitAsync(TimeSpan.FromMinutes(1));
            }
            else await other.DisposeStaticPropertiesAsync([], []);
            await Assert.That(servicesDisposed.Task.IsCompleted).IsFalse();
            await Assert.That(shared.DisposeCount).IsEqualTo(0);

            resource.Finish.SetException(new InvalidOperationException("Late initialization failure"));
            if (replacementReleasesLast)
            {
                await resource.Disposed.Task.WaitAsync(TimeSpan.FromMinutes(1));
                await Assert.That(shared.DisposeCount).IsEqualTo(0);
                await other.DisposeStaticPropertiesAsync([], []).WaitAsync(TimeSpan.FromMinutes(1));
            }
            await Assert.That(await servicesDisposed.Task.WaitAsync(TimeSpan.FromMinutes(1))).IsEqualTo(1);
            await Assert.That(resource.DisposeCount).IsEqualTo(1);
            await Assert.That(shared.DisposeCount).IsEqualTo(1);
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(messages[0]).Contains("Late initialization failure");
            await Assert.That(messages[0]).Contains("Late scope disposal failure");
        }
        finally
        {
            resource.Finish.TrySetResult();
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await other.DisposeStaticPropertiesAsync([], []);
        }
    }

    [Test]
    public async Task Replacement_Retains_A_Live_Leaf_Between_Its_Getter_And_The_Injection_Report()
    {
        var first = CreateInitializingHandler(CreateSession());
        var leaf = new SharedLeaf();
        var pending = new PendingInitializer();
        var original = new InterruptedHandoff(leaf, pending);
        var current = original;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(InterruptedHandoff), PropertyName = "ReplacementRead",
            PropertyType = typeof(InterruptedHandoff), InitializerAsync = () => Task.FromResult<object?>(current)
        };
        var session = CreateSession();
        var resumed = false;
        var liveAtRead = false;
        var injector = new Lazy<PropertyInjector>(() =>
        {
            // Resume the old release after the getter returns, before reporting its value.
            var events = TestSessionContext.GlobalStaticPropertyContext.Events;
            var report = events.StaticPropertyRead!;
            events.StaticPropertyRead = (target, item) =>
            {
                if (!resumed && ReferenceEquals(item, leaf))
                {
                    liveAtRead = leaf.DisposeCount == 0;
                    resumed = true;
                    original.Resume();
                }
                report(target, item);
            };
            return new(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), session.Id);
        });
        var second = new StaticPropertyHandler(null!, new(new(), GlobalContext.Current.Disposer), null!, injector, session);
        using var cancellation = new CancellationTokenSource();
        var timeout = TimeSpan.FromMinutes(1);
        try
        {
            var acquisition = InitializeWithoutAmbientTestAsync(first, metadata, cancellation.Token);
            await pending.Started.Task.WaitAsync(timeout);
            cancellation.Cancel();
            await Assert.That(() => acquisition.WaitAsync(timeout)).Throws<InvalidOperationException>();
            await first.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask().WaitAsync(timeout);
            pending.Finish.SetResult();
            await original.Suspended.Task.WaitAsync(timeout);

            current = new InterruptedHandoff(leaf);
            await InitializeWithoutAmbientTestAsync(second, metadata).WaitAsync(timeout);
            await Assert.That(liveAtRead).IsTrue();
            await Assert.That(leaf.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            pending.Finish.TrySetResult();
            if (!resumed) original.Resume();
            await first.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await second.DisposeStaticPropertiesAsync([], []);
        }
        await leaf.Disposed.Task.WaitAsync(timeout);
        await Assert.That(leaf.DisposeCount).IsEqualTo(1);
    }

    private sealed class InterruptedHandoff(SharedLeaf leaf, PendingInitializer? pending = null) : IAsyncInitializer, IAsyncDisposable, IValueTaskSource
    {
        [InstanceMethodDataSource(nameof(GetLeaf))]
        public SharedLeaf Shared { get; set; } = leaf;
        public SharedLeaf GetLeaf() => throw new InvalidOperationException();
        public Task InitializeAsync() => pending?.InitializeAsync() ?? Task.CompletedTask;

        private ManualResetValueTaskSourceCore<bool> _release;
        internal readonly TaskCompletionSource Suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Resume() => _release.SetResult(true);
        public ValueTask DisposeAsync() => pending == null ? default : new(this, _release.Version);
        public void GetResult(short token) => _release.GetResult(token);
        public ValueTaskSourceStatus GetStatus(short token) => _release.GetStatus(token);
        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            _release.OnCompleted(continuation, state, token, flags);
            Suspended.SetResult();
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task Replacement_Retains_Shared_Leaf_While_Sibling_Injection_Is_Pending(bool prepopulated, bool convert)
    {
        var first = CreateInitializingHandler(CreateSession());
        var second = CreateInitializingHandler(CreateSession());
        var leaf = new SharedLeaf();
        var pending = new PendingInitializer();
        var original = new HandoffFixture(leaf, false) { Child = new PendingParent(pending) };
        original.Continue.SetResult("first");
        var replacement = new HandoffFixture(leaf, prepopulated, convert);
        var current = original;
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(HandoffFixture), PropertyName = $"Replacement_{prepopulated}_{convert}",
            PropertyType = typeof(HandoffFixture), InitializerAsync = () => Task.FromResult<object?>(current)
        };
        using var cancellation = new CancellationTokenSource();
        var timeout = TimeSpan.FromMinutes(1);
        Task? acquiring = null;
        try
        {
            var acquisition = InitializeWithoutAmbientTestAsync(first, metadata, cancellation.Token);
            await pending.Started.Task.WaitAsync(timeout);
            cancellation.Cancel();
            await Assert.That(() => acquisition.WaitAsync(timeout)).Throws<InvalidOperationException>();
            await first.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask().WaitAsync(timeout);

            current = replacement;
            acquiring = InitializeWithoutAmbientTestAsync(second, metadata);
            await replacement.Received.Task.WaitAsync(timeout);
            await Assert.That(acquiring.IsCompleted).IsFalse();
            pending.Finish.SetResult();
            // The first fixture releases its direct leaf before this deeper child.
            await pending.Disposed.Task.WaitAsync(timeout);
            await Assert.That(leaf.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            pending.Finish.TrySetResult();
            replacement.Continue.TrySetResult("second");
            if (acquiring != null) await acquiring.WaitAsync(timeout);
            await first.ReleaseSessionCallbacksAfterFailedInitializationAsync();
            await second.DisposeStaticPropertiesAsync([], []);
        }
        await Assert.That(leaf.DisposeCount).IsEqualTo(1);
    }

    private sealed class SharedLeaf : IDisposable
    {
        public int DisposeCount;
        public readonly TaskCompletionSource Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() { DisposeCount++; Disposed.TrySetResult(); }
    }

    private sealed class LeafSource(SharedLeaf leaf)
    {
        private readonly SharedLeaf _value = leaf;
        public static implicit operator SharedLeaf(LeafSource source) => source._value;
    }

    private sealed class HandoffFixture(SharedLeaf leaf, bool prepopulated, bool convert = false) : IAsyncInitializer
    {
        private SharedLeaf? _shared = prepopulated ? leaf : null;
        internal readonly TaskCompletionSource Received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<string> Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IAsyncInitializer? Child { get; init; }
        [InstanceMethodDataSource(nameof(GetLeaf))]
        public SharedLeaf? Shared
        {
            get
            {
                if (_shared != null) Received.TrySetResult();
                return _shared;
            }
            set
            {
                _shared = value;
                Received.TrySetResult();
            }
        }
        [InstanceMethodDataSource(nameof(GetLabel))]
        public string? Label { get; set; }
        public object GetLeaf() => convert ? (object)new LeafSource(leaf) : leaf;
        public Task<string> GetLabel() => Continue.Task;
        public Task InitializeAsync() => Task.CompletedTask;
    }

    [Test]
    public async Task Ordinary_Child_Retains_The_Previous_Static_Scope_During_The_Walk()
    {
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        var child = new ScopedChild(tracker);
        tracker.TrackStaticLeaseObject(child);
        var handler = CreateInitializingHandler(CreateSession());
        try
        {
            await InitializeWithoutAmbientTestAsync(handler, new StaticPropertyMetadata
            {
                DeclaringType = typeof(PendingParent), PropertyName = "ScopedChild", PropertyType = typeof(PendingParent),
                InitializerAsync = () => Task.FromResult<object?>(new PendingParent(child))
            });
            await Assert.That(child.Release).IsNotNull();
            await Assert.That(child.ScopeReleased).IsFalse();
        }
        finally
        {
            await handler.DisposeStaticPropertiesAsync([], []);
            await (child.Release ?? tracker.ReleaseStaticLeaseObjectAsync(child).AsTask());
        }
        await Assert.That(child.ScopeReleased).IsTrue();
    }

    private sealed class ScopedChild(ObjectTracker tracker) : IAsyncInitializer
    {
        internal Task? Release;
        internal bool ScopeReleased;
        public IAsyncInitializer? Nested
        {
            get
            {
                Release ??= tracker.ReleaseStaticLeaseObjectAsync(this, () =>
                {
                    ScopeReleased = true;
                    return default;
                }).AsTask();
                return null;
            }
        }

        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class PendingParent(IAsyncInitializer child) : IAsyncInitializer
    {
        public IAsyncInitializer Child => child;
        public IAsyncInitializer? Shared { get; init; }
        [MethodDataSource(nameof(LabelSource))]
        public string? Label { get; set; }
        public static string LabelSource() => "shared label";
        [MethodDataSource(nameof(TokenSource))]
        public Type? Token { get; set; }
        public static Type TokenSource() => typeof(PendingParent);
        public Task InitializeAsync() => Task.CompletedTask;
    }

    private sealed class PendingInitializer : IAsyncInitializer, IDisposable
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _finished;
        public bool DisposedAfterInitialization;
        public int DisposeCount;
        public async Task InitializeAsync()
        {
            Started.SetResult();
            await Finish.Task;
            _finished = true;
        }
        public void Dispose()
        {
            DisposeCount++;
            DisposedAfterInitialization = _finished;
            Disposed.TrySetResult();
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(49)]
    [Arguments(50)]
    public async Task Static_Lease_Refreshes_Existing_Ownership(int depth)
    {
        var service = new ChangingOwnedService();
        // At depth 49 the owner has a cached edge to a service at the limit.
        // At depth 50 the owned service itself has no cached edges.
        IAsyncInitializer owned = depth == 49 ? new ServiceLink(new ChangingOwnedService { Child = service.Child }) : service;
        var scopes = new DataRowScopeCollection();
        var owner = scopes.Register(new OwnershipScope());
        scopes.RegisterObject(owner, owned);
        scopes.CaptureOwnership();
        var secondScopes = new DataRowScopeCollection();
        var secondOwner = secondScopes.Register(new OwnershipScope());
        secondScopes.RegisterObject(secondOwner, owned);
        secondScopes.CaptureOwnership();
        var previous = service.Child;
        service.Child = new NestedLeaseFixture();
        if (owned is ServiceLink wrapper) wrapper.Service = service;
        object root = depth == 1 ? new SharedServiceFixture { Service = service } : service;
        if (depth > 1)
        {
            var link = owned;
            for (var i = 1; i < depth; i++) link = new ServiceLink(link);
            root = new ServiceLink(link) { Alias = service.Child };
        }
        var metadata = new StaticPropertyMetadata
        {
            DeclaringType = typeof(ChangingOwnedService), PropertyName = "SharedChangingService" + depth,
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

    private sealed class ServiceLink(IAsyncInitializer service) : IAsyncInitializer
    {
        public IAsyncInitializer Service { get; set; } = service;
        public IAsyncInitializer? Alias { get; init; }
        public Task InitializeAsync() => Task.CompletedTask;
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
        var handler = new StaticPropertyHandler(null!, tracker, provider, null!, session);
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
            new Lazy<PropertyInjector>(() => throw new InvalidOperationException("property injection failed")), CreateSession());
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
        internal Action? OnDispose;
        public void Dispose()
        {
            DisposeCount++;
            OnDispose?.Invoke();
        }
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

    private static async Task InitializeWithoutAmbientTestAsync(StaticPropertyHandler handler, StaticPropertyMetadata metadata, CancellationToken cancellationToken = default)
    {
        // Engine static initialization runs before any test is current. Avoid attaching the
        // injected scope to this unit test's OnDispose instead of the static value's context.
        var previous = TestContext.Current;
        var activity = System.Diagnostics.Activity.Current;
        AmbientContexts.SetTestOnly(null);
        System.Diagnostics.Activity.Current = null;
        try { await handler.InitializeStaticPropertiesAsync([metadata], cancellationToken); }
        finally
        {
            AmbientContexts.SetTestOnly(previous);
            System.Diagnostics.Activity.Current = activity;
        }
    }

    private static StaticPropertyHandler CreateDiscoveryHandler(DispatchedFixtureCleanup? cleanup = null)
    {
        var session = CreateSession();
        var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), session.Id));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), tracker);
        return new StaticPropertyHandler(null!, tracker, null!, injector, session, cleanup);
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
            session);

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

    private static StaticPropertyHandler CreateHandler(TestSessionContext session) => new(null!, null!, null!, null!, session);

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
