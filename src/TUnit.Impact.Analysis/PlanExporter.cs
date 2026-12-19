using System.Security.Cryptography;
using System.Text.Json;
using TUnit.Engine.ImpactData;
using TUnit.Engine.Services;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Exports per-project replayable <see cref="ImpactPlan"/> files from a single semantic analysis pass (#8195).
/// </summary>
internal static class PlanExporter
{
    internal sealed record ExportedPlan(
        int Version,
        string Project,
        bool IsTest,
        string? Assembly,
        string? Framework,
        string? Plan,
        string? PlanSha256,
        int TotalTests,
        int SelectedTests,
        bool Empty,
        bool BuildOnly,
        string Reason,
        string[] TargetFrameworks,
        string[] ActiveComponents,
        bool RunAll,
        string Confidence,
        Dictionary<string, string>? Tests);

    internal static async Task<ExportedPlan[]> ExportAsync(
        string exportDirectory,
        ProjectInfo[] scope,
        Selection[] selected,
        Runner runner,
        TestIndex index,
        bool full,
        bool pruneSemantic,
        bool coverage,
        CancellationToken token)
    {
        Directory.CreateDirectory(exportDirectory);
        var testProjects = scope.Where(p => p.IsTest).OrderBy(p => p.Path, StringComparer.Ordinal).ToArray();
        var selectedByPath = selected.ToDictionary(s => s.Project, Repository.PathsComparer);

        // Compute unique file base names per project inside exportDirectory.
        var nameCounts = testProjects
            .GroupBy(p => Path.GetFileNameWithoutExtension(p.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var results = new List<ExportedPlan>();
        foreach (var project in testProjects)
        {
            token.ThrowIfCancellationRequested();
            var selection = selectedByPath.GetValueOrDefault(project.Path);
            var hasPerTestSelection = runner.Included.TryGetValue(project.Path, out var included);
            var hasExcluded = runner.Excluded.TryGetValue(project.Path, out var excludedAll);
            var isUnselected = selection == null;
            var isVerifiedEmpty = isUnselected || selection!.BuildOnly || (hasPerTestSelection && included!.Count == 0);

            // For projects not selected by the build graph and without a cached manifest, avoid starting their host
            // just to discover tests that will not run (#8195).
            var manifests = await index.LoadManifestsAsync(project, discover: !isUnselected, refresh: false);

            var confidence = selection == null ? "inferred"
                : full || selection.Reason is "Unindexed candidate" or "Unreadable recording" ? "fallback"
                : pruneSemantic || coverage ? "inferred"
                : selection.ComponentOnly ? "declared" : "project";

            if (manifests == null || manifests.Length == 0)
            {
                results.Add(new ExportedPlan(
                    Version: 1,
                    Project: project.Path,
                    IsTest: true,
                    Assembly: project.Assemblies.Count == 1 ? project.Assemblies.First() : null,
                    Framework: project.OutputFrameworks.Count == 1 ? project.OutputFrameworks.Values.First() : null,
                    Plan: null,
                    PlanSha256: null,
                    TotalTests: 0,
                    SelectedTests: 0,
                    Empty: isVerifiedEmpty,
                    BuildOnly: selection?.BuildOnly ?? false,
                    Reason: selection?.Reason ?? "Verified empty (unaffected)",
                    TargetFrameworks: selection?.TargetFrameworks ?? ["*"],
                    ActiveComponents: selection?.ActiveComponents ?? [],
                    RunAll: selection?.RunAll ?? false,
                    Confidence: confidence,
                    Tests: included));
                continue;
            }

            var shortName = Path.GetFileNameWithoutExtension(project.Path);
            var baseFileName = nameCounts[shortName] == 1
                ? shortName
                : project.Path[..^Path.GetExtension(project.Path).Length].Replace('/', '.').Replace('\\', '.');
            var multiTarget = manifests.Length > 1 || project.Outputs.Count > 1;

            foreach (var manifest in manifests.OrderBy(m => m.Framework ?? "", StringComparer.Ordinal).ThenBy(m => m.Assembly, StringComparer.Ordinal))
            {
                var output = ResolveHostOutput(project, manifest);
                var framework = manifest.Framework ?? (output != null ? project.OutputFrameworks.GetValueOrDefault(output) : null);
                var tests = manifest.Tests.Select(t => t.Id).Order(StringComparer.Ordinal).ToArray();
                string[] excluded;
                if (isVerifiedEmpty)
                {
                    excluded = tests;
                }
                else if (hasExcluded)
                {
                    var excludedSet = new HashSet<string>(excludedAll!, StringComparer.Ordinal);
                    excluded = tests.Where(excludedSet.Contains).Order(StringComparer.Ordinal).ToArray();
                }
                else
                {
                    excluded = [];
                }

                var selectedCount = tests.Length - excluded.Length;
                var empty = selectedCount == 0;

                string? planPath = null;
                string? planSha256 = null;
                if (tests.Length > 0 && output != null && File.Exists(output) && !string.IsNullOrEmpty(framework))
                {
                    await using var stream = File.OpenRead(output);
                    var hostHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
                    var plan = new ImpactPlan(1, manifest.Assembly, framework, hostHash, tests, excluded);
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, ImpactPlanJson.Default.ImpactPlan);
                    planSha256 = ImpactPlan.Digest(bytes);

                    var fileName = multiTarget && !string.IsNullOrEmpty(framework)
                        ? $"{baseFileName}.{framework}.json"
                        : $"{baseFileName}.json";
                    planPath = Path.Combine(exportDirectory, fileName);
                    var temp = planPath + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        await File.WriteAllBytesAsync(temp, bytes, token);
                        await CacheFile.PublishAsync(temp, planPath, token);
                    }
                    finally
                    {
                        File.Delete(temp);
                    }
                }

                results.Add(new ExportedPlan(
                    Version: 1,
                    Project: project.Path,
                    IsTest: true,
                    Assembly: manifest.Assembly,
                    Framework: framework,
                    Plan: planPath,
                    PlanSha256: planSha256,
                    TotalTests: tests.Length,
                    SelectedTests: selectedCount,
                    Empty: empty,
                    BuildOnly: selection?.BuildOnly ?? false,
                    Reason: selection?.Reason ?? "Verified empty (unaffected)",
                    TargetFrameworks: framework != null ? [framework] : (selection?.TargetFrameworks ?? ["*"]),
                    ActiveComponents: selection?.ActiveComponents ?? [],
                    RunAll: !empty && !hasExcluded && (selection?.RunAll ?? false),
                    Confidence: confidence,
                    Tests: included));
            }
        }

        return results.ToArray();
    }

    private static string? ResolveHostOutput(ProjectInfo project, ImpactManifest manifest)
    {
        if (project.Outputs.Count == 0)
        {
            return null;
        }

        if (manifest.Framework != null)
        {
            var exact = project.Outputs.FirstOrDefault(o =>
                string.Equals(project.OutputFrameworks.GetValueOrDefault(o), manifest.Framework, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileNameWithoutExtension(o), manifest.Assembly, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }

            var byFramework = project.Outputs.FirstOrDefault(o =>
                string.Equals(project.OutputFrameworks.GetValueOrDefault(o), manifest.Framework, StringComparison.OrdinalIgnoreCase));
            if (byFramework != null)
            {
                return byFramework;
            }
        }

        var byAssembly = project.Outputs.FirstOrDefault(o =>
            string.Equals(Path.GetFileNameWithoutExtension(o), manifest.Assembly, StringComparison.OrdinalIgnoreCase));
        return byAssembly ?? (project.Outputs.Count == 1 ? project.Outputs.First() : null);
    }
}
