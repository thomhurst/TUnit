using System.Collections.Concurrent;
using TUnit.Core.Interfaces;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class PropertyInjectorTests
{
    [Test]
    public async Task Unannotated_Hider_Does_Not_Suppress_Injection_Into_The_Base_Property()
    {
        var fixture = new ClosedHider();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(((InjectedBase)fixture).Child).IsNotNull();
        await Assert.That(fixture.Child).IsNull();
    }

    public class InjectedBase
    {
        [ClassDataSource<Dependency>]
        public Dependency? Child { get; set; }
    }

    public class WritableHider<T> : InjectedBase
    {
        public new object? Child { get; set; }
    }

    public sealed class ClosedHider : WritableHider<int>;
    public sealed class Dependency;

    [Test]
    public async Task Closed_Generic_Injection_Sets_The_Annotated_Base_Through_Its_Protected_Setter()
    {
        var fixture = new ForwardingHider<int>();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(((ProtectedBase<int>)fixture).Child).IsNotNull();
        await Assert.That(fixture.Initial).IsNotNull();
        await Assert.That(fixture.Hidden).IsNotNull();
        await Assert.That(fixture.Forwarded).IsNotNull();
        await Assert.That(fixture.Number).IsEqualTo(42);
        await Assert.That(fixture.Other).IsNotNull();
        await Assert.That(fixture.HiderCalled).IsFalse();
    }

    [Test]
    public async Task Closed_Generic_Injection_Preserves_A_Populated_Nonpublic_Base_Property()
    {
        var existing = new Dependency();
        var fixture = new ForwardingHider<int> { Hidden = existing };
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(ReferenceEquals(existing, fixture.Hidden)).IsTrue();

        var child = new ExternalObjectOwnershipTests.Initializer();
        var inherited = new AccessorHider<int> { Inherited = child };
        await injector.InjectPropertiesAsync(inherited, new(), null, new());
        await Assert.That(ReferenceEquals(child, inherited.Inherited)).IsTrue();
    }

    [Test]
    public async Task Closed_Generic_Injection_Distinguishes_A_Setter_Override_From_A_Write_Only_Property()
    {
        var fixture = new AccessorHider<int>();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        var graph = new Core.Discovery.ObjectGraphDiscoverer().DiscoverNestedObjectGraph(fixture);

        await Assert.That(fixture.Inherited).IsNotNull();
        await Assert.That(graph.GetObjectsAtDepth(1)).Contains(fixture.Inherited!);
        await Assert.That(fixture.WriteOnly).IsNull();
        await Assert.That(fixture.Old).IsNull();
    }

    [Test]
    public async Task Static_Discovery_Reads_The_Getter_Restored_After_A_Setter_Override_Once()
    {
        var fixture = new RestoredGetter<int>();
        var graph = new Core.Discovery.ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(graph[1].Count).IsEqualTo(1);
    }

    public class RestoredGetter<T> : AccessorBase<T>, IAsyncInitializer
    {
        public int Reads;
        public override ExternalObjectOwnershipTests.Initializer? Inherited
        {
            get
            {
                Reads++;
                return new();
            }
            set { }
        }
        public Task InitializeAsync() => Task.CompletedTask;
    }

    public class AccessorRoot<T>
    {
        public virtual ExternalObjectOwnershipTests.Initializer? Inherited { get; set; }
    }

    public class AccessorBase<T> : AccessorRoot<T>
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public override ExternalObjectOwnershipTests.Initializer? Inherited { set => base.Inherited = value; }

        [ClassDataSource<Dependency>]
        public Dependency? WriteOnly { set => throw new InvalidOperationException("Write only"); }

        [ClassDataSource<Dependency>]
        public Dependency? Old { [Obsolete("old", true)] get; set; }
    }

    public class AccessorHider<T> : AccessorBase<T>
    {
        public new Dependency? WriteOnly { get; set; }
        public new Dependency? Old { get; set; }
    }

    public class ProtectedRoot<T>
    {
        protected virtual Dependency? Forwarded { get; set; }
    }

    public class ProtectedBase<T> : ProtectedRoot<T>
    {
        [ClassDataSource<Dependency>]
        protected override Dependency? Forwarded { set => base.Forwarded = value; }

        [ClassDataSource<Dependency>]
        public Dependency? Child { get; protected set; }

        [Arguments(42)]
        public int? Number { get; protected set; }

        [ClassDataSource<Dependency>]
        public Dependency? Initial { protected get; init; }

        [ClassDataSource<Dependency>]
        protected Dependency? Hidden { get; set; }
    }

    public class ForwardingHider<T> : ProtectedBase<T>
    {
        public bool HiderCalled;
        public new Dependency? Forwarded { get => base.Forwarded; set => base.Forwarded = value; }
        public new Dependency? Initial => base.Initial;
        public new Dependency? Hidden { get => base.Hidden; set => base.Hidden = value; }
        public new Dependency? Child
        {
            get => base.Child;
            set
            {
                HiderCalled = true;
                base.Child = value;
            }
        }

        [ClassDataSource<Dependency>]
        public Dependency? Other { get; set; }
    }

    public class GenericConsumer
    {
        [ClassDataSource<ForwardingHider<int>>]
        public ForwardingHider<int>? Value { get; set; }

        [ClassDataSource<AccessorHider<int>>]
        public AccessorHider<int>? Accessors { get; set; }

        [ClassDataSource<RestoredGetter<int>>]
        public RestoredGetter<int>? Restored { get; set; }
    }

    [Test]
    public async Task ResolveAndCacheProperties_CachesInjectedProperties()
    {
        var context = CreateContext<ReusedDiscoveryInstanceTestClass>();

        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.ResolveAndCachePropertiesAsync(
            typeof(ReusedDiscoveryInstanceTestClass),
            context.StateBag.Items,
            context.Metadata.TestDetails.MethodMetadata,
            context.InternalEvents,
            context);

        await Assert.That(context.Metadata.TestDetails.TestClassInjectedPropertyArguments).Count().IsEqualTo(1);
        await Assert.That(context.Metadata.TestDetails.TestClassInjectedPropertyArguments.Values.Single())
            .IsTypeOf<ReusedDiscoveryInstanceFixture>();
    }

    private static TestContext CreateContext<T>() where T : class
    {
        var classMetadata = new ClassMetadata
        {
            Type = typeof(T),
            TypeInfo = new ConcreteType(typeof(T)),
            Name = typeof(T).Name,
            Namespace = typeof(T).Namespace ?? string.Empty,
            Assembly = new AssemblyMetadata
            {
                Name = typeof(T).Assembly.GetName().Name ?? string.Empty
            },
            Parent = null,
            Parameters = [],
            Properties = []
        };

        var methodMetadata = MethodMetadataFactory.Create(
            "Test",
            typeof(T),
            typeof(Task),
            classMetadata);

        var beforeDiscoveryContext = new BeforeTestDiscoveryContext { TestFilter = null };
        var discoveryContext = new TestDiscoveryContext(beforeDiscoveryContext) { TestFilter = null };
        var sessionContext = new TestSessionContext(discoveryContext)
        {
            Id = Guid.NewGuid().ToString(),
            TestFilter = null
        };
        var assemblyContext = new AssemblyHookContext(sessionContext)
        {
            Assembly = typeof(T).Assembly
        };
        var classContext = new ClassHookContext(assemblyContext)
        {
            ClassType = typeof(T)
        };
        var builderContext = new TestBuilderContext
        {
            TestMetadata = methodMetadata
        };

        var context = new TestContext("Test", new EmptyServiceProvider(), classContext, builderContext, CancellationToken.None);
        context.TestDetails = new TestDetails<T>([])
        {
            TestId = "Test",
            TestName = "Test",
            ClassType = typeof(T),
            MethodName = "Test",
            ClassInstance = PlaceholderInstance.Instance,
            TestMethodArguments = [],
            TestClassArguments = [],
            MethodMetadata = methodMetadata,
            ReturnType = typeof(Task),
            AttributesByType = new Dictionary<Type, IReadOnlyList<Attribute>>()
        };

        return context;
    }

    private sealed class ReusedDiscoveryInstanceFixture;

    private sealed class ReusedDiscoveryInstanceTestClass
    {
        [ClassDataSource<ReusedDiscoveryInstanceFixture>(Shared = SharedType.PerTestSession)]
        public required ReusedDiscoveryInstanceFixture Fixture { get; set; }
    }

    private sealed class PassthroughInitializationCallback : IInitializationCallback
    {
        public ValueTask<T> EnsureInitializedAsync<T>(
            T obj,
            ConcurrentDictionary<string, object?>? objectBag = null,
            MethodMetadata? methodMetadata = null,
            TestContextEvents? events = null,
            CancellationToken cancellationToken = default) where T : notnull
        {
            return ValueTask.FromResult(obj);
        }
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
