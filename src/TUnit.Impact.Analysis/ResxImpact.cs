using System.Globalization;
using System.Xml.Linq;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Compares <c>.resx</c> embedded resource files by entry name and value, and maps culture-specific
/// resource paths (such as <c>Messages.fr.resx</c>) to their neutral manifest resource base name.
/// </summary>
internal static class ResxImpact
{
    private static readonly Lazy<HashSet<string>> KnownCultures = new(() =>
        CultureInfo.GetCultures(CultureTypes.AllCultures)
            .Select(c => c.Name)
            .Where(name => name.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Computes the neutral resource base name (e.g. <c>Lib.Messages</c>) for an <c>EmbeddedResource</c>
    /// <c>.resx</c> file, matching MSBuild's <c>CreateCSharpManifestResourceName</c> rules.
    /// </summary>
    internal static string BaseName(string projectDirectory, string fullPath, string? rootNamespace,
        string? manifestResourceName, string? logicalName, string? link)
    {
        if (!string.IsNullOrWhiteSpace(logicalName))
        {
            return StripResourcesAndCulture(logicalName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(manifestResourceName))
        {
            return StripCulture(manifestResourceName.Trim());
        }

        var relative = !string.IsNullOrWhiteSpace(link)
            ? link.Replace('\\', '/')
            : Path.GetRelativePath(projectDirectory, fullPath).Replace('\\', '/');
        while (relative.StartsWith("../", StringComparison.Ordinal))
        {
            relative = relative[3..];
        }

        if (relative.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
        {
            relative = relative[..^5];
        }

        var slash = relative.LastIndexOf('/');
        var dir = slash >= 0 ? relative[..slash] : "";
        var file = slash >= 0 ? relative[(slash + 1)..] : relative;
        file = StripCulture(file);

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(rootNamespace))
        {
            parts.Add(rootNamespace.Trim());
        }

        if (dir.Length > 0)
        {
            parts.Add(dir.Replace('/', '.'));
        }

        parts.Add(file);
        return string.Join(".", parts);
    }

    internal static string StripCulture(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1)
        {
            return name;
        }

        var suffix = name[(dot + 1)..];
        return KnownCultures.Value.Contains(suffix) ? name[..dot] : name;
    }

    private static string StripResourcesAndCulture(string name)
    {
        if (name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^".resources".Length];
        }

        return StripCulture(name);
    }

    /// <summary>
    /// Diffs two <c>.resx</c> XML documents by <c>&lt;data&gt;</c> entry name, ignoring comments and entry ordering.
    /// Returns the set of added, removed, or value-changed keys, or <c>null</c> (with reason) if either version
    /// cannot be parsed cleanly.
    /// </summary>
    internal static HashSet<string>? Diff(string? before, string? after, out string? reason)
    {
        reason = null;
        if (!TryParse(before, out var oldEntries, out var oldHeaders, out reason) ||
            !TryParse(after, out var newEntries, out var newHeaders, out reason))
        {
            return null;
        }

        // If non-comment assembly aliases changed in ways that could affect deserialized types, fall back to opaque.
        if (!oldHeaders.SetEquals(newHeaders))
        {
            reason = "a .resx assembly or header changed";
            return null;
        }

        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in oldEntries)
        {
            if (!newEntries.TryGetValue(name, out var current) || current != value)
            {
                changed.Add(name);
            }
        }

        foreach (var name in newEntries.Keys)
        {
            if (!oldEntries.ContainsKey(name))
            {
                changed.Add(name);
            }
        }

        return changed;
    }

    private static bool TryParse(string? content, out Dictionary<string, (string Value, string Type, string MimeType)> entries,
        out HashSet<string> assemblies, out string? reason)
    {
        entries = new Dictionary<string, (string, string, string)>(StringComparer.Ordinal);
        assemblies = new HashSet<string>(StringComparer.Ordinal);
        reason = null;
        if (string.IsNullOrWhiteSpace(content))
        {
            return true;
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
        }
        catch (Exception error)
        {
            reason = "invalid .resx XML: " + error.Message;
            return false;
        }

        if (document.Root is not { Name.LocalName: "root" } root)
        {
            reason = "unexpected .resx root element";
            return false;
        }

        foreach (var element in root.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "data":
                    var name = element.Attribute("name")?.Value;
                    if (string.IsNullOrEmpty(name))
                    {
                        reason = "a .resx <data> entry has no name";
                        return false;
                    }

                    var value = element.Element("value")?.Value ?? "";
                    var type = element.Attribute("type")?.Value ?? "";
                    var mimeType = element.Attribute("mimetype")?.Value ?? "";
                    if (!entries.TryAdd(name, (value, type, mimeType)))
                    {
                        reason = $"duplicate .resx entry '{name}'";
                        return false;
                    }

                    break;
                case "assembly":
                    assemblies.Add((element.Attribute("alias")?.Value ?? "") + "=" + (element.Attribute("name")?.Value ?? ""));
                    break;
                case "resheader" or "schema" or "metadata":
                    // Schema, resheader and designer metadata do not change runtime resource values.
                    break;
                default:
                    reason = $"unsupported .resx element <{element.Name.LocalName}>";
                    return false;
            }
        }

        return true;
    }

    /// <summary>Whether a recorded resource read matches a changed resource entry.</summary>
    internal static bool Matches(string read, string changed)
    {
        var readSep = read.IndexOf("::", StringComparison.Ordinal);
        var changedSep = changed.IndexOf("::", StringComparison.Ordinal);
        if (readSep < 0 || changedSep < 0)
        {
            return true;
        }

        var readBase = read[..readSep];
        var readKey = read[(readSep + 2)..];
        var changedBase = changed[..changedSep];
        var changedKey = changed[(changedSep + 2)..];

        if (!KeyMatches(readKey, changedKey))
        {
            return false;
        }

        return BaseMatches(readBase, changedBase);

        static bool KeyMatches(string a, string b) =>
            a == "*" || b == "*" || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static bool BaseMatches(string a, string b) =>
            a == "*" || b == "*" ||
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
            b.EndsWith("." + a, StringComparison.OrdinalIgnoreCase) ||
            a.EndsWith("." + b, StringComparison.OrdinalIgnoreCase);
    }
}
