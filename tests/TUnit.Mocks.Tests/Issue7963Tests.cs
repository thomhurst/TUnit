using TUnit.Mocks.SharedMocks.TargetLib;

namespace TUnit.Mocks.Tests;

/// <summary>
/// A referenced assembly already generates the public IRemoteClock.Mock() and IRemoteStore&lt;T&gt;.Mock()
/// extensions. This project must reuse them, not generate its own: a second copy makes every call
/// below ambiguous (CS0121), so a regression fails the build of this project. The referenced
/// RemoteEndpoint extension takes Mock() and Mock(string) but not Mock(int), so this project must
/// still generate its own: a regression there fails the build on RemoteEndpoint.Mock(8080).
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

    [Test]
    public async Task Generic_Mock_Generated_By_A_Referenced_Assembly_Is_Reused_Inside_A_Generic_Method()
    {
        IRemoteStore<string> store = CreateStore("value");

        await Assert.That(store.Load(1)).IsEqualTo("value");
    }

    [Test]
    public async Task Constructor_Overload_Missing_From_A_Visible_Extension_Is_Still_Generated()
    {
        var mock = RemoteEndpoint.Mock(8080);

        await Assert.That(mock.Object.Address).IsEqualTo("localhost:8080");
    }

    private static IRemoteStore<T> CreateStore<T>(T value)
    {
        // The method's T is in scope only inside this method.
        var mock = IRemoteStore<T>.Mock();
        mock.Load(1).Returns(value);
        return mock.Object;
    }
}
