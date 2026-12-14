using System.Globalization;
using Microsoft.Testing.Platform.CommandLine;
using TUnit.Core;
using TUnit.Engine.CommandLineProviders;

namespace TUnit.Engine;

internal readonly record struct TestShard(int Index, int Count)
{
    internal static TestShard? FromOptions(ICommandLineOptions options)
        => options.TryGetOptionArgumentList(ShardCommandProvider.Shard, out var args) ? Parse(args) : null;

    internal static TestShard? Parse(string[] args)
    {
        if (args.Length == 1 && args[0].Split('/') is [var left, var right]
            && int.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            && index >= 1 && index <= count)
        {
            return new TestShard(index, count);
        }

        return null;
    }

    internal void Apply(List<AbstractExecutableTest> tests)
    {
        // A class is indivisible, including deferred rows. Join classes across dependency
        // edges in either direction so even two tests sharing a prerequisite stay together.
        var groups = new Dictionary<Type, Group>();
        Group GroupFor(AbstractExecutableTest test)
        {
            var type = test.Metadata.TestClassType;
            if (!groups.TryGetValue(type, out var group))
            {
                group = new Group(type);
                groups.Add(type, group);
            }

            return group.Root();
        }

        foreach (var test in tests)
        {
            var group = GroupFor(test);
            foreach (var dependency in test.Dependencies)
            {
                var other = GroupFor(dependency.Test);
                if (group == other)
                {
                    continue;
                }

                // The minimum hash identifies the component regardless of discovery order.
                if (other.Hash < group.Hash)
                {
                    (group, other) = (other, group);
                }

                other.Parent = group;
            }
        }

        var (index, count) = this;
        tests.RemoveAll(test => GroupFor(test).Hash % count != index - 1);
    }

    private sealed class Group
    {
        internal readonly uint Hash;
        internal Group? Parent;

        internal Group(Type type)
        {
            // FNV-1a over the class identity. Closed generic names include runtime-specific
            // assembly versions, so use the definition for all instantiations.
            var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
            Hash = 2166136261u;
            foreach (var c in definition.FullName ?? definition.Name)
            {
                Hash = unchecked((Hash ^ c) * 16777619u);
            }
        }

        internal Group Root()
        {
            var group = this;
            while (group.Parent is { } parent)
            {
                // Shorten the path by skipping one level on each step.
                group.Parent = parent.Parent ?? parent;
                group = group.Parent;
            }

            return group;
        }
    }
}
