namespace TUnit.UnitTests;

public class DataSourceAttributeInstancePropertyDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class TrackedAsyncClient : IAsyncDisposable
    {
        public TrackedAsyncClient() => Interlocked.Increment(ref _createdCount);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposedCount);
            return default;
        }
    }

    public sealed class TextFromAsyncClientAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<TrackedAsyncClient>]
        public TrackedAsyncClient? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is not null ? "text" : "missing";
        }
    }

    [TextFromAsyncClient]
    public string? Value { get; set; }

    [Test]
    public async Task InstanceProperty_ResolvesValue()
    {
        await Assert.That(Value).IsEqualTo("text");
    }

    [After(Class)]
    public static async Task VerifyDisposed()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(Volatile.Read(ref _createdCount));
    }
}

public class DataSourceAttributeSyncDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class TrackedSyncClient : IDisposable
    {
        public TrackedSyncClient() => Interlocked.Increment(ref _createdCount);

        public void Dispose() => Interlocked.Increment(ref _disposedCount);
    }

    public sealed class TextFromSyncClientAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<TrackedSyncClient>]
        public TrackedSyncClient? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is not null ? "sync-text" : "missing";
        }
    }

    [TextFromSyncClient]
    public string? Value { get; set; }

    [Test]
    public async Task InstanceProperty_SyncDisposable_ResolvesValue()
    {
        await Assert.That(Value).IsEqualTo("sync-text");
    }

    [After(Class)]
    public static async Task VerifyDisposed()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(Volatile.Read(ref _createdCount));
    }
}

public class DataSourceAttributeStaticPropertyDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class TrackedStaticClient : IAsyncDisposable
    {
        public TrackedStaticClient() => Interlocked.Increment(ref _createdCount);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposedCount);
            return default;
        }
    }

    public sealed class TextFromStaticClientAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<TrackedStaticClient>]
        public TrackedStaticClient? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => "static-text";
        }
    }

    [TextFromStaticClient]
    public static string? Value { get; set; }

    [Test]
    public async Task StaticProperty_ResolvesValue()
    {
        await Assert.That(Value).IsEqualTo("static-text");
    }

    [After(Class)]
    public static async Task VerifyDisposed()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(Volatile.Read(ref _createdCount));
    }
}

public class DataSourceAttributeMethodDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class TrackedMethodClient : IAsyncDisposable
    {
        public TrackedMethodClient() => Interlocked.Increment(ref _createdCount);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposedCount);
            return default;
        }
    }

    public sealed class TextFromMethodClientAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<TrackedMethodClient>]
        public TrackedMethodClient? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is not null ? "method-text" : "missing";
        }
    }

    [Test]
    [TextFromMethodClient]
    public async Task MethodDataSource_ResolvesValue(string value)
    {
        await Assert.That(value).IsEqualTo("method-text");
    }

    [After(Class)]
    public static async Task VerifyDisposed()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(Volatile.Read(ref _createdCount));
    }
}

public class DataSourceAttributeSharedFixtureDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class SharedPerClassClient : IAsyncDisposable
    {
        public bool IsDisposed { get; private set; }

        public SharedPerClassClient() => Interlocked.Increment(ref _createdCount);

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            Interlocked.Increment(ref _disposedCount);
            return default;
        }
    }

    public sealed class TextFromSharedClientAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<SharedPerClassClient>(Shared = SharedType.PerClass)]
        public SharedPerClassClient? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is { IsDisposed: false } ? "shared-text" : "disposed";
        }
    }

    [TextFromSharedClient]
    public string? Value { get; set; }

    [Test]
    public async Task FirstTest_UsesSharedFixture()
    {
        await Assert.That(Value).IsEqualTo("shared-text");
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(0);
    }

    [Test]
    public async Task SecondTest_UsesSharedFixture()
    {
        await Assert.That(Value).IsEqualTo("shared-text");
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(0);
    }

    [After(Class)]
    public static async Task VerifyDisposedOnce()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(1);
    }
}

public class DataSourceAttributeNestedSourceDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class NestedClient : IAsyncDisposable
    {
        public NestedClient() => Interlocked.Increment(ref _createdCount);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposedCount);
            return default;
        }
    }

    public sealed class InnerTextAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<NestedClient>]
        public NestedClient? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is not null ? "nested-text" : "missing";
        }
    }

    public sealed class OuterTextAttribute : DataSourceGeneratorAttribute<string>
    {
        [InnerText]
        public string? Text { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Text ?? "missing-outer";
        }
    }

    [Test]
    [OuterText]
    public async Task NestedDataSource_ResolvesAndDisposesInnerClient(string value)
    {
        await Assert.That(value).IsEqualTo("nested-text");
    }

    [After(Class)]
    public static async Task VerifyDisposed()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(Volatile.Read(ref _createdCount));
    }
}

public class DataSourceAttributeEmptyRowDisposalTests
{
    private static int _createdCount;
    private static int _disposedCount;

    public sealed class EmptyRowClient : IAsyncDisposable
    {
        public EmptyRowClient() => Interlocked.Increment(ref _createdCount);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposedCount);
            return default;
        }
    }

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class EmptyRowWithClientAttribute : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        [ClassDataSource<EmptyRowClient>]
        public EmptyRowClient? Client { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            yield return () => Task.FromResult<object?[]?>(Array.Empty<object?>());
            await Task.CompletedTask;
        }
    }

    [Test]
    [EmptyRowWithClient]
    public async Task ParameterlessTest_DisposesInjectedClient()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
    }

    [Test]
    [Skip("Verify skipped parameterless test disposes data source client")]
    [EmptyRowWithClient]
    public Task SkippedParameterlessTest_DisposesInjectedClient() => Task.CompletedTask;

    [After(Class)]
    public static async Task VerifyDisposed()
    {
        await Assert.That(Volatile.Read(ref _createdCount)).IsGreaterThan(0);
        await Assert.That(Volatile.Read(ref _disposedCount)).IsEqualTo(Volatile.Read(ref _createdCount));
    }
}

public class DataSourceAttributeStaticFixtureMultipleSourcesDisposalTests
{
    private static int _sourceOneDisposed;
    private static int _sourceTwoDisposed;
    private static int _clientOneDisposed;
    private static int _clientTwoDisposed;

