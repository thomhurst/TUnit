using System.Runtime.CompilerServices;
using TUnit.Core.Interfaces;

namespace TUnit.Core;

/// <summary>
/// Remembers how the class data source attributes share each fixture instance, whether one of them asked
/// for it to be initialized eagerly, and the initializations that are using it.
/// </summary>
/// <remarks>
/// Keyed by the instance itself, so eager initialization works on exactly the instance the tests receive,
/// in both discovery modes. Entries do not keep instances alive.
/// </remarks>
internal static class SharedFixtureRegistry
{
    private static readonly ConditionalWeakTable<object, Entry> Entries = new();
    private static volatile bool _hasEagerFixtures;

    /// <summary>
    /// Whether any eager fixture was ever registered in this process. Lets runs without them skip the search.
    /// </summary>
    internal static bool HasEagerFixtures => _hasEagerFixtures;

    /// <summary>
    /// Records an instance that a class data source produced. Eager if any of its data sources is.
    /// </summary>
    internal static void Register(object? instance, SharedType shared, bool eager)
    {
        // A fixture without an initializer can still hold others that have one.
        if (instance is null || shared == SharedType.None || (!eager && instance is not IAsyncInitializer))
        {
            return;
        }

        var entry = GetOrAdd(instance);
        entry.Shared ??= new StrongBox<SharedType>(shared);

        if (eager)
        {
            entry.Eager = true;
            _hasEagerFixtures = true;
        }
    }

    internal static bool IsEager(object instance) => Entries.TryGetValue(instance, out var entry) && entry.Eager;

    /// <summary>
    /// How the instance is shared, or <c>null</c> if it is not a shared class data source.
    /// </summary>
    internal static SharedType? GetSharedType(object instance)
        => Entries.TryGetValue(instance, out var entry) ? entry.Shared?.Value : null;

    /// <summary>
    /// Makes disposal of the instance wait for an eager initialization that uses it.
    /// </summary>
    /// <param name="instance">The fixture, or one that it depends on.</param>
    /// <param name="initialization">Must never fail.</param>
    internal static void AddEagerInitialization(object instance, Task initialization)
    {
        var entry = GetOrAdd(instance);

        lock (entry)
        {
            entry.EagerInitialization = entry.EagerInitialization is { IsCompleted: false } other
                ? Task.WhenAll(other, initialization)
                : initialization;
        }
    }

    internal static Task? GetEagerInitialization(object instance)
        => Entries.TryGetValue(instance, out var entry) ? entry.EagerInitialization : null;

    /// <summary>
    /// Makes disposal of the instance wait for initializations of the objects inside it.
    /// </summary>
    internal static void AddNestedInitializations(object instance, List<Task> initializations)
    {
        var entry = GetOrAdd(instance);

        lock (entry)
        {
            // Every test that waits for a shared object records it, so keep each one once.
            entry.NestedInitializations = [.. entry.NestedInitializations.Union(initializations).Where(static initialization => !initialization.IsCompleted)];
        }
    }

    internal static Task[] GetNestedInitializations(object instance)
        => Entries.TryGetValue(instance, out var entry) ? entry.NestedInitializations : [];

    private static Entry GetOrAdd(object instance)
        => Entries.TryGetValue(instance, out var entry) ? entry : Entries.GetValue(instance, static _ => new Entry());

    private sealed class Entry
    {
        private volatile StrongBox<SharedType>? _shared;
        private volatile bool _eager;
        private volatile Task? _eagerInitialization;
        private volatile Task[] _nestedInitializations = [];

        public StrongBox<SharedType>? Shared { get => _shared; set => _shared = value; }

        public bool Eager { get => _eager; set => _eager = value; }

        public Task? EagerInitialization { get => _eagerInitialization; set => _eagerInitialization = value; }

        public Task[] NestedInitializations { get => _nestedInitializations; set => _nestedInitializations = value; }
    }
}
