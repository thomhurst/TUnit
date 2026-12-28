using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TUnit.ImpactAnalysis;

internal static partial class BuildInputs
{
    internal sealed record PackageChange(string Id, string? Framework);

    internal sealed record PackageEdit(HashSet<string> Consumers, List<PackageChange> Changes);

    internal static async Task<Dictionary<string, PackageEdit>> PackageConsumersAsync(Repository repository, ProjectInfo[] projects)
    {
        var owners = new Dictionary<string, PackageEdit>(Repository.PathsComparer);
        foreach (var path in repository.Changes)
        {
            if (!Path.GetFileName(path).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                continue;
            }

            try
            {
                var before = await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{path}");
                var changes = ChangedPackages(before, await File.ReadAllTextAsync(path));
                var users = projects.Where(p => p.Inputs.Contains(path)).ToArray();
                if (changes.Count != 0 && users.Length != 0 && !users.Any(p => p.TransitivePinning) &&
                    changes.All(change => users.Any(p => p.Packages.Contains(change.Id))))
                {
                    var consumers = users.Where(p => changes.Any(c => p.Packages.Contains(c.Id)))
                        .Select(p => p.Path).ToHashSet(Repository.PathsComparer);
                    owners[path] = new(consumers, changes);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or System.Xml.XmlException)
            {
                // No baseline file. Leave the normal build-wide fallback in place.
            }
        }

        return owners;
    }

    internal static string[]? AffectedFrameworks(ProjectInfo project, List<PackageChange> changes)
    {
        var frameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes.Where(c => project.Packages.Contains(c.Id)))
        {
            if (change.Framework == null || !project.FrameworkPackages.TryGetValue(change.Framework, out var references) ||
                !references.Packages.Contains(change.Id))
            {
                return null;
            }

            frameworks.Add(references.Framework);
        }

        return frameworks.Count == 0 ? null : frameworks.Order(StringComparer.Ordinal).ToArray();
    }

    // Accept one literal equality on the item or its group. More complex MSBuild
    // expressions, including disjunctions, cannot establish this bound.
    [GeneratedRegex(@"^\s*'\$\(TargetFramework\)'\s*==\s*'([a-zA-Z0-9._-]+)'\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex FrameworkCondition();

    private static string? FrameworkOf(XElement item)
    {
        if (item.Parent is not { Name.LocalName: "ItemGroup", Parent.Name.LocalName: "Project" } group)
        {
            return null;
        }

        var conditions = item.Attributes("Condition").Concat(group.Attributes("Condition")).ToArray();
        if (conditions.Length != 1)
        {
            return null;
        }

        var match = FrameworkCondition().Match(conditions[0].Value);
        return match.Success ? match.Groups[1].Value : null;
    }

    internal static List<PackageChange> ChangedPackages(string before, string after)
    {
        var left = XElement.Parse(before);
        var right = XElement.Parse(after);
        var a = left.Descendants("PackageVersion").ToArray();
        var b = right.Descendants("PackageVersion").ToArray();
        List<PackageChange> changes = [];
        if (a.Length != b.Length)
        {
            return changes;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (a[i].Attribute("Version") is { } oldVersion && b[i].Attribute("Version") is { } version &&
                oldVersion.Value != version.Value && b[i].Attribute("Include") is { } name)
            {
                // Keep every changed PackageVersion, even if another entry wins during
                // evaluation. This can select extra frameworks but cannot omit a changed one.
                changes.Add(new(name.Value, FrameworkOf(b[i])));
                oldVersion.Value = version.Value;
            }
        }

        return XNode.DeepEquals(left, right) ? changes : [];
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value)),
        _ => []
    };

    internal static void AddAspireResources(ImpactConfig config, string root)
    {
        if (config.AspireManifest is not { } path)
        {
            return;
        }

        var manifestPath = Path.GetFullPath(path, root);
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var resources = manifest.RootElement.GetProperty("resources");
        foreach (var item in resources.EnumerateObject())
        {
            var resource = item.Value;
            var projects = new List<string>();
            if (resource.GetProperty("type").GetString()?.StartsWith("project.", StringComparison.Ordinal) == true)
            {
                var project = Path.Combine(Path.GetDirectoryName(manifestPath)!, resource.GetProperty("path").GetString()!);
                projects.Add(Path.GetRelativePath(root, project).Replace('\\', '/'));
            }

            var dependencies = Strings(resource).SelectMany(value => Regex.Matches(value, @"\{([\w-]+)\."))
                .Select(match => match.Groups[1].Value).Where(n => n != item.Name && resources.TryGetProperty(n, out _)).Distinct();
            var existing = config.Components.GetValueOrDefault(item.Name) ?? new Component();
            config.Components[item.Name] = existing with
            {
                Projects = [.. existing.Projects, .. projects],
                Files = [.. existing.Files, path],
                DependsOn = existing.DependsOn.Union(dependencies).ToArray()
            };
        }
    }
}