    public sealed class StaticClientOne : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _clientOneDisposed);
            return default;
        }
    }

    public sealed class StaticClientTwo : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _clientTwoDisposed);
            return default;
        }
    }

    public sealed class DisposableSourceOneAttribute : DataSourceGeneratorAttribute<string>, IDisposable
    {
        [ClassDataSource<StaticClientOne>]
        public StaticClientOne? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is not null ? "one" : "missing";
        }

        public void Dispose() => Interlocked.Increment(ref _sourceOneDisposed);
    }

    public sealed class DisposableSourceTwoAttribute : DataSourceGeneratorAttribute<string>, IDisposable
    {
        [ClassDataSource<StaticClientTwo>]
        public StaticClientTwo? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => Client is not null ? "two" : "missing";
        }

        public void Dispose() => Interlocked.Increment(ref _sourceTwoDisposed);
    }

    public sealed class StaticFixtureHost
    {
        [DisposableSourceOne]
        public string? First { get; set; }

        [DisposableSourceTwo]
        public string? Second { get; set; }
    }

    private static TUnit.Engine.Services.StaticPropertyHandler CreateHandler()
    {
        var session = new TestSessionContext(new TestDiscoveryContext(new BeforeTestDiscoveryContext { TestFilter = null }) { TestFilter = null })
        {
            Id = Guid.NewGuid().ToString("N"),
            TestFilter = null
        };
        var graphProvider = new TUnit.Core.Tracking.TrackableObjectGraphProvider();
        var objectTracker = new TUnit.Core.Tracking.ObjectTracker(graphProvider, GlobalContext.Current.Disposer);
        var discoveryService = new TUnit.Engine.Services.ObjectGraphDiscoveryService();
        TUnit.Engine.Services.PropertyInjector? injector = null;
        TUnit.Engine.Services.ObjectLifecycleService? lifecycle = null;
        var lazyLifecycle = new Lazy<TUnit.Core.Interfaces.IInitializationCallback>(() => lifecycle!);
        injector = new TUnit.Engine.Services.PropertyInjector(lazyLifecycle, session.Id);
        lifecycle = new TUnit.Engine.Services.ObjectLifecycleService(
            new Lazy<TUnit.Engine.Services.PropertyInjector>(() => injector),
            discoveryService,
            objectTracker);
        return new TUnit.Engine.Services.StaticPropertyHandler(
            null!,
            objectTracker,
            graphProvider,
            new Lazy<TUnit.Engine.Services.PropertyInjector>(() => injector),
            session);
    }

    [Test]
    public async Task StaticFixture_WithTwoDisposableDataSourceAttributes_DisposesBothSourcesAndClients()
    {
        Interlocked.Exchange(ref _sourceOneDisposed, 0);
        Interlocked.Exchange(ref _sourceTwoDisposed, 0);
        Interlocked.Exchange(ref _clientOneDisposed, 0);
        Interlocked.Exchange(ref _clientTwoDisposed, 0);

        var handler = CreateHandler();
        var host = new StaticFixtureHost();
        var metadata = new TUnit.Core.StaticProperties.StaticPropertyMetadata
        {
            DeclaringType = typeof(DataSourceAttributeStaticFixtureMultipleSourcesDisposalTests),
            PropertyName = "Host_" + Guid.NewGuid().ToString("N"),
            PropertyType = typeof(StaticFixtureHost),
            InitializerAsync = () => Task.FromResult<object?>(host)
        };

        try
        {
            await handler.InitializeStaticPropertiesAsync([metadata], CancellationToken.None);
            await Assert.That(host.First).IsEqualTo("one");
            await Assert.That(host.Second).IsEqualTo("two");
            await handler.DisposeStaticPropertiesAsync([], []);
        }
        finally
        {
            await handler.ReleaseSessionCallbacksAfterFailedInitializationAsync();
        }

        await Assert.That(Volatile.Read(ref _sourceOneDisposed)).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref _sourceTwoDisposed)).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref _clientOneDisposed)).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref _clientTwoDisposed)).IsEqualTo(1);
    }

    public sealed class FailureClient : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    public sealed class FailureSourceAttribute : Attribute, IDataSourceAttribute, IDisposable
    {
        public static readonly AsyncLocal<List<FailureSourceAttribute>?> Created = new();

        public FailureSourceAttribute() => Created.Value?.Add(this);

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }
        public bool Throws { get; set; }
        public int DisposeCount { get; private set; }
        public bool ClientDisposedFirst { get; private set; }

        [ClassDataSource<FailureClient>(Shared = SharedType.Keyed, Key = nameof(FailureClient))]
        public FailureClient? Client { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            await Task.CompletedTask;
            if (Throws)
            {
                throw new InvalidOperationException("source failed");
            }

            yield return () => Task.FromResult<object?[]?>(["value"]);
        }

        public void Dispose()
        {
            DisposeCount++;
            ClientDisposedFirst |= Client!.DisposeCount > 0;
        }
    }

    public sealed class ThrowingSetterHost
    {
        [FailureSource]
        public string? Value { get; set; }

        [Arguments("other")]
        public string? Throwing
        {
            get => null;
            set => throw new InvalidOperationException("setter failed");
        }
    }

    public sealed class ThrowingSourceHost
    {
        [FailureSource(Throws = true)]
        public string? Value { get; set; }
    }

    public sealed class ThrowingInitializerHost : TUnit.Core.Interfaces.IAsyncInitializer
    {
        [FailureSource]
        public string? Value { get; set; }

        public TUnit.Core.Interfaces.IAsyncInitializer Broken => throw new InvalidOperationException("getter failed");

        public Task InitializeAsync() => throw new InvalidOperationException("must not be initialized");
    }

    [Test]
    [Arguments(typeof(ThrowingSetterHost), "setter failed")]
    [Arguments(typeof(ThrowingSourceHost), "source failed")]
    [Arguments(typeof(ThrowingInitializerHost), "getter failed")]
    [NotInParallel(nameof(FailureClient))]
    public async Task FailedStaticFixture_DisposesItsDataSourcesAndClients(Type hostType, string message)
    {
        var created = FailureSourceAttribute.Created.Value = [];
        var host = hostType == typeof(ThrowingSetterHost) ? new ThrowingSetterHost()
            : hostType == typeof(ThrowingSourceHost) ? new ThrowingSourceHost()
            : (object)new ThrowingInitializerHost();
        var handler = CreateHandler();
        var metadata = new TUnit.Core.StaticProperties.StaticPropertyMetadata
        {
            DeclaringType = typeof(DataSourceAttributeStaticFixtureMultipleSourcesDisposalTests),
            PropertyName = "Failed_" + Guid.NewGuid().ToString("N"),
            PropertyType = hostType,
            InitializerAsync = () => Task.FromResult<object?>(host)
        };

        Exception? error = null;
        try
        {
            await handler.InitializeStaticPropertiesAsync([metadata], CancellationToken.None);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        await Assert.That(error?.ToString()).Contains(message);
        var source = created.Single(static x => x.Client is not null);
        await Assert.That(source.DisposeCount).IsEqualTo(0);

        await handler.DisposeStaticPropertiesAsync([], []);

        await Assert.That(source.DisposeCount).IsEqualTo(1);
        await Assert.That(source.ClientDisposedFirst).IsFalse();
        await Assert.That(source.Client!.DisposeCount).IsEqualTo(1);
    }
}

