using TUnit.Core.Interfaces;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._1836;

[NotInParallel]
public class TestDbContext : IAsyncInitializer, IAsyncDisposable, ITestEndEventReceiver
{
    private bool _isConnectionOpen;

    public string[] FetchThings()
    {
        if (!_isConnectionOpen)
        {
            throw new InvalidOperationException();
        }

        // Retrieve things from the database.
        return [];
    }

    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        _isConnectionOpen = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask OnTestEnd(TestContext testContext, CancellationToken cancellationToken)
    {
        if (!_isConnectionOpen)
        {
            throw new InvalidOperationException();
        }

        // Delete all rows in the things table.
        return default(ValueTask);
    }

    public ValueTask DisposeAsync()
    {
        _isConnectionOpen = false;
        return default(ValueTask);
    }

    public int Order { get; }
}

[EngineTest(ExpectedResult.Pass)]
public class Tests
{
    [ClassDataSource<TestDbContext>(Shared = SharedType.PerTestSession)]
    public required TestDbContext DbContext { get; init; }

    [Test]
    public async Task EmptyThings()
    {
        await Assert.That(DbContext.FetchThings()).IsEmpty();
    }
}
