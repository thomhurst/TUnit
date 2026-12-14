using TUnit.Core.Interfaces;

namespace TUnit.TestProject.DeferEnumerationTests;

public class DeferredDiscoveryFailureTests
{
    public sealed class Row(bool fail) : ITestDiscoveryEventReceiver, IDisposable
    {
        public int Order => 0;
        public int DisposeCount { get; private set; }

        public ValueTask OnTestDiscovered(DiscoveredTestContext context)
        {
            if (fail)
            {
                throw new InvalidOperationException("Deferred row discovery failed");
            }

            return default;
        }

        public void Dispose() => DisposeCount++;
    }

    public static IEnumerable<Func<Row>> Rows() => [() => new Row(true), () => new Row(false)];

    [Test]
    [MethodDataSource(nameof(Rows), DeferEnumeration = true)]
    public async Task Discover_Row(Row row)
    {
        await Assert.That(row.DisposeCount).IsEqualTo(0);
    }

    [Test]
    [DependsOn(nameof(Discover_Row), ProceedOnFailure = true)]
    public async Task Both_Arguments_Are_Disposed_Once()
    {
        var rows = TestContext.Current!.Dependencies.DependsOn;
        await Assert.That(rows.Count).IsEqualTo(2);
        foreach (var test in rows)
        {
            var row = (Row)test.TestMethodArguments.Single()!;
            await Assert.That(row.DisposeCount).IsEqualTo(1);
        }
    }
}
