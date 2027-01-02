using TUnit.Core.Extensions;
using TUnit.Core.Interfaces;

#pragma warning disable WIP

namespace TUnit.UnitTests;

/// <summary>
/// Statics are owned by the session, but they must see what per-test injection gave them: the statics of the
/// fixture that is really there, a prepared data source, the whole data row, and event callbacks.
/// </summary>
public class SessionStaticFixtureTests
{
    [MethodDataSource(nameof(CreateFixture))]
    public static ISessionFixture? FromMethod { get; set; }

    [ClassDataSource<GenericSessionFixture<int>>]
    public static ISessionFixture? Generic { get; set; }

    [ClassDataSource<HoldingSessionFixture>]
    public static ISessionFixture? Holding { get; set; }

    [ClassDataSource<DiscoveredFixture<int>>]
    public required ISessionFixture Injected { get; init; }

    public static ISessionFixture CreateFixture() => new DirectSourceSessionFixture();

    [Test]
    public async Task Statics_Of_The_Fixture_Behind_An_Interface_Are_Set_Before_It_Is_Initialized()
    {
        await Assert.That(FromMethod!.StaticSeenDuringInitialization).IsEqualTo("direct");
        await Assert.That(Generic!.StaticSeenDuringInitialization).IsEqualTo("generic");
    }

    [Test]
    public async Task Statics_Of_A_Nested_Fixture_Behind_An_Interface_Are_Set_Before_It_Is_Initialized()
    {
        await Assert.That(Holding!.StaticSeenDuringInitialization).IsEqualTo("discovered");
    }

    [Test]
    [Repeat(2)]
    public async Task Statics_Of_An_Injected_Fixture_Behind_An_Interface_Are_Set_Before_Its_Discovery_Initializer()
    {
        await Assert.That(Injected.StaticSeenDuringInitialization).IsEqualTo("discovered");
        await Assert.That(DiscoveredFixture<int>.Assignments).IsEqualTo(1);
    }

    public interface ISessionFixture
    {
        string? StaticSeenDuringInitialization { get; }
    }

    public sealed class DirectSourceSessionFixture : ISessionFixture, IAsyncInitializer
    {
        [DirectValueSource("direct")]
        public static string? Dependency { get; set; }

        public string? StaticSeenDuringInitialization { get; private set; }

        public Task InitializeAsync()
        {
            StaticSeenDuringInitialization = Dependency;
            return Task.CompletedTask;
        }
    }

    public sealed class GenericSessionFixture<T> : ISessionFixture, IAsyncInitializer
    {
        [Arguments("generic")]
        public static string? Dependency { get; set; }

        public string? StaticSeenDuringInitialization { get; private set; }

        public Task InitializeAsync()
        {
            StaticSeenDuringInitialization = Dependency;
            return Task.CompletedTask;
        }
    }

    public sealed class HoldingSessionFixture : ISessionFixture
    {
        [ClassDataSource<DiscoveredFixture<string>>]
        public required ISessionFixture Nested { get; init; }

        public string? StaticSeenDuringInitialization => Nested.StaticSeenDuringInitialization;
    }

    public sealed class DiscoveredFixture<T> : ISessionFixture, IAsyncDiscoveryInitializer
    {
        private static string? _dependency;
        private static readonly SessionCounter _assignments = new();
        public static int Assignments => _assignments.Value;

        [Arguments("discovered")]
        public static string? Dependency
        {
            get => _dependency;
            set { _dependency = value; _assignments.Increment(); }
        }

        public string? StaticSeenDuringInitialization { get; private set; }

        public Task InitializeAsync()
        {
            StaticSeenDuringInitialization = Dependency;
            return Task.CompletedTask;
        }
    }
}

public class DynamicTestStaticPropertyTests
{
    [Test]
    public async Task Statics_Of_A_Dynamically_Added_Class_Are_Initialized()
    {
        for (var i = 0; i < 2; i++)
        {
            await TestContext.Current!.AddDynamicTest(new DynamicTest<Added<int>>
            {
                TestMethod = instance => instance.Uses_Its_Statics(),
                TestClassArguments = [],
                TestMethodArguments = [],
                Attributes = []
            });
        }
    }

    public class Added<T>
    {
        private static string? _shared;
        private static readonly SessionCounter _assignments = new();

        [Arguments("value")]
        public static string? Shared
        {
            get => _shared;
            set { _shared = value; _assignments.Increment(); }
        }

        [ClassDataSource<Resource>]
        public static Resource? Fixture { get; set; }

        public async Task Uses_Its_Statics()
        {
            await Assert.That(Shared).IsEqualTo("value");
            await Assert.That(_assignments.Value).IsEqualTo(1);
            await Assert.That(Fixture!.IsInitialized).IsTrue();
            await Assert.That(Fixture.IsDisposed).IsFalse();
        }
    }

    public sealed class Resource : IAsyncInitializer, IDisposable
    {
        public bool IsInitialized { get; private set; }
        public bool IsDisposed { get; private set; }

        public Task InitializeAsync()
        {
            IsInitialized = true;
            return Task.CompletedTask;
        }

        public void Dispose() => IsDisposed = true;
    }
}

