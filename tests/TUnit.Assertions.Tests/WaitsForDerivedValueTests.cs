using System.Globalization;

namespace TUnit.Assertions.Tests;

/// <summary>
/// <c>WaitsFor</c> on a value mapped from a delegate source (a type check, a member, a parsed string) must read the
/// source again on every attempt, as it does on the source itself. Each source here turns ready on its third read, so
/// the tests pass only when the source is read again, and never depend on timing; the timeout only bounds a hang.
/// </summary>
public class WaitsForDerivedValueTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollingInterval = TimeSpan.FromMilliseconds(10);

    public sealed record Order(string Status);

    private sealed class LiveOrder
    {
        private int _reads;

        public string Status => ++_reads >= 3 ? "ready" : "starting";
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => (object)(++reads >= 3 ? 5 : 0)).IsTypeOf<int>()
            .And.WaitsFor(value => value.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_On_A_Member_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => new Order(++reads >= 3 ? "ready" : "starting"))
            .Member(order => order.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_WhenParsedInto_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => Task.FromResult((++reads >= 3 ? 5 : 0).ToString(CultureInfo.InvariantCulture)))
            .WhenParsedInto<int>()
            .WaitsFor(value => value.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsNotNull_On_A_Nullable_Value_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => (int?)(++reads >= 3 ? 5 : 0)).IsNotNull()
            .And.WaitsFor(value => value.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Returns_The_Fresh_Value()
    {
        var reads = 0;

        var value = await Assert.That(() => (object)(++reads >= 3 ? 5 : 0)).IsTypeOf<int>()
            .And.WaitsFor(current => current.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(value).IsEqualTo(5);
    }

    [Test]
    public async Task WaitsFor_On_A_Member_Of_One_Object_Reads_The_Member_Again()
    {
        var order = new LiveOrder();

        await Assert.That(order)
            .Member(o => o.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));
    }

    [Test]
    public async Task WaitsFor_After_Throws_Does_Not_Run_The_Action_Again()
    {
        var calls = 0;

        await Assert.That(() =>
            {
                calls++;
                throw new InvalidOperationException("boom");
            })
            .Throws<InvalidOperationException>()
            .And.WaitsFor(exception => exception.HasMessage("boom"), Timeout, PollingInterval);

        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task WaitsFor_After_Two_Maps_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => (object)new Order(++reads >= 3 ? "ready" : "starting")).IsTypeOf<Order>()
            .And.Member(order => order.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Reads_The_Source_Once_Per_Attempt()
    {
        var reads = 0;
        var attempts = 0;

        await Assert.That(() => (object)(++reads >= 3 ? 5 : 0)).IsTypeOf<int>()
            .And.WaitsFor(
                value =>
                {
                    attempts++;
                    return value.IsEqualTo(5);
                },
                Timeout,
                PollingInterval);

        // One read for the type check, then one per attempt.
        await Assert.That(reads).IsEqualTo(attempts + 1);
    }
}
