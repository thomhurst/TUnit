using System.Collections.Concurrent;
using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Core.Tracking;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

/// <summary>
/// The session owns the value of a static property. Tests and fixtures only borrow it. Each test uses its own
/// session and its own fixture types, whose properties have no generated initializer. A test resets the static
/// state of its types first, because a server-mode host can run it again in the same process.
/// </summary>
public class StaticPropertySessionOwnershipTests
{
    [Test]
    public async Task Borrowers_Share_One_Scope_Until_The_Session_Ends()
    {
        ScopeSourceAttribute.Reset();
        var session = new Session();
        for (var i = 0; i < 3; i++) await session.InjectAsync(new ScopedStatic<int>());

        var service = ScopedStatic<int>.Service!;
        await session.StartAsync();
        await session.InjectAsync(new ScopedStatic<int>());

        await Assert.That(ScopedStatic<int>.Service).IsSameReferenceAs(service);
        await Assert.That(service.Scope.Attribute.Scopes).IsEqualTo(1);
        await Assert.That(service.Scope.DisposeCount).IsEqualTo(0);

        await session.EndAsync();
        await session.EndAsync();
        await Assert.That(service.Scope.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task A_Session_That_Runs_No_Tests_Resolves_But_Does_Not_Initialize()
    {
        var session = new Session();
        await session.InjectAsync(new ListOnly());
        var fixture = ListOnly.Fixture!;

        await Assert.That(fixture.Initializations).IsEqualTo(0);
        await session.EndAsync();
        await Assert.That(fixture.Initializations).IsEqualTo(0);
        await Assert.That(fixture.Disposals).IsEqualTo(1);
    }

    [Test]
    public async Task A_Value_Resolved_Before_The_Start_Is_Initialized_Once_After_It()
    {
        var session = new Session();
        await session.InjectAsync(new TwoPhases());
        var fixture = TwoPhases.Fixture!;
        await session.StartAsync();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => session.InjectAsync(new TwoPhases())));

        await Assert.That(TwoPhases.Fixture).IsSameReferenceAs(fixture);
        await Assert.That(fixture.Initializations).IsEqualTo(1);
        await session.EndAsync();
        await Assert.That(fixture.Disposals).IsEqualTo(1);
    }

    [Test]
    public async Task Cancelling_The_First_Borrower_Does_Not_Cancel_The_Session_Value()
    {
        Slow.Reset();
        var session = new Session();
        await session.StartAsync();
        using var cancellation = new CancellationTokenSource();
        var first = session.InjectAsync(new Slow(), cancellation.Token);
        await Slow.Created.Task;
        cancellation.Cancel();
        // Property injection wraps the cancellation.
        await Assert.That(() => first).Throws<InvalidOperationException>();

        var second = session.InjectAsync(new Slow());
        Slow.Finish.SetResult(true);
        await second;

        await Assert.That(Slow.Fixture!.Completed).IsTrue();
        await session.EndAsync();
    }

    [Test]
    public async Task A_Cancelled_Session_Releases_A_Fixture_Before_The_Statics_Of_Its_Type()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new Session();
        await session.InjectAsync(new OwnerHolder());
        var owner = OwnerHolder.Owner!;
        var dependency = Owner.Dependency!;

        await session.StartAsync(cancellation.Token);
        var initialization = session.InjectAsync(new OwnerHolder());
        await owner.Started.Task;
        cancellation.Cancel();
        // Property injection wraps the cancellation.
        await Assert.That(() => initialization).Throws<InvalidOperationException>();
        await session.EndAsync();
        // The initializer still runs, so neither may be released yet.
        await Assert.That(dependency.Disposals).IsEqualTo(0);
        owner.Finish.SetResult(true);

