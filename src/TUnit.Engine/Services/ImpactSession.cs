#if NET
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Testing.Platform.CommandLine;
using TUnit.Core;
using TUnit.Engine.ImpactData;

namespace TUnit.Engine.Services;

internal sealed class ImpactSession : IDisposable
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>? _hits;
    private readonly ConcurrentDictionary<string, string>? _parents;
    private readonly string? _record = Environment.GetEnvironmentVariable("TUNIT_IMPACT_RECORD");
    private readonly ActivityListener? _listener;
    private readonly string? _shadow = Environment.GetEnvironmentVariable("TUNIT_IMPACT_SHADOW");
    private readonly ConcurrentQueue<ImpactOutcome>? _outcomes;
    private HashSet<string>? _excluded;

    internal ImpactSession()
    {
        if (_shadow != null)
        {
            _outcomes = new();
        }

        if (_record == null)
        {
            return;
        }

        // The record command injects calls only into private copies of application binaries.
        _hits = new();
        _parents = new();
        AppContext.SetData("TUnit.Impact.Hit", (Action<string>)Hit);
        TraceRegistry.ImpactService = Observe;
        _listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                foreach (var key in TraceRegistry.ImpactTags)
                {
                    if (activity.GetTagItem(key) is string service)
                    {
                        Observe(activity.TraceId.ToString(), service);
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    private void Observe(string traceId, string service)
    {
        foreach (var id in TraceRegistry.TestsForTrace(traceId))
        {
            Add(id, "service:" + service);
        }
    }

    private void Hit(string method)
    {
        if (TestContext.Current?.Metadata.TestDetails is { } test)
        {
            Add(test.TestId, method);
        }
    }

    // Reflection uses an empty namespace where Roslyn emits its display placeholder.
    // Keep this normalization local to Impact so platform UIDs remain unchanged.
    internal static string NormalizeId(string id) =>
        id.StartsWith("<global namespace>.", StringComparison.Ordinal) ? id["<global namespace>".Length..] : id;

    private void Add(string id, string key) =>
        _hits!.GetOrAdd(NormalizeId(id), static _ => new ConcurrentDictionary<string, byte>()).TryAdd(key, 0);

    internal async ValueTask PrepareAsync(ICommandLineOptions options, IReadOnlyCollection<AbstractExecutableTest> tests,
        CancellationToken token)
    {
        var directory = Environment.GetEnvironmentVariable("TUNIT_IMPACT_MANIFEST");
        var exclusions = Environment.GetEnvironmentVariable("TUNIT_IMPACT_EXCLUSIONS");
        var native = options.TryGetOptionArgumentList("impact", out _);
        if (directory == null && !native && exclusions == null)
        {
            return;
        }

        var temporary = native ? Directory.CreateTempSubdirectory("tunit-impact-") : null;
        try
        {
            if (temporary != null)
            {
                directory = temporary.FullName;
            }

            if (directory != null)
            {
                var manifest = new ImpactManifest(Assembly.GetEntryAssembly()?.GetName().Name ?? "",
                    tests.Select(t =>
                    {
                        var d = t.Context.Metadata.TestDetails;
                        var links = d.CustomPropertiesIfCreated?.Where(p => p.Key.StartsWith("TUnit.Impact.", StringComparison.Ordinal))
                            .ToDictionary(p => p.Key.Substring("TUnit.Impact.".Length), p => p.Value) ?? [];
                        return new ImpactTest(NormalizeId(d.TestId), d.ClassType.FullName ?? d.ClassType.Name, d.MethodName, links);
                    }).ToArray());
                var file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(manifest, ImpactJson.Default.ImpactManifest), token).ConfigureAwait(false);

                if (native)
                {
                    if (OperatingSystem.IsBrowser())
                    {
                        throw new PlatformNotSupportedException("Impact requires a local .NET SDK.");
                    }

                    var baseline = options.TryGetOptionArgumentList("base", out var values) ? values[0] : "origin/main";
                    var start = new ProcessStartInfo("dotnet")
                    {
                        UseShellExecute = false,
                        ArgumentList = { "tunit", "impact", "select", "--base", baseline, "--manifest", file }
                    };
                    using var process = Process.Start(start)!;
                    try
                    {
                        await process.WaitForExitAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                        }

                        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }

                    if (process.ExitCode != 0)
                    {
                        throw new InvalidOperationException($"dotnet tunit impact select exited {process.ExitCode}. Install the matching TUnit.Cli beta and check the Git baseline.");
                    }

                    exclusions = file + ".excluded";
                }
            }

            if (exclusions != null)
            {
                var data = await File.ReadAllTextAsync(exclusions, token).ConfigureAwait(false);
                _excluded = new HashSet<string>(JsonSerializer.Deserialize(data, ImpactJson.Default.StringArray)!);
            }
        }
        finally
        {
            temporary?.Delete(true);
        }
    }

    internal void IncludePrerequisites(IReadOnlyCollection<AbstractExecutableTest> tests)
    {
        if (_shadow == null || _excluded == null)
        {
            return;
        }

        var queue = new Queue<AbstractExecutableTest>(tests.Where(Include));
        while (queue.TryDequeue(out var test))
        {
            foreach (var dependency in test.Dependencies)
            {
                if (_excluded.Remove(NormalizeId(dependency.Test.Context.Metadata.TestDetails.TestId)))
                {
                    queue.Enqueue(dependency.Test);
                }
            }
        }
    }

    internal bool IsFiltering => _excluded != null && _shadow == null;
    internal bool Include(AbstractExecutableTest test) => !_excluded!.Contains(NormalizeId(test.Context.Metadata.TestDetails.TestId));

    internal void Completed(TestContext context, bool failed)
    {
        if (_parents != null && context.ParentTestId is { } parent)
        {
            _parents[NormalizeId(context.Metadata.TestDetails.TestId)] = NormalizeId(parent);
        }

        if (_outcomes == null)
        {
            return;
        }

        var id = NormalizeId(context.ParentTestId ?? context.Metadata.TestDetails.TestId);
        var elapsed = context.Execution.TestEnd - context.Execution.TestStart;
        _outcomes.Enqueue(new ImpactOutcome(id, failed, _excluded?.Contains(id) == true,
            Math.Max(0, elapsed?.TotalMilliseconds ?? 0)));
    }

    public void Dispose()
    {
        if (_outcomes != null)
        {
            var receipt = new ImpactReceipt(Assembly.GetEntryAssembly()?.GetName().Name ?? "", _outcomes.ToArray());
            File.WriteAllText(Path.Combine(_shadow!, Guid.NewGuid().ToString("N") + ".receipt"),
                JsonSerializer.Serialize(receipt, ImpactJson.Default.ImpactReceipt));
        }

        if (_record != null)
        {
            _listener?.Dispose();
            TraceRegistry.ImpactService = null;
            AppContext.SetData("TUnit.Impact.Hit", null);
            var hits = _hits!.GroupBy(p => _parents!.TryGetValue(p.Key, out var parent) ? parent : p.Key)
                .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Value.Keys).Distinct().Order(StringComparer.Ordinal).ToArray());
            File.WriteAllText(_record, JsonSerializer.Serialize(hits, ImpactJson.Default.DictionaryStringStringArray));
        }
    }
}
#endif
