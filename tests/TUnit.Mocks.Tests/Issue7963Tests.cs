using TUnit.Mocks.SharedMocks.TargetLib;

namespace TUnit.Mocks.Tests;

/// <summary>
/// A referenced assembly already generates the public IRemoteClock.Mock() extension. This project
/// must reuse it, not generate its own: a second copy makes every call below ambiguous (CS0121),
/// so a regression fails the build of this project.
/// </summary>
public class Issue7963Tests
{
    [Test]
    public async Task Mock_Generated_By_A_Referenced_Assembly_Is_Reused()
    {
        var mock = IRemoteClock.Mock();
        mock.Now().Returns(42);

        IRemoteClock clock = mock.Object;

        await Assert.That(clock.Now()).IsEqualTo(42);
    }
}
