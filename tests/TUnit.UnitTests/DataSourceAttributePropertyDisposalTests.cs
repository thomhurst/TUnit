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

    [Test]
    public async Task StaticFixture_WithTwoDisposableDataSourceAttributes_DisposesBothSourcesAndClients()
    {
        Interlocked.Exchange(ref _sourceOneDisposed, 0);
        Interlocked.Exchange(ref _sourceTwoDisposed, 0);
        Interlocked.Exchange(ref _clientOneDisposed, 0);
        Interlocked.Exchange(ref _clientTwoDisposed, 0);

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
        var handler = new TUnit.Engine.Services.StaticPropertyHandler(
            null!,
            objectTracker,
            graphProvider,
            new Lazy<TUnit.Engine.Services.PropertyInjector>(() => injector),
            session);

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
}
