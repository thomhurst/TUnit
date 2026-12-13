using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TUnit.Engine.ImpactData;

namespace TUnit.Cli;

internal static class Recorder
{
    internal sealed record Recording(string Fingerprint, string? Baseline, Dictionary<string, string[]> Hits);

    internal static async Task RecordAsync(ProjectInfo test, ProjectInfo[] projects, TestIndex index, string? baseline)
    {
        await TestIndex.ExecuteAsync(TestIndex.Dotnet("build", Path.GetFullPath(test.Path)));
        var observations = new Dictionary<string, HashSet<string>>();
        if (test.Outputs.Count == 0)
        {
            throw new InvalidDataException($"No target output for {test.Path}.");
        }

        foreach (var output in test.Outputs)
        {
            var copy = Directory.CreateTempSubdirectory("impact-record-");
            try
            {
                var source = Path.GetDirectoryName(output)!;
                foreach (var path in Directory.EnumerateFiles(source, "*", new EnumerationOptions
                         { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    var destination = Path.Combine(copy.FullName, Path.GetRelativePath(source, path));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(path, destination);
                }

                foreach (var project in projects.Where(p => !p.IsTest).DistinctBy(p => p.Assembly))
                {
                    var assembly = Path.Combine(copy.FullName, Path.GetFileName(project.Assembly) + ".dll");
                    if (File.Exists(assembly) && project.Assembly is not ("TUnit.Engine" or "TUnit.Core"))
                    {
                        Instrument(assembly);
                    }
                }

                var file = Path.Combine(copy.FullName, Guid.NewGuid().ToString("N") + ".json");
                var start = TestIndex.Dotnet(Path.Combine(copy.FullName, Path.GetFileName(output)));
                start.Environment["TUNIT_IMPACT_RECORD"] = file;
                await TestIndex.ExecuteAsync(start);
                if (!File.Exists(file))
                {
                    throw new InvalidOperationException($"No Impact recording from {output}. Use an Impact-aware TUnit engine.");
                }

                var hits = JsonSerializer.Deserialize(await File.ReadAllTextAsync(file), ImpactJson.Default.DictionaryStringStringArray)!;
                foreach (var (id, keys) in hits)
                {
                    if (!observations.TryGetValue(id, out var values))
                    {
                        observations.Add(id, values = []);
                    }

                    values.UnionWith(keys);
                }
            }
            finally
            {
                copy.Delete(true);
            }
        }

        await TestIndex.SaveAsync(Path.Combine(index.DirectoryFor(test), "observations.json"), JsonSerializer.Serialize(
            new Recording(TestIndex.Fingerprint(test), baseline, observations.ToDictionary(p => p.Key, p => p.Value.ToArray()))));
        Console.WriteLine($"Recorded dependencies for {observations.Count} tests in {test.Path}.");
    }

    // Only rewrite disposable copies. A null callback during module initialization
    // must be harmless, before the test engine starts or after it has shut down.
    private static void Instrument(string path)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
        if (module.Assembly.Name.HasPublicKey || !module.Attributes.HasFlag(ModuleAttributes.ILOnly))
        {
            Console.Error.WriteLine($"Skipping signed or native image {module.Name}.");
            return;
        }

        var get = module.ImportReference(typeof(AppContext).GetMethod(nameof(AppContext.GetData), [typeof(string)])!);
        var action = module.ImportReference(typeof(Action<string>));
        var invoke = module.ImportReference(typeof(Action<string>).GetMethod(nameof(Action<string>.Invoke))!);
        foreach (var type in module.GetTypes())
        {
            foreach (var method in type.Methods.Where(m => m.HasBody && m.Body.Instructions.Count > 0))
            {
                var il = method.Body.GetILProcessor();
                var first = method.Body.Instructions[0];
                var hit = il.Create(OpCodes.Ldstr, type.FullName.Replace('/', '.') + "::" + method.Name);
                il.InsertBefore(first, il.Create(OpCodes.Ldstr, "TUnit.Impact.Hit"));
                il.InsertBefore(first, il.Create(OpCodes.Call, get));
                il.InsertBefore(first, il.Create(OpCodes.Isinst, action));
                il.InsertBefore(first, il.Create(OpCodes.Dup));
                il.InsertBefore(first, il.Create(OpCodes.Brtrue, hit));
                il.InsertBefore(first, il.Create(OpCodes.Pop));
                il.InsertBefore(first, il.Create(OpCodes.Br, first));
                il.InsertBefore(first, hit);
                il.InsertBefore(first, il.Create(OpCodes.Callvirt, invoke));
            }
        }

        module.Write(path);
    }
}
