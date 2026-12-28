using System.Collections.Concurrent;
using NSubstitute;
using TUnit.Core.Discovery;
using TUnit.Core.Enums;
using TUnit.Core.Interfaces;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class PropertyInjectorTests
{
    [Test]
    public async Task Concrete_Base_Can_Use_A_Provider_Declared_Only_On_The_Derived_Fixture()
    {
        var property = typeof(HasProvider).GetProperty(nameof(HasProvider.Value))!;
        var source = new MethodDataSourceAttribute(nameof(HidesProvider.OnlyOnDerived));
        var metadata = DataGeneratorMetadataCreator.CreateForPropertyInjection(property, typeof(HasProvider), null, source, "session", testClassInstance: new HidesProvider());
        var values = new List<object?>();
        await foreach (var row in source.GetDataRowsAsync(metadata))
            values.Add((await row())![0]);
        await Assert.That(values).IsEquivalentTo(new object?[] { 43 });
    }

    [Test]
    public async Task Inherited_Property_Keeps_The_Derived_Provider_When_Only_The_Provider_Is_Hidden()
    {
        var fixture = new HidesProvider();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo(42);
    }

    [Test]
    public async Task Property_Override_Keeps_The_Derived_Provider()
    {
        var fixture = new OverridesValue();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo(42);
    }

    [Test]
    public Task Registration_Uses_The_Derived_Provider_Before_The_Fixture_Exists()
        => AssertRegisteredValueAsync(() => new HidesProvider(), fixture => fixture.Value);

    [Test]
    public Task Registration_Does_Not_Construct_A_Derived_Fixture_For_An_Inherited_Instance_Provider()
        => AssertRegisteredValueAsync(() => new NeedsConstructorArgument(1), fixture => fixture.Value);

    [Test]
    public Task Registration_Keeps_A_Usable_Instance_Provider_When_A_Derived_Method_Needs_A_Fixture()
        => AssertRegisteredValueAsync(() => new HidesInstanceProvider(1), fixture => fixture.Value);

    [Test]
    public Task Registration_Keeps_A_Constructible_Base_Receiver_For_An_Instance_Provider()
        => AssertRegisteredValueAsync(() => new ThrowingInstanceProvider(1), fixture => fixture.Value);

    [Test]
    public Task Registration_Uses_The_Derived_Instance_Provider_When_Only_It_Can_Be_Constructed()
        => AssertRegisteredValueAsync(() => new ConstructibleProvider(), fixture => fixture.Value, expected: 43);

    [Test]
    public async Task Registration_Keeps_A_Static_Provider_Without_Constructing_A_Derived_Fixture()
    {
        await AssertRegisteredValueAsync(() => new HidesStaticProvider(1), fixture => fixture.Value, expected: 1);

        var fixture = new HidesStaticProvider(1);
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo(43);
    }

    public sealed class HidesStaticProvider : HasProvider
    {
        public HidesStaticProvider() => throw new InvalidOperationException("Registration must not construct this fixture.");
        public HidesStaticProvider(int argument) { }
        public new int Rows() => 43;
    }

    public sealed class HidesInstanceProvider : InstanceProvider
    {
        public HidesInstanceProvider(int argument) { }
        public new int Rows() => 43;
    }

    public sealed class ThrowingInstanceProvider : InstanceProvider
    {
        public ThrowingInstanceProvider() => throw new InvalidOperationException("Registration must use the base receiver.");
        public ThrowingInstanceProvider(int argument) { }
        public new int Rows() => 43;
    }

    public class ProviderWithArgument
    {
        public ProviderWithArgument(int argument) { }
        [InstanceMethodDataSource(nameof(Rows))]
        public int Value { get; set; }
        public int Rows() => 42;
    }

    public sealed class ConstructibleProvider : ProviderWithArgument
    {
        public ConstructibleProvider() : base(1) { }
        public new int Rows() => 43;
    }

    public class InstanceProvider
    {
        [InstanceMethodDataSource(nameof(Rows))]
        public int Value { get; set; }
        public int Rows() => 42;
    }

    public sealed class NeedsConstructorArgument : InstanceProvider
    {
        public NeedsConstructorArgument(int argument) { }
    }

    private static async Task AssertRegisteredValueAsync<T>(Func<T> create, Func<T, int> read, int expected = 42) where T : class
    {
        var context = CreateContext<T>();
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session"));
        var service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        try
        {
            await service.RegisterTestAsync(context);
            var fixture = create();
            context.TestDetails.ClassInstance = fixture;
            await service.PrepareTestAsync(context);
            await service.InitializeTestObjectsAsync(context, default);
            await Assert.That(read(fixture)).IsEqualTo(expected);
        }
        finally
        {
            await service.CleanupTestAsync(context);
        }
    }

    [Test]
    public async Task An_Excluded_Injection_Is_Not_Read_By_Reflected_Initializer_Discovery()
    {
        var fixture = new RetiredInitializer();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        var graph = new Core.Discovery.ObjectGraphDiscoverer().DiscoverNestedObjectGraph(fixture);
        await Assert.That(graph.GetObjectsAtDepth(1)).IsEmpty();
    }

    public sealed class RetiredInitializer
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        public ExternalObjectOwnershipTests.Initializer Child
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException("Retired getter was invoked");
            set => throw new InvalidOperationException("Unexpected injection");
        }
    }

    public class HasProvider
    {
        [MethodDataSource(nameof(Rows))]
        public virtual int Value { get; set; }
        public static int Rows() => 1;
    }

    public sealed class OverridesValue : HasProvider
    {
        public override int Value { get; set; }
        public new static int Rows() => 42;
    }

    public sealed class HidesProvider : HasProvider
    {
        // The metadata name matches the inherited property, but this is a different signature.
        [System.Runtime.CompilerServices.IndexerName(nameof(Value))]
        public int this[int index] { get => index; set { } }
        public new static int Rows() => 42;
        public static int OnlyOnDerived() => 43;
    }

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
    [Arguments(false)]
    [Arguments(true)]
    public async Task Reflection_Plan_Still_Assigns_A_Write_Only_Property(bool inherited)
    {
        var fixture = inherited ? new WriteOnlyDerived { Number = 0 } : new WriteOnlyFixture { Number = 0 };
        var context = inherited ? CreateContext<WriteOnlyDerived>() : CreateContext<WriteOnlyFixture>();
        await AssertWriteOnlyInjection(fixture, context);
    }

    private static async Task AssertWriteOnlyInjection(WriteOnlyFixture fixture, TestContext context)
    {
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session"));
        var service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        try
        {
            await service.RegisterTestAsync(context);
            context.TestDetails.ClassInstance = fixture;
            await service.PrepareTestAsync(context);
            await service.InitializeTestObjectsAsync(context, default);
            await Assert.That(fixture.Assigned).IsEqualTo(42);
        }
        finally
        {
            await service.CleanupTestAsync(context);
        }
    }

    private sealed class WriteOnlyDerived : WriteOnlyFixture;

    [Test]
    public async Task Hand_Written_Source_Can_Supply_A_Setter_Without_An_Annotated_Getter()
    {
        PropertySourceRegistry.Register(typeof(ManualFixture), new ManualSource());
        var fixture = new ManualFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        // Reflection ignores the registry. There is deliberately no attribute on Number.
        await Assert.That(fixture.Assigned).IsEqualTo(SourceRegistrar.IsEnabled ? 42 : 0);
    }

    [Test]
    public async Task Indexers_Do_Not_Hide_Inherited_Write_Only_Injections()
    {
        PropertySourceRegistry.Register(typeof(ManualFixture), new ManualSource());
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        var manual = new IndexedManualFixture();
        await injector.InjectPropertiesAsync(manual, new(), null, new());
        await Assert.That(manual.Assigned).IsEqualTo(SourceRegistrar.IsEnabled ? 42 : 0);

        await AssertWriteOnlyInjection(new IndexedWriteOnlyFixture { Number = 0 }, CreateContext<IndexedWriteOnlyFixture>());
    }

    private sealed class IndexedManualFixture : ManualFixture
    {
        [System.Runtime.CompilerServices.IndexerName(nameof(Number))]
        public int this[int index] { set => throw new InvalidOperationException(); }
    }

    private sealed class IndexedWriteOnlyFixture : WriteOnlyFixture
    {
        [System.Runtime.CompilerServices.IndexerName(nameof(Number))]
        public int this[int index] { set => throw new InvalidOperationException(); }
    }

    private class ManualFixture
    {
        internal int Assigned;
        public int Number { set => Assigned = value; }
    }

    private sealed class ManualSource : IPropertySource
    {
        public Type Type => typeof(ManualFixture);
        public bool ShouldInitialize => true;
        public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata() =>
        [
            new()
            {
                ContainingType = Type, PropertyName = nameof(ManualFixture.Number), PropertyType = typeof(int),
                CreateDataSource = () => new ArgumentsAttribute(42),
                SetProperty = (obj, value) => ((ManualFixture)obj).Number = (int)value!
            }
        ];
    }

    [Test]
    public async Task Nested_Write_Only_Injection_Requires_A_Readable_Resource_For_Tracking()
    {
        var context = CreateContext<StaticPropertyHandlerCleanupTests.WriteOnlyParent>();
        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), "session"));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        try
        {
            var failure = await Assert.That(() => service.RegisterTestAsync(context)).ThrowsException();
            await Assert.That(failure!.ToString()).Contains("requires a getter");
        }
        finally
        {
            await service.CleanupTestAsync(context);
        }
    }

    [Test]
    public async Task A_Nearer_Property_Hides_An_Independently_Registered_Write_Only_Setter()
    {
        await Assert.That(await AssignedAsync(new VisibleSetter())).IsEqualTo(42);
        await Assert.That(await AssignedAsync(new ReadOnlyHider())).IsEqualTo(42);
        await Assert.That(await AssignedAsync(new HiddenSetter())).IsEqualTo(0);

        static async Task<int> AssignedAsync<T>(T fixture) where T : SetterBase
        {
            var context = CreateContext<T>();
            var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session"));
            var service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
            try
            {
                await service.RegisterTestAsync(context);
                context.TestDetails.ClassInstance = fixture;
                await service.PrepareTestAsync(context);
                return fixture.Assigned;
            }
            finally
            {
                await service.CleanupTestAsync(context);
            }
        }
    }

    public class SetterBase
    {
        internal int Assigned;
        [SetterSource]
        public int Number { set => Assigned = value; }
    }

    public sealed class SetterSourceAttribute : UntypedDataSourceGeneratorAttribute
    {
        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            var property = (PropertyMetadata)metadata.MembersToGenerate.Single();
            yield return () => [property.Getter(new SetterBase()) ?? 42];
        }
    }

    public sealed class VisibleSetter : SetterBase;
    public sealed class ReadOnlyHider : SetterBase
    {
        public new int Number => Assigned;
    }

    public sealed class HiddenSetter : SetterBase
    {
        public new int Number { get; set; }
    }

    private class WriteOnlyFixture
    {
        internal int Assigned;
        [Arguments(42)]
        public required int Number { set => Assigned = value; }
    }

    [Test]
    public async Task Setter_Override_Uses_The_Nearest_Getter_For_Obsolete_Checks()
    {
        var context = CreateContext<SetterLeaf>();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.ResolveAndCachePropertiesAsync(typeof(SetterLeaf), context.StateBag.Items,
            context.Metadata.TestDetails.MethodMetadata, context.InternalEvents, context);

        await Assert.That(context.TestDetails.TestClassInjectedPropertyArguments.Values.SingleOrDefault()).IsEqualTo(42);
    }

    public class ObsoleteRoot
    {
        public virtual int Number { [Obsolete("old", true)] get; set; }
    }

    public class ReadableMiddle : ObsoleteRoot
    {
        public override int Number { get; set; }
    }

    public sealed class SetterLeaf : ReadableMiddle
    {
        [Arguments(42)]
        public override int Number { set => base.Number = value; }
    }

    [Test]
    public async Task Setter_Override_Does_Not_Borrow_A_Getter_From_An_Obsolete_Property()
    {
        var fixture = new SetterOverRetiredProperty();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Assigned).IsFalse();
    }

    public class RetiredProperty
    {
        [Obsolete("Retired", true)]
        public virtual int Number { get => throw new InvalidOperationException("Retired getter was invoked"); set { } }
    }

    public sealed class SetterOverRetiredProperty : RetiredProperty
    {
        public bool Assigned;
        [Arguments(42)]
        public override int Number { set => Assigned = true; }
    }

    [Test]
    public async Task Retired_Getter_Does_Not_Lose_The_Nested_Dependency_During_Tracking()
    {
        var fixture = new Parent();
        var context = CreateContext<Parent>();
        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), "session"));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        try
        {
            await service.RegisterTestAsync(context);
            context.TestDetails.ClassInstance = fixture;
            await service.PrepareTestAsync(context);
            await service.InitializeTestObjectsAsync(context, default);
            await Assert.That(fixture.Nested!.Peek()!.InitializeCount).IsEqualTo(1);
            await Assert.That(fixture.Nested.Peek()!.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await service.CleanupTestAsync(context);
        }
        await Assert.That(fixture.Nested!.Peek()!.DisposeCount).IsEqualTo(1);
    }

    public sealed class Parent
    {
        [ClassDataSource<ObsoleteGetterInjectionTests.DerivedFixture>]
        public ObsoleteGetterInjectionTests.DerivedFixture? Nested { get; set; }
    }

    [Test]
    public async Task Obsolete_Override_Keeps_The_Inherited_Setter_Without_Reading_The_Getter()
    {
        var fixture = new RemovedGetter();
        var context = CreateContext<RemovedGetter>();
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session"));
        var service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        try
        {
            await service.RegisterTestAsync(context);
            context.TestDetails.ClassInstance = fixture;
            await service.PrepareTestAsync(context);
            await service.InitializeTestObjectsAsync(context, default);
            await Assert.That(fixture.Assigned).IsNotNull();
            await AssertMetadataGetter(fixture);
            var discoverer = new Core.Discovery.ObjectGraphDiscoverer();
            discoverer.DiscoverStaticPropertyTrackableObjects(fixture, default);
            var restored = new RestoredOverride { Child = new() };
            await Assert.That(discoverer.DiscoverStaticPropertyTrackableObjects(restored, default)[1].Count).IsEqualTo(1);
        }
        finally
        {
            await service.CleanupTestAsync(context);
        }
    }

    [Test]
    public async Task Property_Metadata_Reads_The_Recorded_Nested_Assignment()
    {
        var fixture = new RemovedGetter();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await AssertMetadataGetter(fixture);
    }

    private static async Task AssertMetadataGetter(RemovedGetter fixture)
    {
        var child = (RecordedDependency)fixture.Assigned!;
        await Assert.That(ReferenceEquals(child.Property.Getter(fixture), child)).IsTrue();
    }

    private sealed class RecordedDependency(PropertyMetadata property) : ExternalObjectOwnershipTests.Initializer
    {
        public PropertyMetadata Property => property;
    }

    public class VirtualSource
    {
        [VirtualGetterSource]
        public virtual ExternalObjectOwnershipTests.Initializer? Child { get; set; }
    }

    public sealed class VirtualGetterSourceAttribute : UntypedDataSourceGeneratorAttribute
    {
        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            var property = (PropertyMetadata)metadata.MembersToGenerate.Single();
            var parent = metadata.TestInformation?.Class.Type == typeof(RemovedGetter) ? new RemovedGetter() : new VirtualSource();
            yield return () => [property.Getter(parent) ?? new RecordedDependency(property)];
        }
    }

    public class RemovedGetter : VirtualSource
    {
        public ExternalObjectOwnershipTests.Initializer? Assigned;
        public override ExternalObjectOwnershipTests.Initializer? Child
        {
            [Obsolete("removed", true)] get => throw new InvalidOperationException("Obsolete getter was invoked");
            set => Assigned = value;
        }
    }

    public sealed class RestoredOverride : RemovedGetter
    {
        public override ExternalObjectOwnershipTests.Initializer? Child { get; set; }
    }

    [Test]
    public async Task Obsolete_Setter_Excludes_An_Override_But_Not_An_Independent_Base_Slot()
    {
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        var hidden = new HiddenObsoleteSetter();
        await injector.InjectPropertiesAsync(new RemovedSetter(), new(), null, new());
        await injector.InjectPropertiesAsync(hidden, new(), null, new());
        await Assert.That(((VirtualSource)hidden).Child).IsNotNull();
    }

    public sealed class RemovedSetter : VirtualSource
    {
        public override ExternalObjectOwnershipTests.Initializer? Child
        {
            get => null;
            [Obsolete("removed", true)] set => throw new InvalidOperationException("Obsolete setter was invoked");
        }
    }

    public sealed class HiddenObsoleteSetter : VirtualSource
    {
        public new ExternalObjectOwnershipTests.Initializer? Child { get; [Obsolete("removed", true)] set; }
    }

    [Test]
    public async Task Setter_Override_Resolves_The_Data_Source_On_Its_Declaring_Type()
    {
        var context = CreateContext<MethodOverride>();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.ResolveAndCachePropertiesAsync(typeof(MethodOverride), context.StateBag.Items,
            context.Metadata.TestDetails.MethodMetadata, context.InternalEvents, context);

        await Assert.That(context.TestDetails.TestClassInjectedPropertyArguments.Values.Single()).IsTypeOf<Dependency>();
    }

    public class MethodBase
    {
        public virtual Dependency? Value { get; set; }
    }

    public sealed class MethodOverride : MethodBase
    {
        [MethodDataSource(nameof(Rows))]
        public override Dependency? Value { set => base.Value = value; }
        public static Dependency Rows() => new();
    }

    [Test]
    public async Task Custom_Provider_Receives_The_Declared_Nullable_Property_Type()
    {
        var fixture = new NullableServiceFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Number).IsEqualTo(42);
    }

    public sealed class NullableServiceFixture
    {
        [NullableService]
        public int? Number { get; set; }
    }

    public sealed class NullableServiceAttribute : DependencyInjectionDataSourceAttribute<Dictionary<Type, int>>
    {
        public override Dictionary<Type, int> CreateScope(DataGeneratorMetadata metadata) => new() { [typeof(int)] = 42 };
        public override object Create(Dictionary<Type, int> scope, Type type)
        {
            if (type != typeof(int?)) throw new InvalidOperationException($"Unexpected service type {type}");
            return scope[Nullable.GetUnderlyingType(type) ?? type];
        }
    }

    [Test]
    public async Task Class_Source_Constructs_The_Underlying_Nullable_Value()
    {
        var fixture = new NullableChildFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Child?.Number).IsEqualTo(42);
        await Assert.That(fixture.Explicit?.Number).IsEqualTo(42);
        await Assert.That(fixture.ExplicitValue?.Number).IsEqualTo(42);
        await Assert.That(fixture.GenericValue?.Number).IsEqualTo(42);
        await Assert.That(fixture.GenericNullable?.Number).IsEqualTo(42);
    }

    [Test]
    [Arguments(DataGeneratorType.ClassParameters)]
    [Arguments(DataGeneratorType.TestParameters)]
    public async Task Generic_Nullable_Class_Source_Preserves_Null_For_Parameters(DataGeneratorType target)
    {
        var method = CreateContext<NullableChildFixture>().Metadata.TestDetails.MethodMetadata;
        var metadata = DataGeneratorMetadataCreator.CreateForReflectionDiscovery(method, target);
        var source = new ClassDataSourceAttribute<ChildValue?>();
        await using var rows = source.GetTypedDataRowsAsync(metadata).GetAsyncEnumerator();

        await Assert.That(await rows.MoveNextAsync()).IsTrue();
        await Assert.That(await rows.Current()).IsNull();
    }

    public sealed class NullableChildFixture
    {
        [ClassDataSource]
        public ChildValue? Child { get; set; }

        [ClassDataSource(typeof(ChildValue?))]
        public ChildValue? Explicit { get; set; }

        [ClassDataSource(typeof(ChildValue))]
        public ChildValue? ExplicitValue { get; set; }

        [ClassDataSource<ChildValue>]
        public ChildValue? GenericValue { get; set; }

        [ClassDataSource<ChildValue?>]
        public ChildValue? GenericNullable { get; set; }
    }

    public readonly struct ChildValue
    {
        public ChildValue() => Number = 42;
        public int Number { get; }
    }

    [Test]
    public async Task Nullable_Tuple_Method_Sources_Preserve_The_Whole_Row()
    {
        var fixture = new MethodTupleFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Single).IsEqualTo(MethodTupleFixture.SingleRow());
        await Assert.That(fixture.Long).IsEqualTo(MethodTupleFixture.LongRow());
    }

    public sealed class MethodTupleFixture
    {
        [MethodDataSource(typeof(MethodTupleFixture), nameof(SingleRow))]
        public ValueTuple<int>? Single { get; set; }
        public static ValueTuple<int> SingleRow() => ValueTuple.Create(42);

        [MethodDataSource(typeof(MethodTupleFixture), nameof(LongRow))]
        public (int, int, int, int, int, int, int, int)? Long { get; set; }
        public static (int, int, int, int, int, int, int, int) LongRow() => (1, 2, 3, 4, 5, 6, 7, 8);
    }

    [Test]
    public async Task Nullable_Tuple_Keeps_Both_Arguments()
    {
        var fixture = new TupleFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Pair).IsEqualTo((1, 2));
    }

    public sealed class TupleFixture
    {
        [PairSource]
        public (int, int)? Pair { get; set; }
    }

    public sealed class PairSourceAttribute : UntypedDataSourceGeneratorAttribute
    {
        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => [1, 2];
        }
    }

    [Test]
    public async Task Inherited_Source_Sets_The_Overriding_Init_Property()
    {
        var fixture = new InitOverride();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo(42);
    }

    [Test]
    public async Task Inherited_Source_Skips_A_Retired_Init_Override()
    {
        var fixture = new RetiredInitOverride();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo(0);
    }

    [Test]
    public async Task Implicit_Interface_Implementation_Keeps_The_Nonvirtual_Init_Backing_Field()
    {
        var fixture = new InitImplementation();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Value).IsEqualTo(42);
    }

    [Test]
    public async Task Hidden_Retired_Init_Uses_The_Annotated_Base_Field()
    {
        var hidden = new InitHider();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(hidden, new(), null, new());
        await Assert.That(((InitImplementation)hidden).Value).IsEqualTo(42);
        await Assert.That(hidden.Value).IsEqualTo(0);
    }

    public interface IInitValue
    {
        int Value { get; init; }
    }

    public class InitImplementation : IInitValue
    {
        [Arguments(42)]
        public int Value
        {
            get;
            [Obsolete("Retired", true)]
            init
            {
                field = value;
                throw new InvalidOperationException("Retired init called");
            }
        }
    }

    public sealed class InitHider : InitImplementation
    {
        public new int Value { get; set; }
    }

    public class InitBase
    {
        [Arguments(42)]
        public virtual int Value { get; init; }
    }

    public sealed class InitOverride : InitBase
    {
        public override int Value { get; init; }
    }

    public sealed class RetiredInitOverride : InitBase
    {
        public sealed override int Value
        {
            get => base.Value;
            [Obsolete("Retired", true)] init => throw new InvalidOperationException("Retired init called");
        }
    }

    [Test]
    public async Task Closed_Generic_Injection_Sets_The_Annotated_Base_Through_Its_Protected_Setter()
    {
        var fixture = new ForwardingHider<int>();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(((ProtectedBase<int>)fixture).Child).IsNotNull();
        await Assert.That(fixture.Initial).IsNotNull();
        await Assert.That(fixture.ObsoleteInit).IsNotNull();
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

    [Test]
    public async Task Hidden_Write_Only_And_Obsolete_Properties_Do_Not_Construct_Data_Sources()
    {
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        var fixture = new HiddenSourceDerived();
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Number).IsEqualTo(0);
    }

    [Test]
    public async Task Obsolete_Getter_Does_Not_Construct_A_Source_On_The_Declaring_Type()
    {
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        var fixture = new RemovedWithSibling();
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Number).IsEqualTo(42);
        await injector.InjectPropertiesAsync(new RemovedOnly(), new(), null, new());
    }

    public sealed class RemovedWithSibling
    {
        [Arguments(42)]
        public int Number { get; set; }
        [HiddenSource]
        public int Removed { [Obsolete("removed", true)] get; set; }
    }

    public sealed class RemovedOnly
    {
        [HiddenSource]
        public int Removed { [Obsolete("removed", true)] get; set; }
    }

    public class HiddenSourceBase
    {
        [HiddenSource]
        public int Number { set => throw new InvalidOperationException("Hidden property was assigned"); }
        [HiddenSource]
        public int Removed { [Obsolete("removed", true)] get; set; }
        [Unrelated]
        public int Ordinary { get; set; }
    }

    public sealed class HiddenSourceDerived : HiddenSourceBase
    {
        public new int Number { get; set; }
        public new int Removed { get; set; }
        public new int Ordinary { get; set; }
    }

    public sealed class UnrelatedAttribute : Attribute
    {
        public UnrelatedAttribute() => throw new InvalidOperationException("Unrelated attribute was constructed");
    }

    public sealed class HiddenSourceAttribute : UntypedDataSourceGeneratorAttribute
    {
        public HiddenSourceAttribute() => throw new InvalidOperationException("Hidden property source was constructed");
        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata) => [];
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
        public object? Child { get; set; }
        protected virtual Dependency? Forwarded { get; set; }
    }

    public class ProtectedBase<T> : ProtectedRoot<T>
    {
        [ClassDataSource<Dependency>]
        protected override Dependency? Forwarded { set => base.Forwarded = value; }

        [ClassDataSource<Dependency>]
        public new Dependency? Child { get; protected set; }

        [Arguments(42)]
        public int? Number { get; protected set; }

        [ClassDataSource<Dependency>]
        public Dependency? Initial { protected get; init; }

        [ClassDataSource<Dependency>]
        public Dependency? ObsoleteInit { get; [Obsolete("obsolete init", true)] init; }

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
    public async Task Concurrent_Assignments_Keep_The_Final_Stored_Value()
    {
        var fixture = new object();
        object? stored = null;
        var slot = new Core.PropertyInjection.PropertyAssignment((_, value) =>
        {
            stored = value;
            Thread.Yield();
            if (!ReferenceEquals(stored, value)) throw new InvalidOperationException("Setters overlapped");
        });

        Parallel.For(0, 1000, i => slot.Set(fixture, i));
        await Assert.That(ReferenceEquals(slot.Get(fixture), stored)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Assignment_Leaves_The_Dependency_Alive_For_Another_Owner(bool external)
    {
        var owner = new DataRowScopeCollection();
        var fixture = new ThrowingOverride
        {
            OnAssign = child =>
            {
                if (external) owner.RegisterObject(owner.Register(child), child);
                else owner.Register(Core.Tracking.ObjectTracker.RetainForRowCleanup(child));
            }
        };
        var events = new TestContextEvents();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        try
        {
            await Assert.That(() => injector.InjectPropertiesAsync(fixture, new(), null, events)).Throws<InvalidOperationException>();
            await Assert.That(Core.Tracking.ObjectTracker.IsShared(fixture.Peek()!)).IsEqualTo(!external);
            if (events.DataRowScopes is { } scopes) await scopes.CompleteAsync();
            await Assert.That(fixture.Peek()!.DisposeCount).IsEqualTo(0);
        }
        finally
        {
            await owner.CompleteAsync();
        }
        await Assert.That(fixture.Peek()!.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_Retired_Getter_Assignment_Releases_The_Argument_Dependency(bool scopedParent)
    {
        var fixture = new ThrowingOverride { ExposeAlias = scopedParent };
        var context = CreateContext<PropertyInjectorTests>();
        context.TestDetails.TestMethodArguments = [fixture];
        if (scopedParent)
        {
            var scopes = context.InternalEvents.GetOrCreateDataRowScopes();
            scopes.RegisterObject(scopes.Register(fixture), fixture);
        }
        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), "session"));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        var previous = TestContext.Current;
        try
        {
            var failure = await Assert.That(() => new TestArgumentRegistrationService(service).RegisterTestArgumentsAsync(context).AsTask()).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failed");
            await Assert.That(fixture.Peek()!.DisposeCount).IsEqualTo(0);
            await Assert.That(fixture.Peek()!.InitializeCount).IsEqualTo(0);
        }
        finally
        {
            TestContext.Current = previous;
            await service.CleanupTestAsync(context);
            if (context.InternalEvents.DataRowScopes is { } scopes) await scopes.CompleteAsync();
        }
        await Assert.That(fixture.Peek()!.DisposeCount).IsEqualTo(1);
    }

    public sealed class ThrowingOverride : ObsoleteGetterInjectionTests.BaseFixture, IDisposable
    {
        public bool ExposeAlias;
        public Action<ObsoleteGetterInjectionTests.Dependency>? OnAssign;
        public IAsyncInitializer? Alias => ExposeAlias ? Stored : null;
        public override ObsoleteGetterInjectionTests.Dependency? Child
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException("Retired getter was invoked");
            set
            {
                Stored = value;
                OnAssign?.Invoke(value!);
                throw new InvalidOperationException("Setter failed");
            }
        }

        public void Dispose() { }
    }

    [Test]
    public async Task Nested_Injection_Uses_The_Receiver_Unless_The_Provider_Type_Is_Explicit()
    {
        var context = CreateContext<EnclosingFixture>();
        context.TestDetails.ClassInstance = new EnclosingFixture();
        var nested = new NestedFixture();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        var previous = TestContext.Current;
        try
        {
            TestContext.Current = context;
            await injector.InjectPropertiesIntoArgumentsAsync([nested], context.StateBag.Items, context.TestDetails.MethodMetadata, context.InternalEvents);
            await Assert.That((nested.Implicit, nested.Explicit)).IsEqualTo((42, 17));
        }
        finally
        {
            TestContext.Current = previous;
        }
    }

    public sealed class EnclosingFixture
    {
        public static int Rows() => 17;
    }

    public sealed class NestedFixture
    {
        public static int Rows() => 42;
        [MethodDataSource(nameof(Rows))]
        public int Implicit { get; set; }
        [MethodDataSource(typeof(EnclosingFixture), nameof(EnclosingFixture.Rows))]
        public int Explicit { get; set; }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Racing_Rows_Keep_The_First_Published_Value_And_Release_The_Unused_Result(bool alsoTestClass)
    {
        var fixture = new ObsoleteGetterInjectionTests.DerivedFixture();
        var delayed = alsoTestClass ? CreateContext<ObsoleteGetterInjectionTests.DerivedFixture>() : CreateContext<PropertyInjectorTests>();
        var winner = alsoTestClass ? CreateContext<ObsoleteGetterInjectionTests.DerivedFixture>() : CreateContext<PropertyInjectorTests>();
        var gate = new DelayedInitialization();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => gate), "session");
        async Task Resolve(TestContext context)
        {
            TestContext.Current = context;
            context.TestDetails.TestMethodArguments = [fixture];
            await injector.InjectPropertiesIntoArgumentsAsync(context.TestDetails.TestMethodArguments, context.StateBag.Items,
                context.TestDetails.MethodMetadata, context.InternalEvents);
        }

        var pending = Resolve(delayed);
        var unused = await gate.First.Task.WaitAsync(TimeSpan.FromMinutes(2));
        await Resolve(winner);
        var published = fixture.Peek()!;
        gate.Resume.SetResult();
        await pending;

        // Both argument injections finish before either row starts tracking the shared fixture.
        var tracker = new Core.Tracking.ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackObjects(delayed);
        tracker.TrackObjects(winner);
        await tracker.UntrackObjects(delayed);
        if (delayed.InternalEvents.DataRowScopes is { } cleanup) await cleanup.CompleteAsync();
        var afterDelayed = (unused.DisposeCount, published.DisposeCount);
        await tracker.UntrackObjects(winner);
        if (winner.InternalEvents.DataRowScopes is { } scopes) await scopes.CompleteAsync();

        await Assert.That(afterDelayed).IsEqualTo((1, 0));
        await Assert.That((unused.DisposeCount, published.DisposeCount)).IsEqualTo((1, 1));
        await Assert.That(ReferenceEquals(fixture.Peek(), published)).IsTrue();
        await Assert.That(delayed.TestDetails.TestClassInjectedPropertyArguments).IsEmpty();
        await Assert.That(winner.TestDetails.TestClassInjectedPropertyArguments).IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Same_Type_Argument_Is_Independent_Of_Test_Class_Resolution_And_Retry(bool preResolved)
    {
        var argument = new ObsoleteGetterInjectionTests.DerivedFixture();
        var instance = new ObsoleteGetterInjectionTests.DerivedFixture();
        var retry = new ObsoleteGetterInjectionTests.DerivedFixture();
        var context = CreateContext<ObsoleteGetterInjectionTests.DerivedFixture>();
        context.TestDetails.TestMethodArguments = [argument];
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session"));
        var service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        var previous = TestContext.Current;
        try
        {
            if (preResolved)
            {
                context.TestDetails.ClassInstance = instance;
                await injector.Value.ResolveAndCachePropertiesAsync(instance.GetType(), context.StateBag.Items, context.TestDetails.MethodMetadata, context.InternalEvents, context);
            }

            await new TestArgumentRegistrationService(service).RegisterTestArgumentsAsync(context);
            var cached = context.TestDetails.TestClassInjectedPropertyArguments.Values.Single();
            context.TestDetails.ClassInstance = instance;
            await service.PrepareTestAsync(context);
            context.TestDetails.ClassInstance = retry;
            await service.PrepareTestAsync(context);

            await Assert.That(ReferenceEquals(argument.Peek(), cached)).IsFalse();
            await Assert.That(ReferenceEquals(instance.Peek(), cached)).IsTrue();
            await Assert.That(ReferenceEquals(retry.Peek(), cached)).IsTrue();
        }
        finally
        {
            TestContext.Current = previous;
            await service.CleanupTestAsync(context);
        }
        await Assert.That((argument.Peek()!.DisposeCount, instance.Peek()!.DisposeCount)).IsEqualTo((1, 1));
    }

    private sealed class DelayedInitialization : IInitializationCallback
    {
        internal readonly TaskCompletionSource<ObsoleteGetterInjectionTests.Dependency> First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<T> EnsureInitializedAsync<T>(T obj, ConcurrentDictionary<string, object?>? objectBag = null,
            MethodMetadata? methodMetadata = null, TestContextEvents? events = null, CancellationToken cancellationToken = default) where T : notnull
        {
            if (obj is ObsoleteGetterInjectionTests.Dependency dependency && First.TrySetResult(dependency))
                await Resume.Task.WaitAsync(TimeSpan.FromMinutes(2), cancellationToken);
            return obj;
        }
    }

    [Test]
    public async Task A_Retired_Getter_Does_Not_Suppress_Value_Type_Assignment_On_A_Later_Row()
    {
        var fixture = new RetiredScalarGetter();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await injector.InjectPropertiesAsync(fixture, new(), null, new());
        await Assert.That(fixture.Assignments).IsEqualTo(2);
    }

    public sealed class RetiredScalarGetter : HasProvider
    {
        public int Assignments;
        public override int Value
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException("Retired getter was invoked");
            set => Assignments++;
        }
    }

    [Test]
    public async Task Rows_Resolving_The_Same_Instance_Do_Not_Take_An_Extra_Cleanup_Reference()
    {
        var fixture = new object();
        var calls = 0;
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => calls++);
        var value = new GraphDependency();
        var delayed = new TestContextEvents();
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, value, new());
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, value, delayed, skipIfSetByAnotherRow: true);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(delayed.DataRowScopes).IsNull();
    }

    [Test]
    public async Task Replaying_A_Setter_Does_Not_Take_Ownership_From_Another_Row()
    {
        var fixture = new object();
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => { });
        var first = new GraphDependency();
        var second = new GraphDependency();
        var row = new TestContextEvents();
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, first, new());
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, second, row);
        if (row.DataRowScopes is { } scopes) await scopes.CompleteAsync();
        await Assert.That(first.DisposeCount).IsEqualTo(0);
        await Assert.That(ReferenceEquals(slot.Get(fixture), second)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Earlier_Service_Argument_Outlives_The_Tracked_Failed_Assignment(bool displaced)
    {
        var fixture = new object();
        var child = new GraphChild { Injected = new(), Service = new() };
        var context = CreateContext<PropertyInjectorTests>();
        context.TestDetails.TestMethodArguments = [child.Service, child];
        var scopes = context.InternalEvents.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(child.Service), child.Service);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) =>
        {
            if (!displaced) throw new InvalidOperationException();
        });
        if (displaced)
        {
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, child, context.InternalEvents);
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, null, context.InternalEvents);
        }
        else
        {
            await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, child, context.InternalEvents)).Throws<InvalidOperationException>();
        }

        var tracker = new Core.Tracking.ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackObjects(context);
        await tracker.UntrackObjects(context);
        var serviceReleases = child.Service.DisposeCount;
        await scopes.CompleteAsync();
        await child.AssertDisposedAsync();
        await Assert.That(serviceReleases).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Releasing_A_Service_Alias_First_Respects_The_Failed_Assignments_Owner(bool scopedParent)
    {
        var child = new GraphChild { Injected = new(), Service = new() };
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(child.Service), child.Service);
        if (scopedParent)
        {
            scopes.RegisterObject(scopes.Register(child.Injected), child.Injected);
            scopes.RegisterObject(scopes.Register(child), child);
        }
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), child, events)).Throws<InvalidOperationException>();
        await scopes.ReleaseAsync(child.Service);
        var afterAlias = (child.DisposeCount, child.Service.DisposeCount);
        if (scopedParent) await scopes.ReleaseAsync(child);
        await scopes.CompleteAsync();
        await Assert.That(afterAlias).IsEqualTo((0, 0));
        await child.AssertDisposedAsync();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Releasing_A_Service_Alias_Keeps_Other_Scope_Roots_Alive(bool displaced, bool releaseSibling)
    {
        var fixture = new object();
        var child = new GraphChild { Injected = new(), Service = new() };
        var sibling = new GraphDependency();
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(child.Service), child.Service);
        var shared = scopes.Register(new SharedGraphScope(child, sibling));
        scopes.RegisterObject(shared, child);
        scopes.RegisterObject(shared, sibling);

        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) =>
        {
            if (!displaced) throw new InvalidOperationException();
        });
        if (displaced)
        {
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, child, events);
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, null, events);
        }
        else
        {
            await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, child, events)).Throws<InvalidOperationException>();
        }

        await scopes.ReleaseAsync(child.Service);
        var afterAlias = (sibling.DisposeCount, child.DisposeCount, child.Service.DisposeCount);
        if (releaseSibling) await scopes.ReleaseAsync(sibling);
        var beforeCompletion = sibling.DisposeCount;
        await scopes.CompleteAsync();
        await Assert.That(afterAlias).IsEqualTo((0, 0, 0));
        await Assert.That(beforeCompletion).IsEqualTo(releaseSibling ? 1 : 0);
        await child.AssertDisposedAsync();
        await Assert.That(sibling.DisposeCount).IsEqualTo(1);
    }

    private sealed class SharedGraphScope(GraphChild child, GraphDependency sibling) : IDisposable
    {
        public void Dispose()
        {
            child.Dispose();
            sibling.Dispose();
        }
    }

    [Test]
    [Arguments(false, false, false)]
    [Arguments(false, false, true)]
    [Arguments(false, true, false)]
    [Arguments(true, false, false)]
    [Arguments(true, false, true)]
    [Arguments(true, true, false)]
    public async Task Failed_Assignments_Preserve_Both_Dependencies_Of_A_Shared_Scope(bool reverse, bool cloneBetweenAssignments, bool originalFirst)
    {
        // A uses D and B uses C. The scope owning A and C must close after B but before D.
        var d = new GraphDependency();
        var c = new GraphDependency();
        var a = new GraphChild { Injected = d, Service = d };
        var b = new GraphChild { Injected = c, Service = c };
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        var disposedBeforeUnrelatedScope = -1;
        scopes.Register(new CleanupNode { OnDispose = () => disposedBeforeUnrelatedScope = a.DisposeCount + b.DisposeCount });
        scopes.RegisterObject(scopes.Register(d), d);
        var shared = scopes.Register(new SharedGraphScope(a, c));
        scopes.RegisterObject(shared, a);
        scopes.RegisterObject(shared, c);
        scopes.RegisterObject(scopes.Register(b), b);

        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), reverse ? a : b, events)).Throws<InvalidOperationException>();
        if (cloneBetweenAssignments) events.DataRowScopes = scopes.Clone();
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), reverse ? b : a, events)).Throws<InvalidOperationException>();

        // Only a snapshot taken after both registrations can complete in either order.
        var clone = cloneBetweenAssignments ? events.DataRowScopes! : scopes.Clone();
        await clone.ReleaseAsync(c);
        await (originalFirst ? scopes : clone).CompleteAsync();
        await (originalFirst ? clone : scopes).CompleteAsync();
        await Assert.That(disposedBeforeUnrelatedScope).IsEqualTo(0);
        await a.AssertDisposedAsync();
        await b.AssertDisposedAsync();
    }

    [Test]
    public async Task Releasing_A_Shallow_Alias_First_Disposes_The_Parent_Of_The_Deeper_Dependency()
    {
        var parent = new GraphChild { Injected = new(), Service = new() };
        var graph = new AliasedDependencyGraph { Alias = parent.Injected, Parent = parent };
        var events = new TestContextEvents();
        var argument = Core.Tracking.ObjectTracker.RetainForRowCleanup(graph.Alias);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), graph, events)).Throws<InvalidOperationException>();
        var scopes = events.DataRowScopes!;
        var ownerCount = scopes.GetOwners().Length;
        await scopes.ReleaseAsync(graph.Alias);
        await argument.DisposeAsync();
        await scopes.CompleteAsync();
        await Assert.That(ownerCount).IsEqualTo(4);
        await Assert.That(graph.Cycle.DisposeCount).IsEqualTo(1);
        await parent.AssertDisposedAsync();
    }

    public sealed class AliasedDependencyGraph
    {
        [ClassDataSource<GraphDependency>]
        public GraphDependency Alias { get; set; } = null!;

        [ClassDataSource<GraphChild>]
        public GraphChild Parent { get; set; } = null!;

        [ClassDataSource<CyclicDependency>]
        public CyclicDependency Cycle { get; set; } = new();
    }

    public sealed class CyclicDependency : IAsyncInitializer, IDisposable
    {
        public IAsyncInitializer Next => this;
        public int DisposeCount;
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose() => DisposeCount++;
    }

    [Test]
    [Arguments(-1)]
    [Arguments(48)]
    [Arguments(49)]
    [Arguments(50)]
    public async Task Property_Cleanup_Uses_The_Shortest_Path_To_An_Alias(int shortcut)
    {
        // The root is at depth 1. The long path first reaches the shared node
        // just before, at or beyond the last depth whose getters can be read.
        var nodes = Enumerable.Range(0, 54).Select(_ => new CleanupNode()).ToArray();
        for (var i = 1; i < nodes.Length; i++) nodes[i - 1].Next = nodes[i];
        if (shortcut >= 0) nodes[0].Shortcut = nodes[shortcut];
        var events = new TestContextEvents();
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), nodes[0], events)).Throws<InvalidOperationException>();
        await events.DataRowScopes!.CompleteAsync();

        var reads = shortcut < 0 ? 50 : nodes.Length;
        var owners = shortcut < 0 ? 51 : nodes.Length;
        await Assert.That(events.DataRowScopes.GetOwners().Length).IsEqualTo(owners);
        for (var i = 0; i < nodes.Length; i++)
            await Assert.That((nodes[i].Reads, nodes[i].DisposeCount)).IsEqualTo((i < reads ? 1 : 0, i < owners ? 1 : 0));
    }

    public sealed class CleanupNode : IAsyncInitializer, IDisposable
    {
        public CleanupNode? Next;
        public Action? OnDispose;
        public int Reads;
        public int DisposeCount;
        public IAsyncInitializer? Child { get { Reads++; return Next; } }
        public IAsyncInitializer? Shortcut { get; set; }
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose()
        {
            DisposeCount++;
            OnDispose?.Invoke();
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Property_Cleanup_Keeps_A_Service_Alive_For_The_Whole_Cycle(bool serviceFirst, bool releaseAlias)
    {
        var service = new CleanupNode();
        var observed = new List<int>();
        var root = new CleanupNode { OnDispose = () => observed.Add(service.DisposeCount) };
        var peer = new CleanupNode { Next = root, OnDispose = () => observed.Add(service.DisposeCount) };
        root.Next = serviceFirst ? service : peer;
        root.Shortcut = serviceFirst ? peer : service;
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(service), service);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), root, events)).Throws<InvalidOperationException>();
        if (releaseAlias) await scopes.ReleaseAsync(service);
        await scopes.CompleteAsync();

        await Assert.That((root.DisposeCount, peer.DisposeCount, service.DisposeCount)).IsEqualTo((1, 1, 1));
        await Assert.That((observed[0], observed[1])).IsEqualTo((0, 0));
        await Assert.That((root.Reads, peer.Reads)).IsEqualTo((1, 1));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Property_Cleanup_Releases_Mutual_Parents_Before_Their_Shared_Service(bool reverse)
    {
        var bridge = new ServiceBridge();
        var order = new List<CyclicParent>();
        var left = new CyclicParent { Bridge = bridge, OnDispose = order.Add };
        var right = new CyclicParent { Bridge = bridge, OnDispose = order.Add };
        left.Peer = right;
        right.Peer = left;
        var root = reverse ? right : left;
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(bridge.Value), bridge.Value);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), root, events)).Throws<InvalidOperationException>();
        await scopes.ReleaseAsync(bridge.Value);
        await scopes.CompleteAsync();

        await Assert.That(order.Count).IsEqualTo(2);
        await Assert.That(ReferenceEquals(order[0], root)).IsTrue();
        await Assert.That(ReferenceEquals(order[1], root.Peer)).IsTrue();
        await Assert.That((left.ServiceWasAlive, right.ServiceWasAlive, bridge.Value.DisposeCount)).IsEqualTo((true, true, 1));
        await Assert.That((left.SelfReads, right.SelfReads, bridge.Reads)).IsEqualTo((1, 1, 1));
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Cyclic_Parents_Release_Before_Their_Shared_Scoped_Dependency(bool releaseAlias, bool releaseLeftFirst)
    {
        var bridge = new ServiceBridge();
        var graph = new SharedServiceGraph { Alias = bridge.Value, Left = new() { Bridge = bridge }, Right = new() { Bridge = bridge } };
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(graph.Alias), graph.Alias);
        scopes.RegisterObject(scopes.Register(graph.Unrelated), graph.Unrelated);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException("Setter failed"));
        var error = await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, new object(), graph, events)).Throws<InvalidOperationException>();
        await Assert.That(error!.Message).IsEqualTo("Setter failed");

        if (releaseLeftFirst) await scopes.ReleaseAsync(graph.Left);
        var rightReleases = graph.Right.DisposeCount;
        if (releaseAlias) await scopes.ReleaseAsync(graph.Alias);
        var unrelatedReleases = graph.Unrelated.DisposeCount;
        await scopes.CompleteAsync();
        foreach (var parent in new[] { graph.Left, graph.Right })
        {
            await Assert.That((parent.DisposeCount, parent.ServiceWasAlive)).IsEqualTo((1, true));
            await Assert.That(parent.SelfReads).IsEqualTo(1);
        }
        await Assert.That(bridge.Reads).IsEqualTo(1);
        await Assert.That((graph.Alias.DisposeCount, rightReleases, unrelatedReleases, graph.Unrelated.DisposeCount)).IsEqualTo((1, 0, 0, 1));
    }

    public sealed class SharedServiceGraph
    {
        [ClassDataSource<GraphDependency>] public GraphDependency Alias { get; set; } = null!;
        [ClassDataSource<CyclicParent>] public CyclicParent Left { get; set; } = null!;
        [ClassDataSource<CyclicParent>] public CyclicParent Right { get; set; } = null!;
        [ClassDataSource<GraphDependency>] public GraphDependency Unrelated { get; set; } = new();
    }

    public sealed class ServiceBridge
    {
        public GraphDependency Value = new();
        public int Reads;

        [ClassDataSource<GraphDependency>]
        public GraphDependency Service
        {
            get { Reads++; return Value; }
            set => Value = value;
        }
    }

    public sealed class CyclicParent : IAsyncInitializer, IDisposable
    {
        [ClassDataSource<ServiceBridge>] public ServiceBridge Bridge { get; set; } = null!;
        public IAsyncInitializer Self { get { SelfReads++; return this; } }
        public CyclicParent? Peer { get; set; }
        public Action<CyclicParent>? OnDispose;
        public int SelfReads;
        public int DisposeCount;
        public bool ServiceWasAlive;
        public Task InitializeAsync() => Task.CompletedTask;
        public void Dispose()
        {
            DisposeCount++;
            ServiceWasAlive = Bridge.Value.DisposeCount == 0;
            OnDispose?.Invoke(this);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Non_Disposable_Root_Releases_Its_Scope_Before_An_Aliased_Service(bool displaced)
    {
        var fixture = new object();
        var root = new ServiceBridge();
        var scope = new CyclicParent { Bridge = root };
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(root.Value), root.Value);
        scopes.RegisterObject(scopes.Register(scope), root);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) =>
        {
            if (!displaced) throw new InvalidOperationException();
        });
        if (displaced)
        {
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, root, events);
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, null, events);
        }
        else
        {
            await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, fixture, root, events)).Throws<InvalidOperationException>();
        }

        await scopes.ReleaseAsync(root.Value);
        await scopes.CompleteAsync();
        await Assert.That(scopes.GetOwners().Length).IsEqualTo(2);
        await Assert.That((scope.DisposeCount, scope.ServiceWasAlive, root.Value.DisposeCount)).IsEqualTo((1, true, 1));
    }

    [Test]
    [Arguments(false, false, false, 2)]
    [Arguments(false, false, false, 3)]
    [Arguments(true, false, false, 2)]
    [Arguments(true, true, false, 2)]
    [Arguments(true, false, true, 1)]
    [Arguments(true, false, true, 2)]
    [Arguments(true, true, true, 2)]
    public async Task Deferring_A_Rejected_Root_Keeps_All_Roots_Dependencies_Alive(bool late, bool cloneFirst, bool inGraph, int rootCount)
    {
        var sibling = new GraphChild();
        var rejected = new GraphDependency();
        var unrelated = new GraphDependency();
        var receiverSawLiveValue = false;
        var receiver = new CleanupNode { OnDispose = () => receiverSawLiveValue = (inGraph ? sibling.DisposeCount : rejected.DisposeCount) == 0 };
        var context = CreateContext<PropertyInjectorTests>();
        var scopes = context.InternalEvents.GetOrCreateDataRowScopes();
        void InjectSibling()
        {
            sibling.Injected = new();
            sibling.Service = new();
            scopes.RegisterObject(scopes.Register(sibling.Service), sibling.Service);
            if (late)
            {
                var nonOwning = scopes.Register(new GraphDependency());
                nonOwning.OwnsCreatedObjects = false;
                scopes.RegisterObject(nonOwning, sibling.Injected);
            }
        }
        if (!late) InjectSibling();
        scopes.RegisterObject(scopes.Register(unrelated), unrelated);
        var shared = scopes.Register(rootCount == 1 ? sibling : new SharedGraphScope(sibling, rejected));
        scopes.RegisterObject(shared, sibling);
        if (rootCount > 1) scopes.RegisterObject(shared, rejected);
        if (rootCount > 2) scopes.RegisterObject(shared, new GraphFixture { Child = sibling });

        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, receiver, inGraph ? sibling : rejected, context.InternalEvents)).Throws<InvalidOperationException>();
        if (late) InjectSibling();
        context.TestDetails.TestMethodArguments = [sibling.Injected, sibling.Service, sibling, rejected, receiver, unrelated];
        var clone = scopes.Clone();
        context.InternalEvents.DataRowScopes = cloneFirst ? clone : scopes;
        var tracker = new Core.Tracking.ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackObjects(context);
        var reads = 0;
        sibling.OnRead = () =>
        {
            reads++;
            context.InternalEvents.DataRowScopes.ReleaseAsync(sibling.Service).GetAwaiter().GetResult();
            context.InternalEvents.DataRowScopes.CompleteAsync().GetAwaiter().GetResult();
        };
        await tracker.UntrackObjects(context);
        var beforeCompletion = (sibling.DisposeCount, sibling.Injected.DisposeCount, sibling.Service.DisposeCount, unrelated.DisposeCount);
        await context.InternalEvents.DataRowScopes.CompleteAsync();
        sibling.ThrowOnRead = true;
        await (cloneFirst ? scopes : clone).CompleteAsync();

        await Assert.That(beforeCompletion).IsEqualTo((0, 0, 0, 1));
        await Assert.That((reads, sibling.ReadFailures)).IsEqualTo((1, 0));
        await Assert.That((receiver.DisposeCount, receiverSawLiveValue, rejected.DisposeCount)).IsEqualTo((1, true, 1));
        await sibling.AssertDisposedAsync();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Rejected_Container_Descendant_Outlives_Its_Nested_Receiver(bool captured)
    {
        var child = new CleanupNode();
        var root = new CleanupNode { Next = child, OnDispose = child.Dispose };
        var host = new DescendantHost();
        host.Receiver.Source = child;
        var context = CreateContext<PropertyInjectorTests>();
        context.TestDetails.TestMethodArguments = [root, host];
        var scopes = context.InternalEvents.GetOrCreateDataRowScopes();
        var owner = scopes.Register(root);
        scopes.RegisterObject(owner, root);
        if (captured) scopes.CaptureOwnership();
        await Assert.That(owner.Owns(child)).IsEqualTo(captured);

        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), "session"));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        var previous = TestContext.Current;
        try
        {
            var failure = await Assert.That(() => new TestArgumentRegistrationService(service).RegisterTestArgumentsAsync(context).AsTask()).Throws<InvalidOperationException>();
            await Assert.That(failure?.GetBaseException().Message).IsEqualTo("Setter failed");
            await Assert.That(owner.Owns(child)).IsTrue();
        }
        finally
        {
            TestContext.Current = previous;
            await service.CleanupTestAsync(context);
            await scopes.CompleteAsync();
        }
        await Assert.That((root.DisposeCount, child.DisposeCount, host.Receiver.ChildWasAlive)).IsEqualTo((1, 1, true));
    }

    public sealed class DescendantHost
    {
        [ClassDataSource<DescendantReceiver>] public DescendantReceiver Receiver { get; set; } = new();
    }

    public class DescendantBase
    {
        public CleanupNode Source = null!;
        public CleanupNode Provide() => Source;
        [MethodDataSource(nameof(Provide))] public virtual CleanupNode? Child { get; set; }
    }

    public sealed class DescendantReceiver : DescendantBase, IDisposable
    {
        public bool ChildWasAlive;
        public override CleanupNode? Child
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException();
            set
            {
                base.Child = value;
                throw new InvalidOperationException("Setter failed");
            }
        }
        public void Dispose() => ChildWasAlive = base.Child?.DisposeCount == 0;
    }

    [Test]
    public async Task Displaced_Container_Descendant_Uses_Only_Owners_In_The_Cloned_Row()
    {
        var child = new CleanupNode();
        var root = new CleanupNode { Next = child, OnDispose = child.Dispose };
        var alive = false;
        var receiver = new CleanupNode { OnDispose = () => alive = child.DisposeCount == 0 };
        var parent = new CleanupNode { Next = receiver, OnDispose = receiver.Dispose };
        var unrelated = new CleanupNode();
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(root), root);
        scopes.RegisterObject(scopes.Register(parent), parent);
        scopes.RegisterObject(scopes.Register(unrelated), unrelated);
        scopes.CaptureOwnership();
        var foreign = new DataRowScopeCollection();
        var other = new CleanupNode { Next = child };
        foreign.RegisterObject(foreign.Register(other), other);
        foreign.CaptureOwnership();
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => { });
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, receiver, child, events);
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, receiver, null, events);

        var clone = scopes.Clone();
        var reads = other.Reads;
        await clone.ReleaseAsync(root);
        await clone.ReleaseAsync(unrelated);
        var early = (root.DisposeCount, parent.DisposeCount, unrelated.DisposeCount);
        await clone.CompleteAsync();
        await scopes.CompleteAsync();
        var untouched = (other.DisposeCount, other.Reads);
        await foreign.CompleteAsync();

        await Assert.That(early).IsEqualTo((0, 0, 1));
        await Assert.That(untouched).IsEqualTo((0, reads));
        await Assert.That((receiver.DisposeCount, child.DisposeCount, alive)).IsEqualTo((1, 1, true));
    }

    [Test]
    public async Task A_Late_Service_Of_A_Displaced_Root_Is_Read_Once_When_Its_Scope_Is_Also_Deferred()
    {
        var service = new CleanupNode();
        var serviceWasAlive = false;
        var root = new CleanupNode { OnDispose = () => serviceWasAlive = service.DisposeCount == 0 };
        var receiver = new CleanupNode();
        var events = new TestContextEvents();
        var scopes = events.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(root), root);
        var slot = new Core.PropertyInjection.PropertyAssignment((_, _) => { });
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, receiver, root, events);
        Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, receiver, null, events);

        scopes.RegisterObject(scopes.Register(service), service);
        root.Next = service;
        await scopes.ReleaseAsync(service);
        var early = service.DisposeCount;
        await scopes.CompleteAsync();

        await Assert.That((early, service.Reads, serviceWasAlive)).IsEqualTo((0, 1, true));
        await Assert.That((root.DisposeCount, service.DisposeCount)).IsEqualTo((1, 1));
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Rejected_Or_Displaced_Value_Outlives_Its_Receiver(bool scopedReceiver, bool displaced)
    {
        var host = new ReceiverHost();
        var child = new GraphChild { Injected = new(), Service = new() };
        var unrelated = new GraphDependency();
        var context = CreateContext<PropertyInjectorTests>();
        var scopes = context.InternalEvents.GetOrCreateDataRowScopes();
        scopes.RegisterObject(scopes.Register(unrelated), unrelated);
        scopes.RegisterObject(scopes.Register(child.Service), child.Service);
        if (scopedReceiver) scopes.RegisterObject(scopes.Register(host.Receiver), host.Receiver);
        // A nested receiver is untracked after the argument alias. An unreachable
        // scoped receiver instead relies on the ordering of row completion.
        context.TestDetails.TestMethodArguments = scopedReceiver ? [child.Injected, unrelated] : [child.Injected, unrelated, host];
        var slot = new Core.PropertyInjection.PropertyAssignment((instance, value) =>
        {
            ((CleanupReceiver)instance).Stored ??= (GraphChild?)value;
            if (!displaced) throw new InvalidOperationException();
        });
        if (displaced)
        {
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, host.Receiver, child, context.InternalEvents);
            Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, host.Receiver, null, context.InternalEvents);
        }
        else
        {
            await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(slot.Set, host.Receiver, child, context.InternalEvents)).Throws<InvalidOperationException>();
        }

        context.InternalEvents.DataRowScopes = scopes.Clone();
        var tracker = new Core.Tracking.ObjectTracker(new(), GlobalContext.Current.Disposer);
        tracker.TrackObjects(context);
        await tracker.UntrackObjects(context);
        var unrelatedReleases = unrelated.DisposeCount;
        await context.InternalEvents.DataRowScopes.CompleteAsync();
        await scopes.CompleteAsync();
        await Assert.That(unrelatedReleases).IsEqualTo(1);
        await Assert.That((host.Receiver.DisposeCount, host.Receiver.ChildWasAlive)).IsEqualTo((1, true));
        await child.AssertDisposedAsync();
    }

    [Test]
    public async Task A_Rejected_Value_Outlives_A_Receiver_Rejected_Later_In_The_Same_Row()
    {
        var receiver = new CleanupReceiver();
        var child = new GraphChild { Injected = new(), Service = new() };
        var events = new TestContextEvents();
        var inner = new Core.PropertyInjection.PropertyAssignment((instance, value) =>
        {
            ((CleanupReceiver)instance).Stored = (GraphChild?)value;
            throw new InvalidOperationException();
        });
        var outer = new Core.PropertyInjection.PropertyAssignment((_, _) => throw new InvalidOperationException());
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(inner.Set, receiver, child, events)).Throws<InvalidOperationException>();
        await Assert.That(() => Core.PropertyInjection.PropertyAssignment.Assign(outer.Set, new object(), receiver, events)).Throws<InvalidOperationException>();

        await events.DataRowScopes!.CompleteAsync();
        await Assert.That((receiver.DisposeCount, receiver.ChildWasAlive)).IsEqualTo((1, true));
        await Assert.That(child.DisposeCount).IsEqualTo(1);
    }

    public sealed class ReceiverHost
    {
        [ClassDataSource<CleanupReceiver>] public CleanupReceiver Receiver { get; set; } = new();
    }

    public sealed class CleanupReceiver : IDisposable
    {
        public GraphChild? Stored;
        public int DisposeCount;
        public bool ChildWasAlive;
        public void Dispose()
        {
            DisposeCount++;
            ChildWasAlive = Stored?.DisposeCount == 0;
        }
    }

    [Test]
    public async Task Aliased_Arguments_Release_Both_Assignments_And_Their_Dependencies()
    {
        var fixture = new RetiredGraphFixture();
        var context = CreateContext<PropertyInjectorTests>();
        context.TestDetails.TestMethodArguments = [fixture, fixture];
        ObjectLifecycleService? service = null;
        var injector = new Lazy<PropertyInjector>(() => new PropertyInjector(new Lazy<IInitializationCallback>(() => service!), "session"));
        service = new ObjectLifecycleService(injector, new ObjectGraphDiscoveryService(), new(new(), GlobalContext.Current.Disposer));
        var previous = TestContext.Current;
        try
        {
            await new TestArgumentRegistrationService(service).RegisterTestArgumentsAsync(context);
            await Assert.That(fixture.Assigned.Count).IsEqualTo(2);
            await Assert.That(fixture.Assigned[0].DisposeCount).IsEqualTo(0);
            await Assert.That(fixture.Assigned[1].DisposeCount).IsEqualTo(0);
        }
        finally
        {
            TestContext.Current = previous;
            await service.CleanupTestAsync(context);
            if (context.InternalEvents.DataRowScopes is { } scopes) await scopes.CompleteAsync();
        }
        foreach (var child in fixture.Assigned) await child.AssertDisposedAsync();
    }

    public class GraphFixture
    {
        [ClassDataSource<GraphChild>]
        public virtual GraphChild? Child { get; set; }
    }

    public sealed class RetiredGraphFixture : GraphFixture
    {
        private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _resolving;
        public readonly List<GraphChild> Assigned = [];
        public bool Throw;

        internal Task WaitForBothAsync()
        {
            if (Interlocked.Increment(ref _resolving) == 2) _both.TrySetResult();
            return _both.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }

        public override GraphChild? Child
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException("Retired getter was invoked");
            set
            {
                Assigned.Add(value!);
                value!.ThrowOnRead = Throw;
                if (Throw) throw new InvalidOperationException("Setter failed");
            }
        }
    }

    public sealed class GraphChild : IAsyncDiscoveryInitializer, IDisposable
    {
        [ClassDataSource<GraphDependency>]
        public GraphDependency Injected { get; set; } = null!;

        [ScopedDependency]
        public GraphDependency Service { get; set; } = null!;

        public int DisposeCount;
        private bool _disposedWithDependencies;
        public bool ThrowOnRead;
        public int ReadFailures;
        public Action? OnRead;
        public IAsyncInitializer? Other
        {
            get
            {
                OnRead?.Invoke();
                if (!ThrowOnRead) return null;
                ReadFailures++;
                throw new InvalidOperationException("Cleanup traversal failed");
            }
        }

        // Make both registrations resolve their own value before either reaches the setter.
        public Task InitializeAsync() => TestContext.Current?.TestDetails.TestMethodArguments is [RetiredGraphFixture fixture, _]
            ? fixture.WaitForBothAsync() : Task.CompletedTask;

        public void Dispose()
        {
            DisposeCount++;
            _disposedWithDependencies = Injected.DisposeCount == 0 && Service.DisposeCount == 0;
        }

        internal async Task AssertDisposedAsync()
            => await Assert.That((DisposeCount, Injected.DisposeCount, Service.DisposeCount, _disposedWithDependencies)).IsEqualTo((1, 1, 1, true));
    }

    public sealed class GraphDependency : IDisposable
    {
        public int DisposeCount;
        public void Dispose() => DisposeCount++;
    }

    public sealed class ScopedDependencyAttribute : DependencyInjectionDataSourceAttribute<GraphDependency>
    {
        public override GraphDependency CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(GraphDependency scope, Type type) => scope;
    }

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
    public async Task Write_Only_Scalars_Are_Assigned_Without_A_Tracking_Getter()
    {
        var fixture = new ScalarDestination();
        var injector = new PropertyInjector(new Lazy<IInitializationCallback>(() => new PassthroughInitializationCallback()), "session");
        await injector.InjectPropertiesAsync(fixture, new(), null, new());

        await Assert.That(fixture.ReceivedNumber).IsEqualTo(42);
        await Assert.That(fixture.ReceivedText).IsEqualTo("ready");
        await Assert.That(fixture.ReceivedOptional).IsEqualTo(17);
    }

    public sealed class ScalarDestination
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
        var source = new InitializerSource(typeof(SetterOverride));
        PropertySourceRegistry.Register(typeof(SetterOverride), source);
        await Assert.That(source.GetPropertyMetadata().Single().GetterDeclaringType).IsEqualTo(typeof(VirtualInitializer));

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
    public async Task Legacy_Inherited_Static_Getter_Stays_Outside_Fixture_Dispatch()
    {
        var fixture = new InheritedStaticInitializer();
        PropertySourceRegistry.Register(fixture.GetType(), new InitializerSource(fixture.GetType()));
        var executor = Substitute.For<ITestInstancePropertyExecutor>();
        await new ObjectGraphDiscoverer().VisitTestInstanceGraphAsync(fixture, TestContext.Current!, executor, async (graph, _) =>
        {
            await Assert.That(graph.GetObjectsAtDepth(1).Single()).IsSameReferenceAs(StaticInitializerBase.Child);
        }, default);
        await executor.DidNotReceiveWithAnyArgs().GetTestInstanceProperty(default!, default!, default);
    }

    private class StaticInitializerBase
    {
        [ClassDataSource<ExternalObjectOwnershipTests.Initializer>]
        internal static IAsyncInitializer Child { get; set; } = new ExternalObjectOwnershipTests.Initializer();
    }

    private sealed class InheritedStaticInitializer : StaticInitializerBase;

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

[GenerateGenericTest(typeof(int))]
[GenerateGenericTest(typeof(string))]
public class ClosedGenericProviderTests<T> : PropertyInjectorTests.HasProvider
{
    public new static int Rows() => typeof(T) == typeof(int) ? 42 : 43;

    [Test]
    public async Task Inherited_Property_Uses_The_Closed_Fixture_Provider()
    {
        await Assert.That(Value).IsEqualTo(Rows());
    }
}
