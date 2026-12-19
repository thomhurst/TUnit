#if NET
using System.Text.Json.Serialization;

namespace TUnit.Engine.ImpactData;

internal sealed record ImpactTest(string Id, string Class, string Method, Dictionary<string, List<string>> Links);

internal sealed record ImpactManifest(string Assembly, ImpactTest[] Tests, [property: JsonRequired] int Version = 1, string? Framework = null);

internal sealed record ImpactOutcome(string Id, bool Failed, bool Excluded, double Milliseconds, bool Skipped = false);

// Methods holds the IDs that the record command assigned while it instrumented the binaries.
// Shared holds the IDs of methods that ran in a hook shared by several tests, or outside any test.
internal sealed record ImpactRecording(int Version, int ProcessId, string Assembly, bool Complete, Dictionary<string, string[]> Hits,
    Dictionary<string, int[]> Methods, int[] Shared, string[] Skipped)
{
    internal const int CurrentVersion = 3;
}

internal sealed record ImpactReceipt(string Assembly, ImpactOutcome[] Outcomes, bool Complete, string? Framework);

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ImpactManifest))]
[JsonSerializable(typeof(ImpactReceipt))]
[JsonSerializable(typeof(ImpactRecording))]
[JsonSerializable(typeof(Dictionary<string, string[]>))]
[JsonSerializable(typeof(string[]))]
internal partial class ImpactJson : JsonSerializerContext;
#endif