        await Assert.That(await owner.DependencyDisposalsAtDisposal.Task).IsEqualTo(0);
        await dependency.Disposed.Task;
        await Assert.That(dependency.Disposals).IsEqualTo(1);
    }

    [Test]
    public async Task Entries_That_Need_Each_Other_Do_Not_Deadlock_When_Requested_In_Opposite_Order()
    {
        BothRunningSourceAttribute.Reset();
        var session = new Session();
        // Neither source returns before both are running, so each entry finds the other one busy.
        await Task.WhenAll(session.InjectAsync(new Left()), session.InjectAsync(new Right()));

        await Assert.That(Left.Right).IsNotNull();
        await Assert.That(Right.Left).IsNotNull();
        await Assert.That(BothRunningSourceAttribute.Calls).IsEqualTo(2);
        await session.EndAsync();
    }

    [Test]
    public async Task A_Cancelled_Session_Ends_Without_Its_Pending_Source_And_Releases_The_Result_Later()
    {
        PendingSourceAttribute.Reset();
        using var cancellation = new CancellationTokenSource();
        var session = new Session();
        await session.StartAsync(cancellation.Token);
        var injection = session.InjectAsync(new UsesPendingSource());
        await PendingSourceAttribute.Requested.Task;
        cancellation.Cancel();

        // Both must finish while the source is still pending.
        await Assert.That(() => injection).Throws<InvalidOperationException>();
        await session.EndAsync();

        var result = new PendingResult();
        PendingSourceAttribute.Result.SetResult(result);
        await result.Disposed.Task;
        await Assert.That(UsesPendingSource.Fixture).IsNull();
    }

    [Test]
    public async Task The_First_Borrower_Gets_The_Original_Initialization_Error()
    {
        var session = new Session();
        await session.InjectAsync(new FailsToInitialize());
        await session.StartAsync();
        await session.InitializeBorrowedAsync();

        var first = await Assert.That(() => session.InjectAsync(new FailsToInitialize())).Throws<InvalidOperationException>();
        var second = await Assert.That(() => session.InjectAsync(new FailsToInitialize())).Throws<InvalidOperationException>();

        // Property injection adds the outer exception.
        await Assert.That(first!.InnerException).IsTypeOf<NotSupportedException>();
        await Assert.That(second!.InnerException).IsTypeOf<InvalidOperationException>();
        await Assert.That(second.InnerException!.InnerException).IsTypeOf<NotSupportedException>();
        await session.EndAsync();
    }

    [Test]
    public async Task A_Source_Stays_Open_Until_Its_Value_Is_Prepared()
    {
        var session = new Session();
        var holder = new UsesSourceResource();
        await session.InjectAsync(holder);

        foreach (var value in new[] { holder.Instance!, UsesSourceResource.Shared! })
        {
            await Assert.That(value.WasOpenDuringDiscovery).IsTrue();
            await Assert.That(value.Resource.IsOpen).IsFalse();
        }

        await session.EndAsync();
    }

    [Test]
    public async Task A_Struct_Is_Not_Constructed_To_Set_Its_Static_Property()
    {
        var session = new Session();
        await session.InjectAsync(new ThrowingStruct(1));

        await Assert.That(ThrowingStruct.Shared).IsEqualTo("value");
        await session.EndAsync();
    }

    [Test]
    public async Task A_Struct_Setter_From_An_Older_Generator_Still_Works()
    {
        PropertySourceRegistry.Register(typeof(LegacyStruct), new LegacyStructSource());
        var session = new Session();
        await session.InjectAsync(new LegacyStruct(1));

        await Assert.That(LegacyStruct.Shared).IsEqualTo("value");
        await session.EndAsync();
    }

    [Test]
    public async Task Metadata_Of_A_Derived_Type_Can_Supply_An_Unannotated_Base_Static()
    {
        // Reflection mode reads only attributes.
        if (!SourceRegistrar.IsEnabled) return;

        PropertySourceRegistry.Register(typeof(SuppliesBaseStatic), new BaseStaticSource());
        var session = new Session();
        await session.InjectAsync(new SuppliesBaseStatic());

        await Assert.That(HasUnannotatedStatic.Shared).IsEqualTo("supplied");
        await session.EndAsync();
    }

    private class HasUnannotatedStatic
    {
        public static string? Shared { get; set; }
    }

    private sealed class SuppliesBaseStatic : HasUnannotatedStatic;

    private sealed class BaseStaticSource : IPropertySource
    {
        public Type Type => typeof(SuppliesBaseStatic);
        public bool ShouldInitialize => true;

        public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata()
        {
            yield return new PropertyInjectionMetadata
            {
                ContainingType = typeof(SuppliesBaseStatic), PropertyName = nameof(HasUnannotatedStatic.Shared), PropertyType = typeof(string),
                CreateDataSource = static () => new ArgumentsAttribute("supplied"),
                SetProperty = static (_, value) => HasUnannotatedStatic.Shared = (string?) value
            };
        }
    }

    private sealed class Session
    {
        private readonly StaticPropertyHandler _handler;
        private readonly PropertyInjector _injector;

        public Session()
        {
            var context = new TestSessionContext(new TestDiscoveryContext(new BeforeTestDiscoveryContext { TestFilter = null }) { TestFilter = null })
            {
                Id = Guid.NewGuid().ToString(), TestFilter = null
            };
            var tracker = new ObjectTracker(new(), GlobalContext.Current.Disposer);
            StaticPropertyHandler? handler = null;
            ObjectLifecycleService? service = null;
            _injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), context.Id, new Lazy<StaticPropertyHandler>(() => handler!));
            var injector = new Lazy<PropertyInjector>(() => _injector);
            service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), tracker);
            _handler = handler = new StaticPropertyHandler(null!, tracker, null!, injector, context);
        }

        public Task InjectAsync(object instance, CancellationToken cancellationToken = default)
            => _injector.InjectPropertiesAsync(instance, new ConcurrentDictionary<string, object?>(), null, new TestContextEvents(), cancellationToken);

        public Task StartAsync(CancellationToken cancellationToken = default) => _handler.InitializeStaticPropertiesAsync([], cancellationToken);

        public Task InitializeBorrowedAsync() => _handler.InitializeBorrowedPropertiesAsync(CancellationToken.None);

        public Task EndAsync() => _handler.ReleaseSessionCallbacksAfterFailedInitializationAsync().AsTask();
    }

    // Nothing is generated for an open generic type.
    internal sealed class ScopedStatic<T>
    {
        [ScopeSource]
        public static Service? Service { get; set; }
    }

    internal sealed record Service(Scope Scope);

    internal sealed class Scope(ScopeSourceAttribute attribute) : IDisposable
    {
        public ScopeSourceAttribute Attribute => attribute;
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    internal sealed class ScopeSourceAttribute : DependencyInjectionDataSourceAttribute<Scope>
    {
        private static int _scopes;
        public int Scopes => _scopes;
        public static void Reset() => _scopes = 0;

        public override Scope CreateScope(DataGeneratorMetadata metadata)
        {
            Interlocked.Increment(ref _scopes);
            return new(this);
        }

        public override object Create(Scope scope, Type type) => new Service(scope);
    }

    internal sealed class ListOnly
    {
        [NewInstance<CountingFixture>]
        public static CountingFixture? Fixture { get; set; }
    }

    internal sealed class TwoPhases
    {
        [NewInstance<CountingFixture>]
        public static CountingFixture? Fixture { get; set; }
    }

    internal sealed class CountingFixture : IAsyncInitializer, IDisposable
    {
        private int _initializations;
        public int Initializations => _initializations;
        public int Disposals { get; private set; }
        public TaskCompletionSource<bool> Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task InitializeAsync()
        {
            Interlocked.Increment(ref _initializations);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            Disposals++;
            Disposed.TrySetResult(true);
        }
    }

    internal sealed class Slow
    {
        public static TaskCompletionSource<bool> Created { get; private set; } = null!;
        public static TaskCompletionSource<bool> Finish { get; private set; } = null!;

        public static void Reset()
        {
            Created = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        [NewInstance<SlowFixture>]
        public static SlowFixture? Fixture { get; set; }
    }

    internal sealed class SlowFixture : IAsyncInitializer
    {
        public bool Completed { get; private set; }

        public async Task InitializeAsync()
        {
            Slow.Created.SetResult(true);
            await Slow.Finish.Task;
            Completed = true;
        }
    }

    internal sealed class OwnerHolder
    {
        [NewInstance<Owner>]
        public static Owner? Owner { get; set; }
    }

    internal sealed class Owner : IAsyncInitializer, IDisposable
    {
        [NewInstance<CountingFixture>]
        public static CountingFixture? Dependency { get; set; }

        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> DependencyDisposalsAtDisposal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task InitializeAsync()
        {
            Started.SetResult(true);
            return Finish.Task;
        }

        public void Dispose() => DependencyDisposalsAtDisposal.SetResult(Dependency!.Disposals);
    }

    internal sealed class Left
    {
        [BothRunningSource]
        public static Right? Right { get; set; }
    }

    internal sealed class Right
    {
        [BothRunningSource]
        public static Left? Left { get; set; }
    }

    internal sealed class BothRunningSourceAttribute : Attribute, IDataSourceAttribute
    {
        private static TaskCompletionSource<bool> s_bothRunning = null!;
        private static int _calls;
        public static int Calls => _calls;

        public static void Reset()
        {
            s_bothRunning = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _calls = 0;
        }

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            if (Interlocked.Increment(ref _calls) == 2) s_bothRunning.SetResult(true);
            await s_bothRunning.Task;
            object value = ((PropertyMetadata) metadata.MembersToGenerate[0]).Type == typeof(Left) ? new Left() : new Right();
            yield return () => Task.FromResult<object?[]?>([value]);
        }
    }

    // Implements IDataSourceAttribute directly, so no static initializer is generated.
    internal sealed class NewInstanceAttribute<T> : Attribute, IDataSourceAttribute where T : new()
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            yield return () => Task.FromResult<object?[]?>([new T()]);
            await Task.CompletedTask;
        }
    }

    internal sealed class UsesPendingSource
    {
        [PendingSource]
        public static PendingResult? Fixture { get; set; }
    }

    internal sealed class PendingResult : IDisposable
    {
        public TaskCompletionSource<bool> Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() => Disposed.SetResult(true);
    }

    internal sealed class PendingSourceAttribute : Attribute, IDataSourceAttribute
    {
        public static TaskCompletionSource<bool> Requested { get; private set; } = null!;
        public static TaskCompletionSource<PendingResult> Result { get; private set; } = null!;

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public static void Reset()
        {
            Requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            yield return () =>
            {
                Requested.SetResult(true);
                return Task.FromResult<object?[]?>([Result.Task]);
            };
            await Task.CompletedTask;
        }
    }

    internal sealed class FailsToInitialize
    {
        [NewInstance<FailingFixture>]
        public static FailingFixture? Fixture { get; set; }
    }

    internal sealed class FailingFixture : IAsyncInitializer
    {
        public Task InitializeAsync() => throw new NotSupportedException();
    }

    internal sealed class UsesSourceResource
    {
        [OpenResourceSource]
        public static NeedsOpenResource? Shared { get; set; }

        [OpenResourceSource]
        public NeedsOpenResource? Instance { get; set; }
    }

    internal sealed class Resource
    {
        public bool IsOpen { get; set; } = true;
    }

    internal sealed class NeedsOpenResource(Resource resource) : IAsyncDiscoveryInitializer
    {
        public Resource Resource => resource;
        public bool WasOpenDuringDiscovery { get; private set; }

        public Task InitializeAsync()
        {
            WasOpenDuringDiscovery = resource.IsOpen;
            return Task.CompletedTask;
        }
    }

    internal sealed class OpenResourceSourceAttribute : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            var resource = new Resource();
            try
            {
                yield return () => Task.FromResult<object?[]?>([new NeedsOpenResource(resource)]);
                await Task.CompletedTask;
            }
            finally
            {
                resource.IsOpen = false;
            }
        }
    }

    // Private, so that no source is generated for it.
    private readonly struct LegacyStruct
    {
        public LegacyStruct() => throw new NotSupportedException();
        public LegacyStruct(int value) => Value = value;

        public int Value { get; }

        [Arguments("value")]
        public static string? Shared { get; set; }
    }

    private sealed class LegacyStructSource : IPropertySource
    {
        public Type Type => typeof(LegacyStruct);
        public bool ShouldInitialize => true;

        public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata()
        {
            yield return new PropertyInjectionMetadata
            {
                ContainingType = typeof(LegacyStruct), PropertyName = nameof(LegacyStruct.Shared), PropertyType = typeof(string),
                CreateDataSource = static () => new ArgumentsAttribute("value"),
                SetProperty = static (instance, value) =>
                {
                    _ = (LegacyStruct) instance;
                    LegacyStruct.Shared = (string?) value;
                }
            };
        }
    }

    internal readonly struct ThrowingStruct
    {
        public ThrowingStruct() => throw new NotSupportedException();
        public ThrowingStruct(int value) => Value = value;

        public int Value { get; }

        [Arguments("value")]
        public static string? Shared { get; set; }
    }
}
