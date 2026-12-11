using System.Reflection;
using System.Text;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Names this test process in the lines it writes when the run ends. One <c>dotnet test</c>
/// call runs several test processes at once and prints their lines between each other's
/// results, so a line that does not say which project it is from cannot be matched to one
/// (#7915).
/// </summary>
internal static class TestProcessName
{
    private static readonly Lazy<string?> CurrentName = new(
        static () => Format(Assembly.GetEntryAssembly()?.GetName().Name, AppContext.TargetFrameworkName));

    /// <summary>
    /// The test project and its target framework, such as "MyTests, net10.0", or <c>null</c>
    /// when the process has no entry assembly to name.
    /// </summary>
    public static string? Current => CurrentName.Value;

    internal static string? Format(string? assemblyName, string? targetFrameworkName)
    {
        if (string.IsNullOrEmpty(assemblyName))
        {
            return null;
        }

        return GetShortFramework(targetFrameworkName) is { } framework
            ? $"{assemblyName}, {framework}"
            : assemblyName;
    }

    /// <summary>
    /// Appends the name in brackets to the start of a line, before its colon:
    /// "Adaptive parallelism" becomes "Adaptive parallelism (MyTests, net10.0)".
    /// </summary>
    public static StringBuilder AppendTo(StringBuilder text, string? name)
        => name is null ? text : text.Append(" (").Append(name).Append(')');

    // ".NETCoreApp,Version=v10.0" is "net10.0", the name a project file and `dotnet test` use.
    private static string? GetShortFramework(string? targetFrameworkName)
    {
        const string versionMarker = ",Version=v";

        if (targetFrameworkName is null)
        {
            return null;
        }

        var markerIndex = targetFrameworkName.IndexOf(versionMarker, StringComparison.Ordinal);

        if (markerIndex < 0)
        {
            return null;
        }

        var identifier = targetFrameworkName.Substring(0, markerIndex);
        var version = targetFrameworkName.Substring(markerIndex + versionMarker.Length);
        var versionEnd = version.IndexOf(',');

        if (versionEnd >= 0)
        {
            version = version.Substring(0, versionEnd);
        }

        return identifier switch
        {
            ".NETCoreApp" => "net" + version,
            ".NETFramework" => "net" + version.Replace(".", ""),
            ".NETStandard" => "netstandard" + version,
            _ => null,
        };
    }
}
