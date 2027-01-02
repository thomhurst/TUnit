using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.SlowSharedFixtures;

public class FailingEagerFixture : IAsyncInitializer
{
    public Task InitializeAsync() => throw new InvalidOperationException("The eager fixture failed to start.");
}

[EngineTest(ExpectedResult.Failure)]
public class FailingEagerFixtureTests
{
    [Test, Repeat(1)]
    [ClassDataSource<FailingEagerFixture>(Shared = SharedType.PerTestSession, Eager = true)]
    public void FailsWithTheFixture(FailingEagerFixture fixture)
    {
    }

    [Test]
    public void PassesWithoutTheFixture()
    {
    }
}
