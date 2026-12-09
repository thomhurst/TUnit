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

public static class SharedMocks
{
    // Generates the public IRemoteClock.Mock() and IRemoteStore<T>.Mock() extensions in this assembly.
    public static object CreateRemoteClock() => IRemoteClock.Mock();

    public static object CreateRemoteStore() => IRemoteStore<int>.Mock();
}
