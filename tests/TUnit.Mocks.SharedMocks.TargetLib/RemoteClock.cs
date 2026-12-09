using TUnit.Mocks;

namespace TUnit.Mocks.SharedMocks.TargetLib;

public interface IRemoteClock
{
    long Now();
}

public static class SharedMocks
{
    // Generates the public IRemoteClock.Mock() extension in this assembly.
    public static object CreateRemoteClock() => IRemoteClock.Mock();
}
