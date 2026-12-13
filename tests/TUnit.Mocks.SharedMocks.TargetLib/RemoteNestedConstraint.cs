using TUnit.Mocks;

namespace TUnit.Mocks.SharedMocks.TargetLib;

public class RemoteOuter<TKey>
{
    public class Base
    {
    }
}

public class RemoteIntEntity : RemoteOuter<int>.Base
{
}

/// <summary>Constrained to a closed type nested in a generic class.</summary>
public interface IRemoteHandler<T> where T : RemoteOuter<int>.Base
{
    int Handle(T item);
}

/// <summary>Constrained to a nested type whose containing type mentions another type parameter.</summary>
public interface IRemoteKeyedHandler<T, TKey> where T : RemoteOuter<TKey>.Base
{
    int Handle(T item, TKey key);
}

public static class SharedNestedConstraintMocks
{
    // Generates the open IRemoteHandler<T>.Mock() and IRemoteKeyedHandler<T, TKey>.Mock()
    // extensions in this assembly; their constraints name a type nested in a generic class.
    public static object CreateHandler() => IRemoteHandler<RemoteIntEntity>.Mock();

    public static object CreateKeyedHandler() => IRemoteKeyedHandler<RemoteIntEntity, int>.Mock();
}
