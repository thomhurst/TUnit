using System.Collections;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace TUnit.Cli;

// MSBuild turns every environment variable into a property, but a variable can only change
// evaluation where a build file reads it. Hash only the variables that the given build files
// reference, so shell and CI session variables such as PWD, SHLVL or a run ID do not
// invalidate caches. Only the digest may reach disk, since the environment can contain credentials.
internal static partial class EnvironmentDigest
{
    // MSBuild reads this directly, without a property reference, to turn off newer behavior.
    private static readonly string[] EngineVariables = ["MSBUILDDISABLEFEATURESFROMVERSION"];

    // The dotnet host and MSBuildLocator set these for the selected SDK, so they differ between
    // a direct run and a child of dotnet test. The SDK's import paths are hashed already.
    private static readonly HashSet<string> HostVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "DOTNET_HOST_PATH", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath"
    };

    private static readonly ConcurrentDictionary<string, string[]> References = new();

    [GeneratedRegex(@"\$\(\s*([A-Za-z_][A-Za-z0-9_\-]*)|GetEnvironmentVariable\(\s*'([^']+)'")]
    private static partial Regex Reference();

    public static string Compute(IEnumerable<string> buildFiles, IDictionary? environment = null)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var names = new HashSet<string>(EngineVariables, comparer);
        foreach (var file in buildFiles)
        {
            names.UnionWith(ReadReferences(file));
        }

        var entries = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in environment ?? Environment.GetEnvironmentVariables())
        {
            var name = (string)entry.Key;
            if (names.Contains(name) && !HostVariables.Contains(name))
            {
                // Windows variable names are case-insensitive, and a child process can see another casing.
                entries[OperatingSystem.IsWindows() ? name.ToUpperInvariant() : name] = (string?)entry.Value;
            }
        }

        return CacheFile.Digest(string.Join("\0", entries.Select(e => e.Key + "=" + e.Value)));
    }

    private static string[] ReadReferences(string file)
    {
        var path = Path.GetFullPath(file);
        if (!File.Exists(path))
        {
            return [];
        }

        // A long-running watch can see a build file change, so key by write time too.
        return References.GetOrAdd($"{path}|{File.GetLastWriteTimeUtc(path).Ticks}", static key =>
        {
            var text = File.ReadAllText(key[..key.LastIndexOf('|')]);
            return Reference().Matches(text)
                .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                .Distinct(StringComparer.Ordinal).ToArray();
        });
    }
}
