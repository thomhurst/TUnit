using TUnit.Mocks.SharedMocks.TargetLib;

namespace TUnit.Mocks.Tests;

/// <summary>
/// A referenced assembly that mocks a type also emits its public <c>_MockMemberExtensions</c>
/// setup surface in <c>TUnit.Mocks.Generated</c>. When <see cref="Mock.Of{T}"/> makes this project
/// model the same type, the generator used to emit a second copy: every setup call on that type
/// became ambiguous (CS0121), so a regression fails the build of this project. The reused surface
/// is receiver-based (the engine comes from the mock instance), so it drives mocks created by
/// either assembly.
/// </summary>
public class Issue7974Tests
{
    [Test]
    public async Task Member_Surface_Generated_By_A_Referenced_Assembly_Is_Reused()
    {
        var viaOf = Mock.Of<IRemoteClock>();

        var mock = IRemoteClock.Mock();
        mock.Now().Returns(42);

        IRemoteClock clock = mock.Object;

        await Assert.That(clock.Now()).IsEqualTo(42);
        await Assert.That(viaOf.Object).IsNotNull();
    }
}
