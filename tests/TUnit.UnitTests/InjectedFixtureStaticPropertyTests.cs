using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

public class InjectedFixtureStaticPropertyTests
{
    [ClassDataSource<Root>(Shared = SharedType.PerTestSession)]
    public required Root Injected { get; init; }

    [ClassDataSource<StaticRoot>]
    public static StaticRoot? Shared { get; set; }

    [Test]
    [Repeat(2)]
    public async Task Statics_Of_Property_Fixtures_Are_Initialized_Once()
    {
        await Assert.That(Injected.ValueDuringInitialization).IsEqualTo("fixture");
        await Assert.That(NestedFixture.Shared).IsEqualTo("fixture");
        await Assert.That(NestedFixture.Assignments).IsEqualTo(1);
    }

    [Test]
    [Repeat(2)]
    [ClassDataSource<ArgumentFixture>]
    public async Task Statics_Of_Argument_Fixtures_Are_Initialized_Once(IArgumentFixture fixture)
    {
        // The parameter declares an interface, so only the injected object reveals the fixture type.
        await Assert.That(fixture.Value).IsEqualTo("fixture");
        await Assert.That(ArgumentFixture.Assignments).IsEqualTo(1);
    }

    [Test]
    [Repeat(2)]
    [ClassDataSource<GenericFixture<int>>]
    public async Task Statics_Of_Closed_Generic_Fixtures_Are_Initialized_Once(GenericFixture<int> fixture)
    {
        await Assert.That(fixture.Value).IsEqualTo("generic");
        await Assert.That(GenericFixture<int>.Assignments).IsEqualTo(1);
    }

    [Test]
    public async Task Statics_Of_Fixtures_Are_Set_Before_A_Static_Value_Is_Initialized()
    {
        await Assert.That(Shared!.ValueDuringInitialization).IsEqualTo("fixture");
        await Assert.That(Shared.GeneratedValueDuringInitialization).IsEqualTo("generated");
    }

    public sealed class Root : IAsyncInitializer
    {
        [ClassDataSource<NestedFixture>]
        public required NestedFixture Nested { get; init; }

        public string? ValueDuringInitialization { get; private set; }

        public Task InitializeAsync()
        {
            ValueDuringInitialization = NestedFixture.Shared;
            return Task.CompletedTask;
        }
    }

    public sealed class NestedFixture
    {
        private static string? _shared;
        private static readonly SessionCounter _assignments = new();
        public static int Assignments => _assignments.Value;

        [DirectValueSource("fixture")]
        public static string? Shared
        {
            get => _shared;
            set { _shared = value; _assignments.Increment(); }
        }
    }

    public interface IArgumentFixture
    {
        string? Value { get; }
    }

    public sealed class ArgumentFixture : IArgumentFixture
    {
        private static string? _shared;
        private static readonly SessionCounter _assignments = new();
        public static int Assignments => _assignments.Value;

        [DirectValueSource("fixture")]
        public static string? Shared
        {
            get => _shared;
            set { _shared = value; _assignments.Increment(); }
        }

        public string? Value => Shared;
    }

    public sealed class GenericFixture<T>
    {
        private static string? _shared;
        private static readonly SessionCounter _assignments = new();
        public static int Assignments => _assignments.Value;

        [Arguments("generic")]
        public static string? Shared
        {
            get => _shared;
            set { _shared = value; _assignments.Increment(); }
        }

        public string? Value => Shared;
    }

    public sealed class StaticRoot : IAsyncInitializer
    {
        [ClassDataSource<StaticNestedFixture>]
        public required StaticNestedFixture Nested { get; init; }

        public string? ValueDuringInitialization { get; private set; }
        public string? GeneratedValueDuringInitialization { get; private set; }

        public Task InitializeAsync()
        {
            ValueDuringInitialization = StaticNestedFixture.Shared;
            GeneratedValueDuringInitialization = StaticNestedFixture.Generated;
            return Task.CompletedTask;
        }
    }

    public sealed class StaticNestedFixture
    {
        [Arguments("generated")]
        public static string? Generated { get; set; }

        [DirectValueSource("fixture")]
        public static string? Shared { get; set; }
    }
}

/// <summary>
/// Implements <see cref="IDataSourceAttribute"/> directly, so no static initializer is generated for it.
/// </summary>
public sealed class DirectValueSourceAttribute(object value) : Attribute, IDataSourceAttribute
{
    public bool SkipIfEmpty { get; set; }
    public bool DeferEnumeration { get; set; }

    public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
    {
        yield return () => Task.FromResult<object?[]?>([value]);
        await Task.CompletedTask;
    }
}
