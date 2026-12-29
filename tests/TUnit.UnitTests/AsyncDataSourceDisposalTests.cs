using TUnit.Core;
using TUnit.Core.Enums;

namespace TUnit.UnitTests;

/// <summary>
/// A consumer that stops reading a data source part way through must still run the source's
/// cleanup. The enumerator was disposed by a DisposeAsync looked up on its concrete type, which a
/// compiler-generated iterator does not have — it implements IAsyncEnumerator&lt;T&gt; explicitly —
/// and the call sat after the loop rather than around it, so an abandoned enumeration ran neither.
/// PropertyInjector returns out of such a loop as soon as it has the value it wants.
/// </summary>
public class AsyncDataSourceDisposalTests
{
    private static DataGeneratorMetadata Metadata() => new()
    {
        TestBuilderContext = null!,
        MembersToGenerate = [],
        TestInformation = null,
        Type = DataGeneratorType.TestParameters,
        TestSessionId = "disposal-tests",
        TestClassInstance = null,
        ClassInstanceArguments = null
    };

    private static async IAsyncEnumerable<int> RowsWithCleanup(List<string> log)
    {
        try
        {
            log.Add("start");
            yield return 1;
            yield return 2;
            yield return 3;
        }
        finally
        {
            log.Add("cleanup");
        }
    }

    [Test]
    public async Task AbandoningTheEnumerationRunsTheSourcesCleanup()
    {
        var log = new List<string>();

        await foreach (var row in MethodDataSourceAttribute.GetRowsFromRuntimeValueAsync(RowsWithCleanup(log), Metadata()))
        {
            _ = await row();
            break;
        }

        await Assert.That(log).IsEquivalentTo(new[] { "start", "cleanup" });
    }

    [Test]
    public async Task ReadingEveryRowRunsTheSourcesCleanup()
    {
        var log = new List<string>();
        var rows = 0;

        await foreach (var row in MethodDataSourceAttribute.GetRowsFromRuntimeValueAsync(RowsWithCleanup(log), Metadata()))
        {
            _ = await row();
            rows++;
        }

        await Assert.That(rows).IsEqualTo(3);
        await Assert.That(log).IsEquivalentTo(new[] { "start", "cleanup" });
    }

    // DisposeAsync is implemented explicitly, so it is not a public member of the enumerator's
    // concrete type — the shape the old lookup searched. A hand-written source like this was
    // never disposed at all, however the enumeration ended.
    private sealed class ExplicitlyDisposedSource(List<string> log) : IAsyncEnumerable<int>
    {
        public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator(log);

        private sealed class Enumerator(List<string> log) : IAsyncEnumerator<int>
        {
            private int _index;

            public int Current { get; private set; }

            ValueTask<bool> IAsyncEnumerator<int>.MoveNextAsync()
            {
                if (_index++ >= 3)
                {
                    return new ValueTask<bool>(false);
                }

                Current = _index;
                return new ValueTask<bool>(true);
            }

            ValueTask IAsyncDisposable.DisposeAsync()
            {
                log.Add("disposed");
                return default;
            }
        }
    }

    [Test]
    public async Task AnExplicitlyDisposedSourceIsDisposedWhenEveryRowIsRead()
    {
        var log = new List<string>();

        await foreach (var row in MethodDataSourceAttribute.GetRowsFromRuntimeValueAsync(new ExplicitlyDisposedSource(log), Metadata()))
        {
            _ = await row();
        }

        await Assert.That(log).IsEquivalentTo(new[] { "disposed" });
    }

    [Test]
    public async Task AnExplicitlyDisposedSourceIsDisposedWhenTheEnumerationIsAbandoned()
    {
        var log = new List<string>();

        await foreach (var row in MethodDataSourceAttribute.GetRowsFromRuntimeValueAsync(new ExplicitlyDisposedSource(log), Metadata()))
        {
            _ = await row();
            break;
        }

        await Assert.That(log).IsEquivalentTo(new[] { "disposed" });
    }
}
