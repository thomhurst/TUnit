using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8251;

// An exception from Dispose or DisposeAsync of a test class does not fail the test, but it is
// logged as a warning (#8251). TUnit.Engine.Tests checks the output.

[EngineTest(ExpectedResult.Pass)]
public class ThrowingAsyncDisposalTests : IAsyncDisposable
{
    [Test]
    public void Passes_Async()
    {
    }

    public ValueTask DisposeAsync() => throw new IOException("Intentional DisposeAsync failure (#8251)");
}

[EngineTest(ExpectedResult.Pass)]
public class ThrowingSyncDisposalTests : IDisposable
{
    [Test]
    public void Passes_Sync()
    {
    }

    public void Dispose() => throw new IOException("Intentional Dispose failure (#8251)");
}
