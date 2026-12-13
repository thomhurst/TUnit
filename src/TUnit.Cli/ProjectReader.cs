using Microsoft.Build.Evaluation;

namespace TUnit.Cli;

internal static class ProjectReader
{
    private static readonly HashSet<string> InputItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "Compile", "Content", "None", "EmbeddedResource", "AdditionalFiles", "Analyzer", "Protobuf"
    };

    // Called only after MSBuildLocator registers the SDK. Evaluate without executing build targets.
    public static ProjectInfo[] Read(Repository repository)
    {
        using var collection = new ProjectCollection();
        var projects = new List<ProjectInfo>();
        foreach (var path in repository.Projects)
        {
            var fullPath = Path.Combine(repository.Root, path);
            var info = new ProjectInfo(path);
            var outer = collection.LoadProject(fullPath);
            Collect(outer);
            foreach (var framework in outer.GetPropertyValue("TargetFrameworks").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Collect(collection.LoadProject(fullPath, new Dictionary<string, string> { ["TargetFramework"] = framework }, null));
            }

            projects.Add(info);
            collection.UnloadAllProjects();

            void Collect(Project project)
            {
                info.Assembly = project.GetPropertyValue("AssemblyName");
                if (project.GetPropertyValue("TargetFramework").Length > 0 && project.GetPropertyValue("TargetPath") is { Length: > 0 } output)
                {
                    info.Outputs.Add(output);
                }

                info.Packages.UnionWith(project.GetItems("PackageReference").Select(p => p.EvaluatedInclude));
                info.Sources.UnionWith(project.GetItems("Compile").Select(p => Relative(p.GetMetadataValue("FullPath"))));
                info.TransitivePinning |= IsTrue("CentralPackageTransitivePinningEnabled");
                info.IsTest |= IsTrue("IsTestProject") || IsTrue("IsTestingPlatformApplication") ||
                    project.GetItems("PackageReference").Any(item => item.EvaluatedInclude.Equals("TUnit", StringComparison.OrdinalIgnoreCase));
                foreach (var import in project.Imports)
                {
                    info.Inputs.Add(Relative(import.ImportedProject.FullPath));
                }

                foreach (var item in project.Items)
                {
                    if (item.ItemType.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                    {
                        info.References.Add(Relative(item.GetMetadataValue("FullPath")));
                    }
                    else if (InputItems.Contains(item.ItemType))
                    {
                        info.Inputs.Add(Relative(item.GetMetadataValue("FullPath")));
                    }
                }

                bool IsTrue(string name) => project.GetPropertyValue(name).Equals("true", StringComparison.OrdinalIgnoreCase);
                string Relative(string file) => Path.GetRelativePath(repository.Root, file).Replace(Path.DirectorySeparatorChar, '/');
            }
        }

        return projects.ToArray();
    }
}
