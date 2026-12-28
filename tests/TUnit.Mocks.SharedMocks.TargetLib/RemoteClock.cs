using TUnit.Mocks;

namespace TUnit.Mocks.SharedMocks.TargetLib;

public interface IRemoteClock
{
    long Now();
}

public interface IRemoteStore<T>
{
    T Load(int id);
}

public class RemoteBox<T>
{
    public RemoteBox(string label) => Label = label;

    public string Label { get; }

    public virtual T? Value => default;
}

public static class SharedMocks
{
    // Generates the public IRemoteClock.Mock() and IRemoteStore<T>.Mock() extensions in this assembly.
    public static object CreateRemoteClock() => IRemoteClock.Mock();

    public static object CreateRemoteStore() => IRemoteStore<int>.Mock();

    // Generates RemoteBox<int>.Mock(string) only: class mocks keep their constructed type, so the
    // extension does not apply to RemoteBox<string>.
    public static object CreateRemoteBox() => RemoteBox<int>.Mock("int-box");

    // Generates the public GuardedClock member surface in this assembly. The class carries an
    // internal virtual member that consumes member id 0 here; see ReuseSurfaceTypes.cs.
    public static object CreateGuardedClock() => Mock.Of<GuardedClock>();

    // Generates the typed-raise (ref-parameter) event surface; see ReuseSurfaceTypes.cs.
    public static object CreateRefEvents() => IRefEvents.Mock();

    // Generates the non-span ref-struct out-parameter surface; see ReuseSurfaceTypes.cs.
    public static object CreateRations() => IRations.Mock();

    // Generates a generic interface's generic-method surface; see ReuseSurfaceTypes.cs.
    public static object CreateRemoteMapper() => IRemoteMapper<int>.Mock();
}
