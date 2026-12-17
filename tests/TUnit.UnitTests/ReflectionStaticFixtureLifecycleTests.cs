using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

public class ReflectionStaticFixtureLifecycleTests
{
    [ClassDataSource<Fixture>]
    public static Fixture? Shared { get; set; }

    [Test]
    [Repeat(2)]
    public async Task Static_Fixture_Receives_Injection_And_Initialization()
    {
        await Assert.That(Shared).IsNotNull();
        await Assert.That(Shared!.Dependency).IsNotNull();
        await Assert.That(Shared.Dependency!.Initialized).IsTrue();
        await Assert.That(Shared.InitializationCount).IsEqualTo(1);
    }

    public sealed class Fixture : IAsyncInitializer
    {
        [ClassDataSource<Dependency>]
        public Dependency? Dependency { get; set; }

        public int InitializationCount { get; private set; }

        public Task InitializeAsync()
        {
            if (Dependency?.Initialized != true)
                throw new InvalidOperationException("Nested dependency must be initialized first.");
            InitializationCount++;
            return Task.CompletedTask;
        }
    }

    public sealed class Dependency : IAsyncInitializer
    {
        public bool Initialized { get; private set; }
        public Task InitializeAsync()
        {
            Initialized = true;
            return Task.CompletedTask;
        }
    }
}
