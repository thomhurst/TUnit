using System.Collections.Concurrent;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.EventsSubscribedInsideTheTest;

// A test subscribes to its own events through TestContext.Current.Events, as the migration guide shows. The handlers
// must run for that test only. OnDispose is checked by the engine test, as it is raised after dependents may start.
internal static class Subscriptions
{
    private static readonly Lock DisposedFileLock = new();

    public static readonly ConcurrentQueue<string> Ended = new();

    public static void SubscribeCurrentTest(string label)
    {
        var events = TestContext.Current!.Events;

        events.OnTestEnd?.Add((_, ended) =>
        {
            Ended.Enqueue($"{label}: {ended.Execution.Result?.State}");
            return default;
        }, 0);

        events.OnDispose?.Add((_, _) =>
        {
            if (Environment.GetEnvironmentVariable("TUNIT_EVENTS_INSIDE_TEST_DISPOSED_PATH") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"disposed-{Environment.ProcessId}.txt");
                lock (DisposedFileLock)
                {
                    File.AppendAllText(path, label + Environment.NewLine);
                }
            }

            return default;
        }, 0);
    }
}

[EngineTest(ExpectedResult.Pass)]
public class SubscribingTests
{
    [Test]
    public void Subscribes() => Subscriptions.SubscribeCurrentTest(nameof(Subscribes));

    [Test]
    [DependsOn(nameof(Subscribes))]
    public void Does_Not_Subscribe()
    {
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public void Subscribes_In_The_First_Row(int row)
    {
        if (row == 1)
        {
            Subscriptions.SubscribeCurrentTest($"{nameof(Subscribes_In_The_First_Row)}(1)");
        }
    }
}

public sealed class SharedFixture;

[EngineTest(ExpectedResult.Pass)]
[ClassDataSource<SharedFixture>(Shared = SharedType.PerClass)]
public class SharedFixtureTests(SharedFixture fixture)
{
    [Test]
    public async Task Subscribes_With_A_Shared_Fixture()
    {
        await Assert.That(fixture).IsNotNull();
        Subscriptions.SubscribeCurrentTest(nameof(Subscribes_With_A_Shared_Fixture));
    }

    [Test]
    [DependsOn(nameof(Subscribes_With_A_Shared_Fixture))]
    public async Task Does_Not_Subscribe_With_The_Same_Fixture()
    {
        await Assert.That(fixture).IsNotNull();
    }
}

[EngineTest(ExpectedResult.Pass)]
public class ObserverTests
{
    [Test]
    [DependsOn(typeof(SubscribingTests), nameof(SubscribingTests.Does_Not_Subscribe))]
    [DependsOn(typeof(SubscribingTests), nameof(SubscribingTests.Subscribes_In_The_First_Row), [typeof(int)])]
    [DependsOn(typeof(SharedFixtureTests), nameof(SharedFixtureTests.Does_Not_Subscribe_With_The_Same_Fixture))]
    public async Task OnTestEnd_Ran_Only_For_The_Subscribing_Tests()
    {
        var ended = string.Join(", ", Subscriptions.Ended.OrderBy(x => x, StringComparer.Ordinal));

        await Assert.That(ended).IsEqualTo(
            "Subscribes: Passed, Subscribes_In_The_First_Row(1): Passed, Subscribes_With_A_Shared_Fixture: Passed");
    }
}
