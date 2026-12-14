using YamlDotNet.RepresentationModel;

namespace TUnit.ImpactAnalysis;

internal static class Compose
{
    public static void AddResources(ImpactConfig config, string root)
    {
        foreach (var file in config.ComposeFiles)
        {
            var path = Path.GetFullPath(file, root);
            var directory = Path.GetDirectoryName(path)!;
            var yaml = new YamlStream();
            using var reader = File.OpenText(path);
            yaml.Load(reader);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode document ||
                Get(document, "services") is not YamlMappingNode services)
            {
                throw new InvalidDataException($"Expected a Compose services mapping in {file}.");
            }

            foreach (var (key, value) in Fields(services))
            {
                var name = key;
                var service = (YamlMappingNode)value;
                var component = config.Components.GetValueOrDefault(name) ?? new Component();
                var dependencies = Get(service, "depends_on") switch
                {
                    YamlSequenceNode sequence => sequence.Children.Select(n => n.ToString()),
                    YamlMappingNode mapping => Fields(mapping).Keys.AsEnumerable(),
                    null => [],
                    _ => throw new InvalidDataException($"Invalid depends_on in {file}.")
                };

                var files = new HashSet<string>(component.Files) { file };
                var buildsFromRoot = component.BuildsFromRoot;
                if (Get(service, "build") is { } build)
                {
                    var context = build is YamlMappingNode map ? Get(map, "context")?.ToString() ?? "." : build.ToString();
                    if (context.Contains('$') || context.Contains("://", StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"Expected a local build context for {name} in {file}.");
                    }

                    var folder = Path.GetFullPath(context, directory);
                    var relative = Relative(folder);
                    // A context that contains the whole repository would claim every file.
                    if (relative == "." || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal))
                    {
                        buildsFromRoot = true;
                    }
                    else
                    {
                        files.Add(relative + "/**/*");
                    }

                    if (build is YamlMappingNode options && Get(options, "dockerfile") is { } dockerfile)
                    {
                        files.Add(Relative(Path.GetFullPath(dockerfile.ToString(), folder)));
                    }
                }

                config.Components[name] = component with
                {
                    Files = files.ToArray(),
                    BuildsFromRoot = buildsFromRoot,
                    DependsOn = component.DependsOn.Union(dependencies).ToArray()
                };
            }
        }

        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        static YamlNode? Get(YamlMappingNode map, string key) => Fields(map).GetValueOrDefault(key);
    }

    // YamlStream resolves aliases. Only expand plain mapping keys, preserving
    // quoted strings and scalar values such as environment variables.
    private static Dictionary<string, YamlNode> Fields(YamlMappingNode map)
    {
        var fields = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        var seen = new HashSet<YamlMappingNode>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<YamlMappingNode>();
        pending.Push(map);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current))
            {
                continue;
            }

            foreach (var (key, value) in current.Children)
            {
                if (key is not YamlScalarNode { Value: "<<", Style: YamlDotNet.Core.ScalarStyle.Plain })
                {
                    fields.TryAdd(key.ToString(), value);
                    continue;
                }

                // Explicit keys win. Earlier maps in a merge sequence win ties.
                if (value is YamlSequenceNode sequence)
                {
                    foreach (var item in sequence.Children.Reverse())
                    {
                        pending.Push(AsMapping(item));
                    }
                }
                else
                {
                    pending.Push(AsMapping(value));
                }
            }
        }

        return fields;

        static YamlMappingNode AsMapping(YamlNode node) => node as YamlMappingNode
            ?? throw new InvalidDataException("Expected a mapping in a Compose merge.");
    }
}
