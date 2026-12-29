using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

public class StaticPropertyResolutionBase
{
    [StaticScopeSource]
    public static StaticPropertyResolutionTests.Service? Shared { get; set; }
}

public class StaticPropertyResolutionTests : StaticPropertyResolutionBase
{
    [InstanceScopeSource]
    public required Service Instance { get; set; }

    [Test]
    public Task First_Test_Uses_The_Session_Static_Value() => AssertPropertyLifetimes();

    [Test]
    public Task Second_Test_Uses_The_Session_Static_Value() => AssertPropertyLifetimes();

    private async Task AssertPropertyLifetimes()
    {
        await Assert.That(StaticScopeSourceAttribute.ScopeCount).IsEqualTo(1);
        await Assert.That(StaticScopeSourceAttribute.ServiceCount).IsEqualTo(1);
        await Assert.That(Shared).IsNotNull();
        await Assert.That(Shared!.Scope.DisposeCount).IsEqualTo(0);
        await Assert.That(Instance.Scope.DisposeCount).IsEqualTo(0);
        await Assert.That(ReferenceEquals(Shared, Instance)).IsFalse();
        // The test borrows the static value, so that it can receive events, and owns the instance value.
        await Assert.That(TestContext.Current!.TestDetails.TestClassInjectedPropertyArguments).Count().IsEqualTo(2);
    }

    public sealed class Service(Scope scope)
    {
        public Scope Scope { get; } = scope;
    }

    public sealed class Scope : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    public sealed class InstanceScopeSourceAttribute : DependencyInjectionDataSourceAttribute<Scope>
    {
        public override Scope CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(Scope scope, Type type) => new Service(scope);
    }
}

public sealed class StaticScopeSourceAttribute : DependencyInjectionDataSourceAttribute<StaticPropertyResolutionTests.Scope>
{
    private static readonly SessionCounter _scopeCount = new();
    private static readonly SessionCounter _serviceCount = new();

    public static int ScopeCount => _scopeCount.Value;
    public static int ServiceCount => _serviceCount.Value;

    public override StaticPropertyResolutionTests.Scope CreateScope(DataGeneratorMetadata metadata)
    {
        _scopeCount.Increment();
        return new();
    }

    public override object Create(StaticPropertyResolutionTests.Scope scope, Type type)
    {
        _serviceCount.Increment();
        return new StaticPropertyResolutionTests.Service(scope);
    }
}

public class ReflectionOnlyStaticPropertyResolutionTests
{
    [Test]
    public async Task Static_DI_Source_Receives_Property_Metadata()
    {
        // Open generic declarations have no generated static initializer.
        await StaticPropertyReflectionInitializer.InitializeStaticPropertiesForType(typeof(ReflectionOnlyFixture<int>));

        await Assert.That(ReflectionOnlyFixture<int>.Service).IsNotNull();
        await Assert.That(ReflectionOnlyFixture<int>.Service!.Scope.DisposeCount).IsEqualTo(0);
    }

    private sealed class ReflectionOnlyFixture<T>
    {
        [ReflectionOnlyScopeSource]
        public static StaticPropertyResolutionTests.Service? Service { get; set; }
    }

    public sealed class ReflectionOnlyScopeSourceAttribute : DependencyInjectionDataSourceAttribute<StaticPropertyResolutionTests.Scope>
    {
        public override StaticPropertyResolutionTests.Scope CreateScope(DataGeneratorMetadata metadata) => new();
        public override object Create(StaticPropertyResolutionTests.Scope scope, Type type) => new StaticPropertyResolutionTests.Service(scope);
    }
}
