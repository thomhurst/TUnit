#if NET
using System.Text.Json.Serialization;

namespace TUnit.Engine.ImpactData;

internal sealed record ImpactTest(string Id, string Class, string Method, Dictionary<string, List<string>> Links);

internal sealed record ImpactManifest(string Assembly, ImpactTest[] Tests, [property: JsonRequired] int Version = 1);

internal sealed record ImpactOutcome(string Id, bool Failed, bool Excluded, double Milliseconds);
internal sealed record ImpactReceipt(string Assembly, ImpactOutcome[] Outcomes);

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ImpactManifest))]
[JsonSerializable(typeof(ImpactReceipt))]
[JsonSerializable(typeof(Dictionary<string, string[]>))]
[JsonSerializable(typeof(string[]))]
internal partial class ImpactJson : JsonSerializerContext;
#endif