public class DataSourceAttributeSharedOwnerDisposalTests
{
    private static int _clientsDisposed;

    public sealed class HiddenClient : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
            Interlocked.Increment(ref _clientsDisposed);
        }
    }

    // Hides the client, so only the data source that created the facade leads to it.
    public sealed class Facade(HiddenClient client)
    {
        private readonly HiddenClient _client = client;

        public bool IsUsable() => !_client.IsDisposed;
    }

    public sealed class FacadeSourceAttribute : DataSourceGeneratorAttribute<Facade>
    {
        [ClassDataSource<HiddenClient>]
        public HiddenClient? Client { get; set; }

        protected override IEnumerable<Func<Facade>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => new Facade(Client!);
        }
    }

    public sealed class PropertyFixture
    {
        [FacadeSource]
        public Facade? Facade { get; set; }
    }

    public sealed class ArgumentFixture
    {
        [FacadeSource]
        public Facade? Facade { get; set; }
    }

    [ClassDataSource<PropertyFixture>(Shared = SharedType.PerClass)]
    public required PropertyFixture Fixture { get; init; }

    [Test]
    [ClassDataSource<ArgumentFixture>(Shared = SharedType.PerClass)]
    public async Task First(ArgumentFixture argument) => await AssertUsable(argument);

    [Test]
    [DependsOn(nameof(First))]
    [ClassDataSource<ArgumentFixture>(Shared = SharedType.PerClass)]
    public async Task Second(ArgumentFixture argument) => await AssertUsable(argument);

    private async Task AssertUsable(ArgumentFixture argument)
    {
        await Assert.That(Fixture.Facade!.IsUsable()).IsTrue();
        await Assert.That(argument.Facade!.IsUsable()).IsTrue();
    }

    [After(Class)]
    public static async Task VerifyDisposedOnce()
    {
        await Assert.That(Volatile.Read(ref _clientsDisposed)).IsEqualTo(2);
    }
}

public class DataSourceAttributeFinishedTestReleaseTests
{
    private static WeakReference? _finishedClient;

    public sealed class Client;

    public sealed class TextAttribute : DataSourceGeneratorAttribute<string>
    {
        [ClassDataSource<Client>]
        public Client? Client { get; set; }

        protected override IEnumerable<Func<string>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () =>
            {
                if (metadata.TestInformation?.Name == nameof(HoldsClient))
                {
                    _finishedClient = new WeakReference(Client);
                }

                return "text";
            };
        }
    }

    [Text]
    public string? Value { get; set; }

    [Test]
    public async Task HoldsClient() => await Assert.That(_finishedClient).IsNotNull();

    [Test]
    [DependsOn(nameof(HoldsClient))]
    public async Task FinishedClient_IsCollectable()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(_finishedClient!.IsAlive).IsFalse();
    }
}

public class DataSourceAttributeOwnershipReplayTests
{
    public sealed class Client;

    public sealed class GatedSourceAttribute : Attribute, IDataSourceAttribute
    {
        public static readonly AsyncLocal<TaskCompletionSource<bool>?> Gate = new();

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        [ClassDataSource<Client>]
        public Client? Client { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            if (Gate.Value is { } gate)
            {
                await gate.Task;
            }

            yield return () => Task.FromResult<object?[]?>(["value"]);
        }
    }

    public sealed class Fixture
    {
        [GatedSource]
        public string? Value { get; set; }
    }

