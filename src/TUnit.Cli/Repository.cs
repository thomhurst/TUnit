using System.Diagnostics;

namespace TUnit.Cli;

internal sealed record Repository(string Root, string[] Projects, string[] Changes)
{
    public static async Task<Repository> ReadAsync(string baseline, string directory = ".")
    {
        var root = (await GitAsync(directory, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n');
        var commit = (await GitAsync(root, "rev-parse", "--verify", "--end-of-options", baseline + "^{commit}")).Trim();
        var mergeBase = (await GitAsync(root, "merge-base", commit, "HEAD")).Trim();

        // Disable rename detection so both the old and new owners are considered.
        var diff = await GitAsync(root, "diff", "--no-renames", "--name-only", "-z", mergeBase, "--");
        var untracked = await GitAsync(root, "ls-files", "--others", "--exclude-standard", "-z");
        var tracked = await GitAsync(root, "ls-files", "--cached", "-z");
        var projects = Paths(tracked + untracked)
            .Where(IsProject)
            .Where(path => File.Exists(Path.Combine(root, path)))
            .ToArray();
        if (projects.Length == 0)
        {
            throw new InvalidOperationException("No .NET projects found in the working tree.");
        }

        return new Repository(root, projects, Paths(diff + untracked).ToArray());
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
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {args[0]} exited {process.ExitCode}. {await error}");
        }

        return await output;
    }
}
