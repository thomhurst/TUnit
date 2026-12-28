namespace TUnit.Core.Data;

[Obsolete("Use an application-owned cache for scoped values. This type will be removed in TUnit v2.")]
public class ScopedDictionary<TScope>
    where TScope : notnull
{
    private readonly ThreadSafeDictionary<TScope, ThreadSafeDictionary<Type, object?>> _scopedContainers = new();

    public object? GetOrCreate(TScope scope, Type type, Func<Type, object?> factory)
    {
        var innerDictionary = _scopedContainers.GetOrAdd(scope, static _ => new ThreadSafeDictionary<Type, object?>());

        return innerDictionary.GetOrAdd(type, factory);
    }

    /// <summary>
    /// Removes all scopes and their cached instances.
    /// </summary>
    public void Clear() => _scopedContainers.Clear();
}
