namespace TUnit.UnitTests;

/// <summary>
/// A fixture type can have a static property whose value injects that same shared fixture.
/// </summary>
public class StaticPropertyCycleTests
{
    [ClassDataSource<Shared>(Shared = SharedType.PerTestSession)]
    public required Shared Fixture { get; init; }

    [Test]
    [Repeat(2)]
    public async Task A_Static_That_Injects_The_Fixture_Which_Declares_It_Does_Not_Deadlock()
    {
        await Assert.That(Shared.Static).IsNotNull();
        await Assert.That(Shared.Static!.Back).IsSameReferenceAs(Fixture);
        await Assert.That(StaticFixture.Created).IsEqualTo(1);
    }

    public sealed class Shared
    {
        [ClassDataSource<StaticFixture>]
        public static StaticFixture? Static { get; set; }
    }

    public sealed class StaticFixture
    {
        private static readonly SessionCounter _created = new();
        public static int Created => _created.Value;

        public StaticFixture() => _created.Increment();

        [ClassDataSource<Shared>(Shared = SharedType.PerTestSession)]
        public required Shared Back { get; init; }
    }
}
