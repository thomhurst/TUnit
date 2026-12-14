#if NET
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TUnit.Engine.Services;

internal sealed record ImpactPlan(int Version, string Assembly, string Framework, string HostSha256,
    string[] Tests, string[] Excluded)
{
    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification =
        "For bundled assemblies Location is empty. Hash the executable in that case.")]
    internal static async Task<ImpactPlan> CreateAsync(string? framework, IEnumerable<string> ids,
        IEnumerable<string> excluded, CancellationToken token)
    {
        var entry = System.Reflection.Assembly.GetEntryAssembly();
        var name = entry?.GetName().Name;
        var path = entry?.Location;
        if (string.IsNullOrEmpty(path))
        {
            path = Environment.ProcessPath;
        }

        var tests = ids.Order(StringComparer.Ordinal).ToArray();
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(framework) || tests.Length == 0)
        {
            throw new InvalidDataException("Missing Impact host identity or empty discovery.");
        }

        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return new ImpactPlan(1, name, framework, Convert.ToHexString(hash), tests,
            excluded.Order(StringComparer.Ordinal).ToArray());
    }

    internal async Task<(HashSet<string> Excluded, string Digest)> ReadAsync(string path, CancellationToken token)
    {
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        var plan = JsonSerializer.Deserialize(bytes, ImpactPlanJson.Default.ImpactPlan);
        if (plan == null || plan.Version != Version || plan.Assembly != Assembly || plan.Framework != Framework ||
            plan.HostSha256 != HostSha256 || plan.Tests == null || !Tests.SequenceEqual(plan.Tests) ||
            plan.Excluded == null || plan.Excluded.Except(Tests).Any())
        {
            throw new InvalidDataException("Incompatible Impact plan, host or test inventory.");
        }

        return (new HashSet<string>(plan.Excluded), Digest(bytes));
    }

    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

[JsonSerializable(typeof(ImpactPlan))]
internal partial class ImpactPlanJson : JsonSerializerContext;
#endif
