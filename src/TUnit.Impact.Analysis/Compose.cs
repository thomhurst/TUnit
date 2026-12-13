using YamlDotNet.RepresentationModel;

namespace TUnit.Cli;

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
            yaml.Load(new YamlDotNet.Core.MergingParser(new YamlDotNet.Core.Parser(reader)));
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode document ||
                Get(document, "services") is not YamlMappingNode services)
            {
                throw new InvalidDataException($"Expected a Compose services mapping in {file}.");
            }

            foreach (var (key, value) in services.Children)
            {
                var name = key.ToString();
                var service = (YamlMappingNode)value;
                var component = config.Components.GetValueOrDefault(name) ?? new Component();
                var dependencies = Get(service, "depends_on") switch
                {
                    YamlSequenceNode sequence => sequence.Children.Select(n => n.ToString()),
                    YamlMappingNode mapping => mapping.Children.Keys.Select(n => n.ToString()),
                    null => [],
                    _ => throw new InvalidDataException($"Invalid depends_on in {file}.")
                };

                var files = new HashSet<string>(component.Files) { file };
                if (Get(service, "build") is { } build)
                {
                    var context = build is YamlMappingNode map ? Get(map, "context")?.ToString() ?? "." : build.ToString();
                    if (context.Contains('$') || context.Contains("://", StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"Expected a local build context for {name} in {file}.");
                    }

                    var folder = Path.GetFullPath(context, directory);
                    var relative = Relative(folder);
                    files.Add(relative == "." ? "**/*" : relative + "/**/*");
                    if (build is YamlMappingNode options && Get(options, "dockerfile") is { } dockerfile)
                    {
                        files.Add(Relative(Path.GetFullPath(dockerfile.ToString(), folder)));
                    }
                }

                config.Components[name] = component with
                {
                    Files = files.ToArray(),
                    DependsOn = component.DependsOn.Union(dependencies).ToArray()
                };
            }
        }

        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        static YamlNode? Get(YamlMappingNode map, string key) => map.Children.TryGetValue(key, out var value) ? value : null;
    }
}