public class StaticFixtureEventReceiverTests
{
    [ClassDataSource<Receiver>(Shared = SharedType.PerTestSession)]
    public static Receiver? Fixture { get; set; }

    [Test]
    public async Task A_Static_Fixture_Receives_Registration_And_Start()
    {
        var id = TestContext.Current!.Metadata.TestDetails.TestId;
        await Assert.That(Fixture!.Registered.Count(x => x == id)).IsEqualTo(1);
        await Assert.That(Fixture.Started.Count(x => x == id)).IsEqualTo(1);
    }

    [Test]
    [DependsOn(nameof(A_Static_Fixture_Receives_Registration_And_Start))]
    public async Task A_Static_Fixture_Receives_End()
    {
        var id = TestContext.Current!.Dependencies.GetTests(nameof(A_Static_Fixture_Receives_Registration_And_Start))[0].Metadata.TestDetails.TestId;
        await Assert.That(Fixture!.Ended.Count(x => x == id)).IsEqualTo(1);
    }

    public sealed class Receiver : ITestRegisteredEventReceiver, ITestStartEventReceiver, ITestEndEventReceiver
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Registered { get; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<string> Started { get; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<string> Ended { get; } = new();

        public int Order => 0;

        public ValueTask OnTestRegistered(TestRegisteredContext context)
        {
            Registered.Enqueue(context.TestContext.Metadata.TestDetails.TestId);
            return default;
        }

        public ValueTask OnTestStart(TestContext context)
        {
            Started.Enqueue(context.Metadata.TestDetails.TestId);
            return default;
        }

        public ValueTask OnTestEnd(TestContext context)
        {
            Ended.Enqueue(context.Metadata.TestDetails.TestId);
            return default;
        }
    }
}

public class InstanceDataSourceStaticPropertyTests
{
    [ClassDataSource<Rows>]
    public static Rows? Provider { get; set; }

    public IEnumerable<string> GetRows() => Provider is null ? ["unset"] : [Provider.State, "row"];

    [Test]
    [InstanceMethodDataSource(nameof(GetRows))]
    public async Task An_Instance_Data_Source_Reads_Static_Fixtures(string row)
    {
        // The data source runs during discovery, so the fixture is there but not yet initialized.
        await Assert.That(row).IsEqualTo("resolved").Or.IsEqualTo("row");
        await Assert.That(Provider!.State).IsEqualTo("initialized");
        await Assert.That(Rows.Created).IsEqualTo(1);
    }

    public sealed class Rows : IAsyncInitializer
    {
        private static readonly SessionCounter _created = new();
        public static int Created => _created.Value;

        public Rows() => _created.Increment();

        public string State { get; private set; } = "resolved";

        public Task InitializeAsync()
        {
            State = "initialized";
            return Task.CompletedTask;
        }
    }
}

public class StaticDataSourcePreparationTests
{
    [PreparedSource]
    public static string? Direct { get; set; }

    [PreparedGeneratorSource]
    public static string? Generated { get; set; }

    [DirectRowSource(1, "x")]
    public static (int Number, string Text) DirectTuple { get; set; }

    [GeneratorRowSource]
    public static (int Number, string Text) GeneratedTuple { get; set; }

    [Test]
    public async Task A_Data_Source_Is_Prepared_Before_Its_Rows_Are_Read()
    {
        await Assert.That(Direct).IsEqualTo("discovered dependency");
    }

    [Test]
    public async Task A_Generator_Data_Source_Is_Prepared_Before_Its_Rows_Are_Read()
    {
        await Assert.That(Generated).IsEqualTo("discovered dependency");
    }

    [Test]
    public async Task A_Tuple_Receives_The_Whole_Row()
    {
        await Assert.That(DirectTuple).IsEqualTo((1, "x"));
        await Assert.That(GeneratedTuple).IsEqualTo((1, "x"));
    }

    public sealed class Dependency
    {
        public string Name => "dependency";
    }

    public sealed class PreparedSourceAttribute : Attribute, IDataSourceAttribute, IAsyncDiscoveryInitializer
    {
        private string? _state;

        [ClassDataSource<Dependency>]
        public Dependency? Dependency { get; set; }

        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public Task InitializeAsync()
        {
            _state = "discovered";
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            yield return () => Task.FromResult<object?[]?>([$"{_state ?? "unset"} {Dependency?.Name ?? "unset"}"]);
            await Task.CompletedTask;
        }
    }

    public sealed class PreparedGeneratorSourceAttribute : UntypedDataSourceGeneratorAttribute, IAsyncDiscoveryInitializer
    {
        private string? _state;

        [ClassDataSource<Dependency>]
        public Dependency? Dependency { get; set; }

        public Task InitializeAsync()
        {
            _state = "discovered";
            return Task.CompletedTask;
        }

        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => [$"{_state ?? "unset"} {Dependency?.Name ?? "unset"}"];
        }
    }

    public sealed class DirectRowSourceAttribute(params object[] row) : Attribute, IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    public sealed class GeneratorRowSourceAttribute : UntypedDataSourceGeneratorAttribute
    {
        protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata metadata)
        {
            yield return () => [1, "x"];
        }
    }
}
