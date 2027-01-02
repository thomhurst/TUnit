using System.Collections.Concurrent;
using TUnit.Core.Discovery;
using TUnit.Core.Interfaces;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class PropertyInjectorTests
{
    [Test]
    public async Task Failed_Assignment_Only_Exposes_The_Attempted_Value_To_Ownership_Recovery()
    {
        var fixture = new object();
        var child = new object();
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        var recover = Core.PropertyInjection.PropertyAssignment.ForOwnership(slot.Get, child);

        await Assert.That(() => slot.Set(fixture, child)).Throws<InvalidOperationException>();
        await Assert.That(slot.Get(fixture)).IsNull();
        await Assert.That(ReferenceEquals(recover(fixture), child)).IsTrue();
        await Assert.That(Core.PropertyInjection.PropertyAssignment.ForOwnership(_ => null, child)(fixture)).IsNull();
    }

    [Test]
    public async Task Arguments_Null_Overrides_An_Instance_Properties_Default_Reflection_Mode()
    {
        var fixture = new NullArgumentsInstanceFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(fixture.Value).IsNull();
    }

    [Test]
    public async Task Arguments_Null_Overrides_An_Instance_Properties_Default_Source_Generated_Mode()
    {
        var fixture = new NullArgumentsInstanceFixture();
        PropertySourceRegistry.Register(fixture.GetType(), new NullArgumentsPropertySource(typeof(NullArgumentsInstanceFixture), nameof(NullArgumentsInstanceFixture.Value)));
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(fixture.Value).IsNull();
    }

    [Test]
    public async Task Arguments_Null_Overrides_A_Static_Properties_Default_Reflection_Mode()
    {
        NullArgumentsStaticFixture.Value = "default";
        var fixture = new NullArgumentsStaticFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(NullArgumentsStaticFixture.Value).IsNull();
    }

    [Test]
    public async Task Arguments_Null_Overrides_A_Static_Properties_Default_Source_Generated_Mode()
    {
        NullArgumentsStaticFixture.Value = "default";
        PropertySourceRegistry.Register(typeof(NullArgumentsStaticFixture), new NullArgumentsPropertySource(typeof(NullArgumentsStaticFixture), nameof(NullArgumentsStaticFixture.Value)));
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.InjectPropertiesAsync(new NullArgumentsStaticFixture(), new(), null, new());

        await Assert.That(NullArgumentsStaticFixture.Value).IsNull();
    }

    [Test]
    public async Task Write_Only_Scalars_Are_Assigned_Without_A_Tracking_Getter()
    {
        var fixture = new ScalarDestination();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(fixture.ReceivedNumber).IsEqualTo(42);
        await Assert.That(fixture.ReceivedText).IsEqualTo("ready");
        await Assert.That(fixture.ReceivedOptional).IsEqualTo(17);
    }

    // Exercise the reflection injector without generating a getter for a set-only member.
    internal sealed class NullArgumentsInstanceFixture
    {
        [Arguments(null)]
        public string? Value { get; set; } = "default";
    }

    internal sealed class NullArgumentsStaticFixture
    {
        [Arguments(null)]
        public static string? Value { get; set; } = "default";
    }

    private sealed class NullArgumentsPropertySource(Type type, string propertyName) : IPropertySource
    {
        public Type Type => type;
        public bool ShouldInitialize => true;

        public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata() =>
        [
            new()
            {
                ContainingType = type,
                PropertyName = propertyName,
                PropertyType = typeof(string),
                CreateDataSource = () => new ArgumentsAttribute((object?)null),
                SetProperty = (obj, value) =>
                {
                    if (type == typeof(NullArgumentsStaticFixture))
                    {
                        NullArgumentsStaticFixture.Value = (string?)value;
                    }
                    else
                    {
                        ((NullArgumentsInstanceFixture)obj).Value = (string?)value;
                    }
                }
            }
        ];
    }

    private sealed class ScalarDestination
    {
        internal int ReceivedNumber;
        internal string? ReceivedText;
        internal int? ReceivedOptional;

        [Arguments(42)] public int Number { set => ReceivedNumber = value; }
        [Arguments("ready")] public string Text { set => ReceivedText = value; }
        [Arguments(17)] public int? Optional { set => ReceivedOptional = value; }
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

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Legacy_Metadata_Without_A_Getter_Can_Inject_An_Internal_Property(bool inherited)
    {
        var fixture = inherited ? new DerivedFixture() : new InternalFixture();
        PropertySourceRegistry.Register(fixture.GetType(), new LegacySource(fixture.GetType()));
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo("injected");
        fixture.Value = "existing";
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo("existing");
    }

    [Test]
    public async Task Populated_Check_Preserves_A_Lazy_Child_In_The_Boxed_Fixture()
    {
        object fixture = new LazyFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");

        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        var stored = ((LazyFixture)fixture).Stored;
        await Assert.That(stored).IsNotNull();
        var graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(ReferenceEquals(graph[1].Single(), stored)).IsTrue();
    }

    public struct LazyFixture
    {
        public ExternalObjectOwnershipTests.Initializer? Stored;

        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Child
        {
            get => Stored ??= new();
            set => throw new InvalidOperationException("The getter has already created the child.");
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Cached_Getter_Preserves_The_Original_Exception(bool cancellation)
    {
        Exception failure = cancellation ? new OperationCanceledException() : new InvalidOperationException();
        var fixture = new ThrowingFixture(failure);
        var metadata = new PropertyInjectionMetadata
        {
            ContainingType = typeof(ThrowingFixture), PropertyName = nameof(ThrowingFixture.Value), PropertyType = typeof(string),
            CreateDataSource = () => throw new NotSupportedException(),
            SetProperty = (_, _) => throw new NotSupportedException()
        };
        var getter = metadata.GetOrCreateGetter()!;

        var error = await Assert.That(() => getter(fixture)).ThrowsException();
        await Assert.That(ReferenceEquals(error, failure)).IsTrue();
    }

    private class ThrowingFixture(Exception failure)
    {
        public string Value { protected get => throw failure; set { } }
    }

    private class InternalFixture
    {
        [Arguments("injected")]
        internal string? Value { get; set; }
    }

    private sealed class DerivedFixture : InternalFixture;

    [Test]
    public async Task Legacy_Getter_Is_Read_Once_Without_Excluding_A_Hidden_Initializer()
    {
        var inherited = new InheritedInitializer();
        var hidden = new HidingInitializer();
        PropertySourceRegistry.Register(inherited.GetType(), new InitializerSource(inherited.GetType()));
        PropertySourceRegistry.Register(hidden.GetType(), new InitializerSource(hidden.GetType()));
        // The inherited case uses the generator's own initializer registration.
        // Explicitly select the base getter alongside the hidden injection slot.
        InitializerPropertyRegistry.Register(typeof(HidingInitializer),
        [
            new()
            {
                DeclaringType = typeof(InitializerBase), PropertyName = nameof(InitializerBase.Child), PropertyType = typeof(IAsyncInitializer),
                GetValue = obj => ((InitializerBase)obj).Child
            }
        ]);

        var discoverer = new ObjectGraphDiscoverer();
        var inheritedGraph = discoverer.DiscoverStaticPropertyTrackableObjects(inherited, default);
        var hiddenGraph = discoverer.DiscoverStaticPropertyTrackableObjects(hidden, default);

        await Assert.That(inherited.Reads).IsEqualTo(1);
        await Assert.That(inheritedGraph[1].Count).IsEqualTo(1);
        await Assert.That(hidden.Reads).IsEqualTo(1);
        await Assert.That(hiddenGraph[1].Count).IsEqualTo(2);
    }

    [Test]
    public async Task Legacy_Setter_Override_Keeps_The_Inherited_Initializer()
    {
        var fixture = new SetterOverride();
        PropertySourceRegistry.Register(typeof(SetterOverride), new InitializerSource(typeof(SetterOverride)));

        var graph = new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default);
        await Assert.That(fixture.Reads).IsEqualTo(1);
        await Assert.That(ReferenceEquals(graph[1].Single(), fixture.Stored)).IsTrue();
    }

    internal class VirtualInitializer : IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
        internal int Reads;
        internal IAsyncInitializer Stored = new ExternalObjectOwnershipTests.Initializer();
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public virtual IAsyncInitializer Child
        {
            get { Reads++; return Stored; }
            set => Stored = value;
        }
    }

    private sealed class SetterOverride : VirtualInitializer
    {
        public override IAsyncInitializer Child { set => base.Child = value; }
    }

    [Test]
    public async Task Static_Discovery_Preserves_Cancellation_From_An_Injected_Getter()
    {
        var failure = new OperationCanceledException();
        var fixture = new CancelledInitializer { Failure = failure };
        PropertySourceRegistry.Register(fixture.GetType(), new InitializerSource(fixture.GetType()));

        var error = await Assert.That(() => new ObjectGraphDiscoverer().DiscoverStaticPropertyTrackableObjects(fixture, default))
            .Throws<OperationCanceledException>();
        await Assert.That(ReferenceEquals(error, failure)).IsTrue();
    }

    internal class InitializerBase : IAsyncInitializer
    {
        public Task InitializeAsync() => Task.CompletedTask;
        internal int Reads;
        internal Exception? Failure;
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        internal IAsyncInitializer Child
        {
            get
            {
                Reads++;
                if (Failure != null) throw Failure;
                return new ExternalObjectOwnershipTests.Initializer();
            }
            set => throw new NotSupportedException();
        }
    }

    private sealed class InitializerSource(Type type) : IPropertySource
    {
        public Type Type => type;
        public bool ShouldInitialize => true;
        public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata() =>
        [
            new()
            {
                ContainingType = Type, PropertyName = nameof(InitializerBase.Child), PropertyType = typeof(IAsyncInitializer),
                CreateDataSource = () => throw new NotSupportedException(),
                SetProperty = (_, _) => throw new NotSupportedException()
            }
        ];
    }

    private sealed class InheritedInitializer : InitializerBase;
    private sealed class CancelledInitializer : InitializerBase;

    private sealed class HidingInitializer : InitializerBase
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        internal new IAsyncInitializer Child { get; set; } = new ExternalObjectOwnershipTests.Initializer();
    }

    private sealed class LegacySource(Type type) : IPropertySource
    {
        public Type Type => type;
        public bool ShouldInitialize => true;
        public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata() =>
        [
            new()
            {
                ContainingType = Type, PropertyName = nameof(InternalFixture.Value), PropertyType = typeof(string),
                CreateDataSource = () => new ArgumentsAttribute("injected"),
                SetProperty = (obj, value) => ((InternalFixture)obj).Value = (string?)value
            }
        ];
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
