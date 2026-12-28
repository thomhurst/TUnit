#if NET
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TUnit.Engine.ImpactData;

// Shared by the MTP tool, discovery and the private MSBuild worker.
internal sealed record ImpactRequest(string Action, Dictionary<string, string[]> Options, string? Manifest = null)
{
    internal const string SemanticProgress = "Impact semantic analysis:";
    internal string? Value(string name) => Options.GetValueOrDefault(name)?.FirstOrDefault();
    internal bool Has(string name) => Options.ContainsKey(name);

    internal async Task<int> RunAsync(CancellationToken token, Action<string>? log = null, string? worker = null)
    {
        if (OperatingSystem.IsBrowser())
        {
            throw new PlatformNotSupportedException("Impact requires a local .NET SDK.");
        }

        worker ??= Path.Combine(AppContext.BaseDirectory, "TUnit.Impact", "TUnit.Impact.Analysis.dll");
        if (!File.Exists(worker))
        {
            throw new InvalidOperationException("Add the TUnit.Impact NuGet package to the test project and rebuild before using Impact.");
        }

        using var process = Process.Start(new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = log != null,
            ArgumentList = { worker }
        })!;
        var error = log == null ? null : ReadDiagnosticsAsync(process.StandardError, log);
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, this,
                ImpactRequestJson.Default.ImpactRequest, token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (error != null)
        {
            var diagnostic = (await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Impact selection exited {process.ExitCode}. {diagnostic}");
            }

            if (diagnostic.Length > 0)
            {
                log!(diagnostic);
            }
        }

        return process.ExitCode;
    }

    private static async Task<string> ReadDiagnosticsAsync(StreamReader reader, Action<string> log)
    {
        // Forward progress while discovery is running. Keep other diagnostics together
        // so a worker failure still includes its full message in the exception.
        var diagnostics = new System.Text.StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(SemanticProgress, StringComparison.Ordinal))
            {
                log(line);
            }
            else
            {
                diagnostics.AppendLine(line);
            }
        }

        return diagnostics.ToString();
    }
}

[JsonSerializable(typeof(ImpactRequest))]
internal partial class ImpactRequestJson : JsonSerializerContext;
#endif
