using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TUnit.Cli;

internal static class BuildInputs
{
    // Replace a version-only edit with the consuming projects' synthetic inputs.
    // Leave structural edits in the diff so the normal full-run rule applies.
    internal static async Task<string[]> ChangesAsync(Repository repository, ProjectInfo[] projects)
    {
        var changes = new List<string>();
        foreach (var path in repository.Changes)
        {
            if (!Path.GetFileName(path).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                changes.Add(path);
                continue;
            }

            try
            {
                var before = await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{path}");
                var ids = ChangedPackages(before, await File.ReadAllTextAsync(path));
                var users = projects.Where(p => p.Inputs.Contains(path)).ToArray();
                if (ids.Count == 0 || users.Length == 0 || users.Any(p => p.TransitivePinning) ||
                    ids.Any(id => !users.Any(p => p.Packages.Contains(id))))
                {
                    changes.Add(path);
                    continue;
                }

                foreach (var id in ids)
                {
                    var input = $"{path} (package {id})";
                    changes.Add(input);
                    foreach (var project in users.Where(p => p.Packages.Contains(id)))
                    {
                        project.Inputs.Add(input);
                    }
                }
            }
            catch (InvalidOperationException)
            {
                changes.Add(path);
            }
        }

        return changes.ToArray();
    }

    internal static HashSet<string> ChangedPackages(string before, string after)
    {
        var left = XElement.Parse(before);
        var right = XElement.Parse(after);
        var a = left.Descendants("PackageVersion").ToArray();
        var b = right.Descendants("PackageVersion").ToArray();
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        if (a.Length != b.Length)
        {
            return ids;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (a[i].Attribute("Version") is { } oldVersion && b[i].Attribute("Version") is { } version &&
                oldVersion.Value != version.Value && b[i].Attribute("Include") is { } name)
            {
                ids.Add(name.Value);
                oldVersion.Value = version.Value;
            }
        }

        return XNode.DeepEquals(left, right) ? ids : [];
    }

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

            var dependencies = Regex.Matches(resource.GetRawText(), @"\{([\w-]+)\.")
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
