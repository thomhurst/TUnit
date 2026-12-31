using Microsoft.Build.Evaluation;

namespace TUnit.ImpactAnalysis;

internal static class ProjectReader
{
    private static readonly HashSet<string> InputItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "RepositoryInput", "Compile", "Content", "None", "EmbeddedResource", "AdditionalFiles",
        "GlobalAnalyzerConfigFiles", "EditorConfigFiles", "Analyzer", "Protobuf", "OpenApiReference", "OpenApiProjectReference"
    };

    private static readonly HashSet<string> AnalyzerItemTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AdditionalFiles", "GlobalAnalyzerConfigFiles", "EditorConfigFiles"
    };

    private static readonly HashSet<string> RuntimeItemTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "RepositoryInput", "Content", "EmbeddedResource", "Protobuf", "OpenApiReference", "OpenApiProjectReference"
    };

    /// <summary>Whether the build copies an item that it otherwise only compiles or lists, so code can read the file at run time.</summary>
    internal static bool IsCopied(string itemType, string copyToOutput, string copyToPublish)
    {
        return (itemType.Equals("None", StringComparison.OrdinalIgnoreCase) || itemType.Equals("Compile", StringComparison.OrdinalIgnoreCase)) &&
            (Copies(copyToOutput) || Copies(copyToPublish));

        static bool Copies(string value) => value.Length > 0 && !value.Equals("Never", StringComparison.OrdinalIgnoreCase);
    }

    // Called only after MSBuildLocator registers the SDK. Evaluate without executing build targets.
    internal static void Evaluate(Repository repository, ProjectInfo[] result, List<int> pending,
        string configuration, string? runtime, int workers, string[] inputItems, CancellationToken token)
    {
        var fileItems = new HashSet<string>(InputItems, StringComparer.OrdinalIgnoreCase);
        fileItems.UnionWith(inputItems);
        var settings = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token };
        Parallel.ForEach(pending, settings, () => new ProjectCollection(), (index, _, collection) =>
        {
            var path = repository.Projects[index];
            var properties = new Dictionary<string, string> { ["Configuration"] = configuration };
            if (runtime != null)
            {
                properties["RuntimeIdentifier"] = runtime;
            }
            var fullPath = Path.Combine(repository.Root, path);
            var outer = collection.LoadProject(fullPath, properties, null);
            var info = new ProjectInfo(path)
            {
                BuildInputOnly = outer.GetPropertyValue("TUnitImpactBuildOnly").Equals("true", StringComparison.OrdinalIgnoreCase)
            };
            Collect(outer);
            foreach (var framework in outer.GetPropertyValue("TargetFrameworks").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Collect(collection.LoadProject(fullPath, new Dictionary<string, string>(properties) { ["TargetFramework"] = framework }, null));
            }

            result[index] = info;
            collection.UnloadAllProjects();
            return collection;

            void Collect(Project project)
            {
                if (project.GetPropertyValue("TargetFramework").Length > 0 &&
                    project.GetPropertyValue("AssemblyName") is { Length: > 0 } assembly)
                {
                    info.Assemblies.Add(assembly);
                }

                if (project.GetPropertyValue("TargetFramework").Length > 0 && project.GetPropertyValue("TargetPath") is { Length: > 0 } output)
                {
                    info.Outputs.Add(output);
                    var framework = project.GetPropertyValue("TargetFramework");
                    info.OutputFrameworks[output] = framework;
                    info.FrameworkReferences.TryAdd(framework, new(Repository.PathsComparer));
                }

                var packages = project.GetItems("PackageReference").Select(p => p.EvaluatedInclude);
                if (project.GetPropertyValue("TargetFramework") is { Length: > 0 } target)
                {
                    var references = new FrameworkPackageReferences { Framework = target };
                    references.Packages.UnionWith(packages);
                    info.FrameworkPackages[target] = references;
                    info.Packages.UnionWith(references.Packages);
                }
                else
                {
                    info.Packages.UnionWith(packages);
                }

                if (project.GetPropertyValue("ProjectAssetsFile") is { Length: > 0 } assets)
                {
                    info.RestoreAssets.Add(Relative(Path.GetFullPath(assets, project.DirectoryPath)));
                }

                info.Sources.UnionWith(project.GetItems("Compile").Select(p => Relative(p.GetMetadataValue("FullPath"))));
                info.TransitivePinning |= IsTrue("CentralPackageTransitivePinningEnabled");
                info.IsTest |= IsTrue("IsTestProject") || IsTrue("IsTestingPlatformApplication") ||
                    project.GetItems("PackageReference").Any(item => item.EvaluatedInclude.Equals("TUnit", StringComparison.OrdinalIgnoreCase));
                foreach (var import in project.Imports)
                {
                    info.Imports.Add(Relative(import.ImportedProject.FullPath));
                    info.Inputs.Add(Relative(import.ImportedProject.FullPath));
                }

                foreach (var item in project.Items)
                {
                    if (item.ItemType.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                    {
                        var reference = Relative(item.GetMetadataValue("FullPath"));
                        info.References.Add(reference);
                        if (item.GetMetadataValue("ReferenceOutputAssembly").Equals("false", StringComparison.OrdinalIgnoreCase))
                        {
                            info.BuildReferences.Add(reference);
                        }

                        if (!item.GetMetadataValue("ReferenceOutputAssembly").Equals("false", StringComparison.OrdinalIgnoreCase) &&
                            Path.GetFileNameWithoutExtension(reference) is not ("TUnit.Engine" or "TUnit.Core" or "TUnit.Assertions"))
                        {
                            info.RuntimeReferences.Add(reference);
                            if (info.FrameworkReferences.TryGetValue(project.GetPropertyValue("TargetFramework"), out var references))
                            {
                                references.Add(reference);
                            }
                        }
                    }
                    else
                    {
                        if (item.ItemType.Equals("Reference", StringComparison.OrdinalIgnoreCase) &&
                            item.GetMetadataValue("HintPath") is { Length: > 0 } hint)
                        {
                            info.BinaryReferences.Add(Relative(Path.GetFullPath(hint, project.DirectoryPath)));
                        }

                        if (fileItems.Contains(item.ItemType))
                        {
                            var fullItemPath = item.GetMetadataValue("FullPath");
                            var relative = Relative(fullItemPath);
                            info.Inputs.Add(relative);
                            if (AnalyzerItemTypes.Contains(item.ItemType))
                            {
                                info.AnalyzerInputs.Add(relative);
                                (item.ItemType.Equals("AdditionalFiles", StringComparison.OrdinalIgnoreCase) ? info.AdditionalFiles : info.AnalyzerConfigs).Add(relative);
                            }
                            else if (RuntimeItemTypes.Contains(item.ItemType) || inputItems.Contains(item.ItemType, StringComparer.OrdinalIgnoreCase))
                            {
                                info.RuntimeInputs.Add(relative);
                                if (item.ItemType.Equals("EmbeddedResource", StringComparison.OrdinalIgnoreCase) &&
                                    fullItemPath.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
                                {
                                    var rootNamespace = project.GetPropertyValue("RootNamespace");
                                    if (string.IsNullOrWhiteSpace(rootNamespace))
                                    {
                                        rootNamespace = project.GetPropertyValue("AssemblyName");
                                    }

                                    var manifestResourceName = item.GetMetadataValue("ManifestResourceName");
                                    var logicalName = item.GetMetadataValue("LogicalName");
                                    if (!info.EmbeddedResources.TryGetValue(relative, out var baseNames))
                                    {
                                        info.EmbeddedResources.Add(relative, baseNames = new(StringComparer.OrdinalIgnoreCase));
                                    }

                                    baseNames.Add(ResxImpact.BaseName(
                                        project.DirectoryPath,
                                        fullItemPath,
                                        rootNamespace,
                                        manifestResourceName,
                                        logicalName,
                                        item.GetMetadataValue("Link"),
                                        item.GetMetadataValue("WithCulture"),
                                        item.GetMetadataValue("Culture")));

                                    // The SDK names a .resx that sits beside a same-named .cs after the first class in that file. It decides
                                    // so when building, not when evaluating, so both names are kept.
                                    if (string.IsNullOrWhiteSpace(manifestResourceName) && string.IsNullOrWhiteSpace(logicalName))
                                    {
                                        if (ResxImpact.DependentTypeName(fullItemPath, item.GetMetadataValue("DependentUpon"),
                                                IsTrue("EmbeddedResourceUseDependentUponConvention"), out var dependentSource, out var dependentDigest) is { } dependentName)
                                        {
                                            baseNames.Add(dependentName);
                                        }

                                        if (dependentSource != null)
                                        {
                                            // The name comes from the C# file's contents, which the graph cache must watch.
                                            var naming = Relative(dependentSource);
                                            info.NamingInputs.Add(naming);
                                            // A file read twice with different contents, or not read, gets a digest no file has.
                                            info.NamingDigests[naming] = dependentDigest == null ||
                                                info.NamingDigests.TryGetValue(naming, out var seen) && seen != dependentDigest ? "" : dependentDigest;
                                        }
                                    }
                                }
                                else if (fullItemPath.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
                                {
                                    info.NonEmbeddedResx.Add(relative);
                                }
                            }
                            else if (IsCopied(item.ItemType, item.GetMetadataValue("CopyToOutputDirectory"), item.GetMetadataValue("CopyToPublishDirectory")))
                            {
                                info.RuntimeInputs.Add(relative);
                                if (fullItemPath.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
                                {
                                    info.NonEmbeddedResx.Add(relative);
                                }
                            }
                        }
                    }
                }

                // Track .editorconfig files along the directory chain up to the repository root as compile-time analyzer inputs.
                var repoRootFull = Path.GetFullPath(repository.Root);
                for (var dir = Path.GetFullPath(project.DirectoryPath); dir != null; dir = Path.GetDirectoryName(dir))
                {
                    if (!dir.StartsWith(repoRootFull, Repository.PathComparison))
                    {
                        break;
                    }

                    var editorConfig = Path.Combine(dir, ".editorconfig");
                    if (File.Exists(editorConfig))
                    {
                        var relConfig = Relative(editorConfig);
                        info.Inputs.Add(relConfig);
                        info.AnalyzerInputs.Add(relConfig);
                        info.AnalyzerConfigs.Add(relConfig);
                    }

                    if (Repository.PathsComparer.Equals(dir, repoRootFull))
                    {
                        break;
                    }
                }

                bool IsTrue(string name) => project.GetPropertyValue(name).Equals("true", StringComparison.OrdinalIgnoreCase);
                string Relative(string file) => Path.GetRelativePath(repository.Root, file).Replace(Path.DirectorySeparatorChar, '/');
            }
        }, collection => collection.Dispose());
    }
}
