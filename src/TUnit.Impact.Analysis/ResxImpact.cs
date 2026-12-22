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
    /// <c>.resx</c> file, matching MSBuild's <c>CreateCSharpManifestResourceName</c> rules for a file that depends on no C# file
    /// (see <see cref="DependentTypeName"/>).
    /// </summary>
    /// <param name="withCulture">The item's <c>WithCulture</c> metadata: <c>false</c> marks a culture-looking suffix as part of a neutral name.</param>
    /// <param name="culture">The item's <c>Culture</c> metadata: when set, only that culture's suffix is removed.</param>
    internal static string BaseName(string projectDirectory, string fullPath, string? rootNamespace,
        string? manifestResourceName, string? logicalName, string? link, string? withCulture = null, string? culture = null)
    {
        var neutral = string.Equals(withCulture?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        var explicitCulture = string.IsNullOrWhiteSpace(culture) ? null : culture.Trim();
        string Strip(string name) => neutral ? name : explicitCulture != null ? RemoveCulture(name, explicitCulture) : StripCulture(name);

        if (!string.IsNullOrWhiteSpace(logicalName))
        {
            var logical = logicalName.Trim();
            if (logical.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                logical = logical[..^".resources".Length];
            }

            return Strip(logical);
        }

        if (!string.IsNullOrWhiteSpace(manifestResourceName))
        {
            return Strip(manifestResourceName.Trim());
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
        file = Strip(file);

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(rootNamespace))
        {
            parts.Add(rootNamespace.Trim());
        }

        if (dir.Length > 0)
        {
            // MSBuild turns each directory into a valid identifier (My-Folder becomes My_Folder, 1st becomes _1st).
            parts.Add(EverettIdentifier(dir));
        }

        parts.Add(file);
        return string.Join(".", parts);
    }

    /// <summary>
    /// The base name that MSBuild's <c>CreateCSharpManifestResourceName</c> gives a <c>.resx</c> file that depends on a C# file: the
    /// namespace and name of the first class that file declares. The C# file is <paramref name="dependentUpon"/>, or, when
    /// <paramref name="useConvention"/> is set (the SDK's <c>EmbeddedResourceUseDependentUponConvention</c>), a same-named
    /// <c>.cs</c> file beside the <c>.resx</c> (<c>Labels.fr.resx</c> depends on <c>Labels.cs</c>). <c>null</c> without such a
    /// file or class, where MSBuild uses the path-derived name.
    /// </summary>
    internal static string? DependentTypeName(string resxFullPath, string? dependentUpon, bool useConvention) =>
        DependentTypeName(resxFullPath, dependentUpon, useConvention, out _, out _);

    /// <inheritdoc cref="DependentTypeName(string, string?, bool)"/>
    internal static string? DependentTypeName(string resxFullPath, string? dependentUpon, bool useConvention, out string? sourcePath) =>
        DependentTypeName(resxFullPath, dependentUpon, useConvention, out sourcePath, out _);

    /// <inheritdoc cref="DependentTypeName(string, string?, bool)"/>
    /// <param name="sourcePath">The existing C# file the name was read from, or <c>null</c>.</param>
    /// <param name="sourceDigest">The SHA-256 of the bytes the name was read from, or <c>null</c> when they could not be read.</param>
    internal static string? DependentTypeName(string resxFullPath, string? dependentUpon, bool useConvention, out string? sourcePath,
        out string? sourceDigest)
    {
        sourcePath = null;
        sourceDigest = null;
        string source;
        var directory = Path.GetDirectoryName(resxFullPath) ?? "";
        if (!string.IsNullOrWhiteSpace(dependentUpon))
        {
            source = Path.GetFullPath(dependentUpon.Trim(), directory);
        }
        else if (useConvention)
        {
            var file = Path.GetFileNameWithoutExtension(resxFullPath);
            source = Path.Combine(directory, StripCulture(file) + ".cs");
        }
        else
        {
            return null;
        }

        if (!source.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
        {
            return null;
        }

        sourcePath = source;
        string text;
        try
        {
            // Hash the bytes that are parsed, so the digest describes exactly the text that decided the name.
            var bytes = File.ReadAllBytes(source);
            sourceDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return FirstClassName(text);
    }

    /// <summary>
    /// The namespace-qualified name of the first class a C# file declares, as MSBuild finds it, or <c>null</c>. MSBuild reads tokens
    /// without evaluating <c>#if</c>, so a class in an inactive branch counts, and it counts a <c>record</c> (a record class) but
    /// not a <c>record struct</c>.
    /// </summary>
    internal static string? FirstClassName(string text)
    {
        // Blank every directive line so that the code of all branches parses, as MSBuild's tokenizer sees it.
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith('#'))
            {
                lines[i] = "";
            }
        }

        var root = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(string.Join('\n', lines)).GetRoot();
        var first = root.DescendantNodes(node => node is Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax or
                Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax)
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>()
            .FirstOrDefault(type => type is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax ||
                type is Microsoft.CodeAnalysis.CSharp.Syntax.RecordDeclarationSyntax record &&
                record.ClassOrStructKeyword.RawKind != (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.StructKeyword);
        if (first == null)
        {
            return null;
        }

        var parts = new List<string> { first.Identifier.ValueText };
        foreach (var ns in first.Ancestors().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax>())
        {
            parts.Insert(0, ns.Name.ToString().Replace(" ", "", StringComparison.Ordinal));
        }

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

    /// <summary>Removes the last <c>.culture</c> segment, as MSBuild does for an item with explicit <c>Culture</c> metadata.</summary>
    private static string RemoveCulture(string name, string culture)
    {
        var suffix = "." + culture;
        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return name[..^suffix.Length];
        }

        var index = name.LastIndexOf(suffix + ".", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? name : name.Remove(index, suffix.Length);
    }

    /// <summary>
    /// A resource directory as MSBuild's <c>CreateManifestResourceName.MakeValidEverettIdentifier</c> writes it into a manifest
    /// name: each <c>/</c>- or <c>.</c>-separated segment becomes a valid identifier, a lone <c>_</c> becomes <c>__</c>, and the
    /// segments are joined with dots.
    /// </summary>
    internal static string EverettIdentifier(string directory)
    {
        var builder = new System.Text.StringBuilder(directory.Length + 4);
        var folders = directory.Split('/', '\\');
        for (var f = 0; f < folders.Length; f++)
        {
            if (f > 0)
            {
                builder.Append('.');
            }

            var folderStart = builder.Length;
            var segments = folders[f].Split('.');
            for (var i = 0; i < segments.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append('.');
                }

                var segment = segments[i];
                if (segment.Length == 0)
                {
                    continue;
                }

                if (IsIdentifierStart(segment[0]))
                {
                    builder.Append(segment[0]);
                }
                else
                {
                    builder.Append('_');
                    if (IsIdentifierPart(segment[0]))
                    {
                        builder.Append(segment[0]);
                    }
                }

                for (var c = 1; c < segment.Length; c++)
                {
                    builder.Append(IsIdentifierPart(segment[c]) ? segment[c] : '_');
                }
            }

            if (builder.Length - folderStart == 1 && builder[folderStart] == '_')
            {
                builder.Append('_');
            }
        }

        return builder.ToString();

        // MSBuild's IsValidEverettIdFirstChar and IsValidEverettIdChar.
        static bool IsIdentifierStart(char c) => char.IsLetter(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.ConnectorPunctuation;

        static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is
            UnicodeCategory.ConnectorPunctuation or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark;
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

        // A name can omit leading namespaces, such as the simple type name a localizer records. A nested type's resources
        // are named after Type.FullName, which joins it to its containing type with '+'.
        static bool BaseMatches(string a, string b) =>
            a == "*" || b == "*" ||
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
            EndsWithPart(b, a) || EndsWithPart(a, b);

        static bool EndsWithPart(string name, string part) =>
            name.Length > part.Length && name.EndsWith(part, StringComparison.OrdinalIgnoreCase) &&
            name[name.Length - part.Length - 1] is '.' or '+';
    }
}
