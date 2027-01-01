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