    private static TUnit.Engine.Services.ObjectLifecycleService CreateLifecycle()
    {
        TUnit.Engine.Services.ObjectLifecycleService? lifecycle = null;
        var injector = new TUnit.Engine.Services.PropertyInjector(
            new Lazy<TUnit.Core.Interfaces.IInitializationCallback>(() => lifecycle!), Guid.NewGuid().ToString("N"));
        return lifecycle = new TUnit.Engine.Services.ObjectLifecycleService(
            new Lazy<TUnit.Engine.Services.PropertyInjector>(() => injector),
            new TUnit.Engine.Services.ObjectGraphDiscoveryService(),
            new TUnit.Core.Tracking.ObjectTracker(new TUnit.Core.Tracking.TrackableObjectGraphProvider(), GlobalContext.Current.Disposer));
    }

    [Test]
    public async Task ConcurrentCaller_ReceivesSourcesOfTheInitializingCaller()
    {
        var lifecycle = CreateLifecycle();
        var fixture = new Fixture();
        var first = new TestContextEvents();
        var second = new TestContextEvents();
        var gate = GatedSourceAttribute.Gate.Value = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var initializing = lifecycle.EnsureInitializedAsync(fixture, events: first).AsTask();
        var waiting = lifecycle.EnsureInitializedAsync(fixture, events: second).AsTask();
        await Assert.That(waiting.IsCompleted).IsFalse();
        gate.SetResult(true);
        await Task.WhenAll(initializing, waiting);

        await Assert.That(first.InjectedDataSources!.Count).IsEqualTo(1);
        await Assert.That(second.InjectedDataSources).IsNotNull();
        await Assert.That(second.InjectedDataSources!.Single()).IsSameReferenceAs(first.InjectedDataSources[0]);
    }

    [Test]
    public async Task ParallelOwners_KeepTheirOwnSources()
    {
        var lifecycle = CreateLifecycle();
        var fixtures = new[] { new Fixture(), new Fixture() };
        var shared = new TestContextEvents();
        var gate = GatedSourceAttribute.Gate.Value = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var registration = lifecycle.RegisterArgumentsAsync([.. fixtures], new(), null, shared);
        gate.SetResult(true);
        await registration;
        await Assert.That(shared.InjectedDataSources!.Count).IsEqualTo(2);

        var replayed = new List<object>();
        foreach (var fixture in fixtures)
        {
            var events = new TestContextEvents();
            await lifecycle.RegisterArgumentsAsync([fixture], new(), null, events);
            await Assert.That(events.InjectedDataSources).IsNotNull();
            replayed.Add(events.InjectedDataSources!.Single());
        }

        await Assert.That(replayed[0]).IsNotSameReferenceAs(replayed[1]);
    }

    public sealed class Wrapper
    {
        [ClassDataSource<Fixture>]
        public Fixture? Child { get; set; }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DistinctWrappers_InjectTheirSharedChildOnce(bool sameTest)
    {
        var lifecycle = CreateLifecycle();
        var child = new Fixture();
        var first = new TestContextEvents();
        var second = sameTest ? first : new TestContextEvents();
        var gate = GatedSourceAttribute.Gate.Value = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Without coordination, both calls find the child's property empty before the gate opens.
        var registrations = new[]
        {
            lifecycle.RegisterArgumentsAsync([new Wrapper { Child = child }], new(), null, first),
            lifecycle.RegisterArgumentsAsync([new Wrapper { Child = child }], new(), null, second)
        };
        gate.SetResult(true);
        await Task.WhenAll(registrations);

        await Assert.That(first.InjectedDataSources!.Count).IsEqualTo(1);
        await Assert.That(second.InjectedDataSources!.Count).IsEqualTo(1);
        await Assert.That(second.InjectedDataSources[0]).IsSameReferenceAs(first.InjectedDataSources[0]);
    }

    public sealed class CyclicFixture
    {
        [GatedSource]
        public string? Value { get; set; }

        [ClassDataSource<Client>]
        public object? Other { get; set; }
    }

    [Test]
    [Timeout(30_000)]
    public async Task ObjectsReferencingEachOther_RegisterInParallel(CancellationToken cancellationToken)
    {
        var lifecycle = CreateLifecycle();
        var left = new CyclicFixture();
        var right = new CyclicFixture { Other = left };
        left.Other = right;
        var first = new TestContextEvents();
        var second = new TestContextEvents();
        var gate = GatedSourceAttribute.Gate.Value = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var registrations = new[]
        {
            lifecycle.RegisterArgumentsAsync([left], new(), null, first, cancellationToken),
            lifecycle.RegisterArgumentsAsync([right], new(), null, second, cancellationToken)
        };
        gate.SetResult(true);
        await Task.WhenAll(registrations);

        await Assert.That(first.InjectedDataSources!.Count).IsEqualTo(2);
        await Assert.That(second.InjectedDataSources!.Count).IsEqualTo(2);
    }

