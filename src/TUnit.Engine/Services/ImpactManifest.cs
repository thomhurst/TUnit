#if NET
using System.Text.Json.Serialization;

namespace TUnit.Engine.ImpactData;

internal sealed record ImpactTest(string Id, string Class, string Method, Dictionary<string, List<string>> Links);

internal sealed record ImpactManifest(string Assembly, ImpactTest[] Tests);

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ImpactManifest))]
[JsonSerializable(typeof(Dictionary<string, string[]>))]
[JsonSerializable(typeof(string[]))]
internal partial class ImpactJson : JsonSerializerContext;
#endif
