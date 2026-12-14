using System.Text.RegularExpressions;

namespace TUnit.ImpactAnalysis;

// Signals only add tests. A removed RPC or route can still appear in the baseline recording.
internal static class ContractSignals
{
    private static readonly Regex Services = new(@"\b(?:service|rpc|package)\s+([\w.]+)", RegexOptions.CultureInvariant);
    private static readonly Regex Routes = new("""(?:^|[{,])\s*["']?(/[^"'\s:]+)["']?\s*:""", RegexOptions.Multiline);
    private static readonly Regex Tables = new(
        """\b(?:table|into|update|from|join)\s+(?:if\s+(?:not\s+)?exists\s+)?[\["`]?([\w.]+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static async Task<HashSet<string>> ReadAsync(Repository repository, bool discoverServices)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in repository.Changes.Where(p => IsContract(p) || discoverServices && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            if (File.Exists(path))
            {
                Add(result, path, await File.ReadAllTextAsync(path, Repository.Token));
            }

            try
            {
                Add(result, path, await Repository.GitAsync(repository.Root, "show", $"{repository.MergeBase}:{path}"));
            }
            catch (InvalidOperationException)
            {
                // A newly added contract has no previous version.
            }
        }

        return result;
    }

    private static bool IsContract(string path) => Path.GetExtension(path).ToLowerInvariant() is ".proto" or ".sql" ||
        (Path.GetExtension(path).ToLowerInvariant() is ".json" or ".yml" or ".yaml" &&
         (path.Contains("openapi", StringComparison.OrdinalIgnoreCase) || path.Contains("swagger", StringComparison.OrdinalIgnoreCase)));

    internal static void Add(HashSet<string> signals, string path, string text)
    {
        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            ServiceDiscovery.AddSignals(signals, text);
            return;
        }

        var pattern = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".proto" => Services,
            ".sql" => Tables,
            _ => Routes
        };
        string? package = null;
        foreach (Match match in pattern.Matches(text))
        {
            var value = match.Groups[1].Value;
            if (match.Value.StartsWith("package", StringComparison.Ordinal))
            {
                package = value;
                continue;
            }

            signals.Add(value);
            if (package != null)
            {
                signals.Add(package + "." + value);
            }
        }
    }
}
