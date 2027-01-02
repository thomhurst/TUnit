using System.Diagnostics;

namespace TUnit.ImpactAnalysis;

internal sealed record Repository(string Root, string[] Projects, string[] Changes)
{
    internal static CancellationToken Token { get; set; }

    internal static async Task WaitAsync(Process process, CancellationToken token)
    {
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    public static StringComparison PathComparison { get; } = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static StringComparer PathsComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    public string[] Files { get; init; } = [];
    public string MergeBase { get; init; } = "";

    public static async Task<Repository> ReadAsync(string baseline, string directory = ".")
    {
        var output = await GitAsync(directory, "rev-parse", "--show-toplevel");
        var root = output.EndsWith('\n') ? output[..^1] : output;
        if (OperatingSystem.IsWindows() && root.EndsWith('\r'))
        {
            root = root[..^1];
        }

        var commit = (await GitAsync(root, "rev-parse", "--verify", "--end-of-options", baseline + "^{commit}")).Trim();
        var mergeBase = (await GitAsync(root, "merge-base", commit, "HEAD")).Trim();

        // Disable rename detection so both the old and new owners are considered.
        var diff = await GitAsync(root, "diff", "--no-renames", "--name-only", "-z", mergeBase, "--");
        var untracked = await GitAsync(root, "ls-files", "--others", "--exclude-standard", "-z");
        var tracked = await GitAsync(root, "ls-files", "--cached", "-z");
        // The index still lists a file that was deleted without staging. Leave it out: the project graph cache compares this list to
        // decide whether a project has the same files.
        var deleted = await GitAsync(root, "ls-files", "--deleted", "-z");
        var files = Paths(tracked + untracked).Except(Paths(deleted), StringComparer.Ordinal).ToArray();
        var projects = files
            .Where(IsProject)
            .Where(path => File.Exists(Path.Combine(root, path)))
            .ToArray();
        if (projects.Length == 0)
        {
            throw new InvalidOperationException("No .NET projects found in the working tree.");
        }

        return new Repository(root, projects, Paths(diff + untracked).ToArray()) { MergeBase = mergeBase, Files = files };
    }

    private static IEnumerable<string> Paths(string output) =>
        output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    internal static bool IsProject(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj";

    internal static async Task<string> GitAsync(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await WaitAsync(process, Token);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {args[0]} exited {process.ExitCode}. {await error}");
        }

        return await output;
    }
}