    public sealed class DisposableClient : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public void Dispose() => IsDisposed = true;
    }

    public readonly struct StructFacade(DisposableClient client)
    {
        private readonly DisposableClient _client = client;

        public bool IsUsable() => _client is { IsDisposed: false };
        public bool HasClient(DisposableClient other) => ReferenceEquals(_client, other);
    }

    public sealed class StructSourceAttribute : DataSourceGeneratorAttribute<StructFacade>
    {
        [ClassDataSource<DisposableClient>]
        public DisposableClient? Client { get; set; }

        protected override IEnumerable<Func<StructFacade>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => new StructFacade(Client!);
        }
    }

    public sealed class StructFixture
    {
        [StructSource]
        public StructFacade Facade { get; set; }
    }

    [Test]
    public async Task StructProperty_IsInjectedOncePerSharedArgument()
    {
        var lifecycle = CreateLifecycle();
        var argument = new StructFixture();
        var first = new TestContextEvents();
        var second = new TestContextEvents();

        await lifecycle.RegisterArgumentsAsync([argument], new(), null, first);
        await lifecycle.RegisterArgumentsAsync([argument], new(), null, second);

        // Whichever test finishes first, the other one holds the client behind the current value.
        var source = (StructSourceAttribute)first.InjectedDataSources!.Single();
        await Assert.That(argument.Facade.HasClient(source.Client!)).IsTrue();
        await Assert.That(second.InjectedDataSources!.Single()).IsSameReferenceAs(source);
    }

    // The later-registered test finishes first.
    [ClassDataSource<StructFixture>(Shared = SharedType.Keyed, Key = nameof(StructFixture))]
    public required StructFixture SharedStruct { get; init; }

    [Test]
    [DependsOn(nameof(StructArgument_FinishesFirst))]
    [ClassDataSource<StructFixture>(Shared = SharedType.PerClass)]
    public async Task StructArgument_FinishesLast(StructFixture argument) => await AssertStructsUsable(argument);

    [Test]
    [ClassDataSource<StructFixture>(Shared = SharedType.PerClass)]
    public async Task StructArgument_FinishesFirst(StructFixture argument) => await AssertStructsUsable(argument);

    private async Task AssertStructsUsable(StructFixture argument)
    {
        await Assert.That(argument.Facade.IsUsable()).IsTrue();
        await Assert.That(SharedStruct.Facade.IsUsable()).IsTrue();
    }

    public sealed class ClassFacade(DisposableClient client)
    {
        private readonly DisposableClient _client = client;

        public bool HasClient(DisposableClient other) => ReferenceEquals(_client, other);
    }

    public sealed class ClassFacadeSourceAttribute : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        [ClassDataSource<DisposableClient>]
        public DisposableClient? Client { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            if (GatedSourceAttribute.Gate.Value is { } gate)
            {
                await gate.Task;
            }

            yield return () => Task.FromResult<object?[]?>([new ClassFacade(Client!)]);
        }
    }

    // Session startup skips non-public static properties, so only the arguments inject these.
    public sealed class StaticStructFixture
    {
        [StructSource]
        internal static StructFacade Facade { get; set; }
    }

    public sealed class StaticClassFixture
    {
        [ClassFacadeSource]
        internal static ClassFacade? Facade { get; set; }
    }

    // Every test must hold the source behind the surviving value, so the finishing order cannot matter.
    [Test]
    public async Task StaticStructProperty_IsInjectedOnceAcrossInstances()
    {
        var lifecycle = CreateLifecycle();
        var first = new TestContextEvents();
        var second = new TestContextEvents();

        await lifecycle.RegisterArgumentsAsync([new StaticStructFixture()], new(), null, first);
        await lifecycle.RegisterArgumentsAsync([new StaticStructFixture()], new(), null, second);

        var source = (StructSourceAttribute)first.InjectedDataSources!.Single();
        await Assert.That(StaticStructFixture.Facade.HasClient(source.Client!)).IsTrue();
        await Assert.That(second.InjectedDataSources!.Single()).IsSameReferenceAs(source);
    }

    [Test]
    public async Task StaticClassProperty_IsInjectedOnceAcrossParallelInstances()
    {
        var lifecycle = CreateLifecycle();
        var events = new[] { new TestContextEvents(), new TestContextEvents(), new TestContextEvents() };
        var gate = GatedSourceAttribute.Gate.Value = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var registrations = new[]
        {
            lifecycle.RegisterArgumentsAsync([new StaticClassFixture()], new(), null, events[0]),
            lifecycle.RegisterArgumentsAsync([new StaticClassFixture()], new(), null, events[1])
        };
        gate.SetResult(true);
        await Task.WhenAll(registrations);
        // The property is already filled for this one.
        await lifecycle.RegisterArgumentsAsync([new StaticClassFixture()], new(), null, events[2]);

        foreach (var caller in events)
        {
            await Assert.That(caller.InjectedDataSources).IsNotNull();
            var source = (ClassFacadeSourceAttribute)caller.InjectedDataSources!.Single();
            await Assert.That(StaticClassFixture.Facade!.HasClient(source.Client!)).IsTrue();
        }
    }

    public sealed class SingletonFixture
    {
        [MethodDataSource(typeof(SingletonFixture), nameof(GetInstance))]
        internal static SingletonFixture? Instance { get; set; }

        public static SingletonFixture GetInstance() => Instance ??= new SingletonFixture();
    }

    [Test]
    [Timeout(10_000)]
    public async Task StaticFactory_CanPublishItsValueEarly(CancellationToken cancellationToken)
    {
        await CreateLifecycle().RegisterArgumentsAsync([new SingletonFixture()], new(), null, new(), cancellationToken);

        await Assert.That(SingletonFixture.Instance).IsNotNull();
    }

    // Publishes its value, then waits before returning it.
    public sealed class PublishingSourceAttribute : Attribute, IDataSourceAttribute
    {
        public static readonly AsyncLocal<(TaskCompletionSource<bool> Gate, Action<PublishedFixture> Publish)> Current = new();

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        [ClassDataSource<Client>]
        public Client? Client { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            var (gate, publish) = Current.Value;
            var value = new PublishedFixture();
            publish(value);
            await gate.Task;
            yield return () => Task.FromResult<object?[]?>([value]);
        }
    }

    public sealed class PublishedFixture
    {
        [PublishingSource]
        internal static PublishedFixture? Instance { get; set; }
    }

    [Test]
    [Timeout(10_000)]
    public async Task EarlyPublishedValue_RegistersInAnotherTest(CancellationToken cancellationToken)
    {
        var lifecycle = CreateLifecycle();
        var first = new TestContextEvents();
        var second = new TestContextEvents();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PublishingSourceAttribute.Current.Value = (gate, static value => PublishedFixture.Instance = value);

        var injecting = lifecycle.RegisterArgumentsAsync([new PublishedFixture()], new(), null, first, cancellationToken);
        var published = PublishedFixture.Instance;
        await Assert.That(published).IsNotNull();
        var registering = lifecycle.RegisterArgumentsAsync([published], new(), null, second, cancellationToken);
        gate.SetResult(true);
        await Task.WhenAll(injecting, registering);

        await Assert.That(PublishedFixture.Instance).IsSameReferenceAs(published);
        await Assert.That(second.InjectedDataSources).IsNotNull();
        await Assert.That(second.InjectedDataSources!.Single()).IsSameReferenceAs(first.InjectedDataSources!.Single());
    }

    public sealed class SelfReferencingSourceAttribute : Attribute, IDataSourceAttribute
    {
        public static readonly AsyncLocal<InstanceOwner?> Owner = new();

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            await Task.CompletedTask;
            var owner = Owner.Value!;
            owner.Child ??= new InstanceChild { Owner = owner };
            yield return () => Task.FromResult<object?[]?>([owner.Child]);
        }
    }

    public sealed class InstanceOwner
    {
        [SelfReferencingSource]
        public InstanceChild? Child { get; set; }
    }

    public sealed class InstanceChild
    {
        [ClassDataSource<InstanceOwner>]
        public InstanceOwner? Owner { get; set; }
    }

    [Test]
    [Timeout(10_000)]
    public async Task EarlyPublishedValue_CanReferenceItsOwner(CancellationToken cancellationToken)
    {
        var owner = SelfReferencingSourceAttribute.Owner.Value = new InstanceOwner();

        await CreateLifecycle().RegisterArgumentsAsync([owner], new(), null, new(), cancellationToken);

        await Assert.That(owner.Child!.Owner).IsSameReferenceAs(owner);
    }

    public class CountBase
    {
        public int Count { get; set; }
        public static int? Shared { get; set; }
    }

    public class CountDerived : CountBase
    {
        public new static string? Count { get; set; }
    }

    [Test]
    [Arguments(nameof(CountBase.Count), typeof(int), false)]
    [Arguments(nameof(CountBase.Count), typeof(string), true)]
    [Arguments(nameof(CountBase.Shared), typeof(int), true)]
    [Arguments(nameof(CountBase.Shared), typeof(int?), true)]
    public async Task IsStatic_MatchesTheTargetedDeclaration(string name, Type propertyType, bool expected)
    {
        var metadata = new TUnit.Core.Interfaces.SourceGenerator.PropertyInjectionMetadata
        {
            PropertyName = name,
            PropertyType = propertyType,
            ContainingType = typeof(CountDerived),
            CreateDataSource = static () => new GatedSourceAttribute(),
            SetProperty = static (_, _) => { }
        };

        await Assert.That(metadata.IsStatic).IsEqualTo(expected);
    }

    public sealed class FailingFixture(Exception error) : TUnit.Core.Interfaces.IAsyncDiscoveryInitializer
    {
        public int InitializeCount;

        [GatedSource]
        public string? Value { get; set; }

        public Task InitializeAsync()
        {
            Interlocked.Increment(ref InitializeCount);
            return Task.FromException(error);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task FailedInitialization_StillReplaysSourcesToEveryCaller(bool cancelled)
    {
        var lifecycle = CreateLifecycle();
        var fixture = new FailingFixture(cancelled ? new OperationCanceledException() : new InvalidOperationException("failed"));
        var events = new[] { new TestContextEvents(), new TestContextEvents(), new TestContextEvents() };
        var gate = GatedSourceAttribute.Gate.Value = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var initializing = lifecycle.EnsureInitializedAsync(fixture, events: events[0]).AsTask();
        var waiting = lifecycle.EnsureInitializedAsync(fixture, events: events[1]).AsTask();
        await Assert.That(waiting.IsCompleted).IsFalse();
        gate.SetResult(true);
        await AssertFails(initializing);
        await AssertFails(waiting);
        await AssertFails(lifecycle.EnsureInitializedAsync(fixture, events: events[2]).AsTask());

        await Assert.That(fixture.InitializeCount).IsEqualTo(1);
        var source = events[0].InjectedDataSources!.Single();
        foreach (var caller in events)
        {
            await Assert.That(caller.InjectedDataSources).IsNotNull();
            await Assert.That(caller.InjectedDataSources!.Single()).IsSameReferenceAs(source);
        }

        async Task AssertFails(Task task)
        {
            Exception? error = null;
            try
            {
                await task;
            }
            catch (Exception ex)
            {
                error = ex;
            }

            await Assert.That(error is OperationCanceledException).IsEqualTo(cancelled);
            await Assert.That(error).IsNotNull();
        }
    }

    public sealed class FailingSourceAttribute : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            await Task.CompletedTask;
            yield return () => Task.FromResult<object?[]?>([new FailingFixture(new InvalidOperationException("failed"))]);
        }
    }

    public sealed class FailingOwner
    {
        [FailingSource]
        public FailingFixture? Child { get; set; }
    }

    [Test]
    public async Task OwnerOfFailedValue_ReplaysTheValuesSources()
    {
        var lifecycle = CreateLifecycle();
        var owner = new FailingOwner();
        var first = new TestContextEvents();
        var second = new TestContextEvents();

        await Assert.That(async () => await lifecycle.EnsureInitializedAsync(owner, events: first)).ThrowsException();
        await Assert.That(async () => await lifecycle.EnsureInitializedAsync(owner, events: second)).ThrowsException();

        await Assert.That(second.InjectedDataSources).IsNotNull();
        await Assert.That(second.InjectedDataSources!.Single()).IsSameReferenceAs(first.InjectedDataSources!.Single());
    }
}
