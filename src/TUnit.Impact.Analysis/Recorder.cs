using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TUnit.Engine.ImpactData;

namespace TUnit.ImpactAnalysis;

internal static class Recorder
{
    // Shared holds the methods that ran in a hook shared by several tests, or outside any test. Skipped tests have no evidence.
    internal sealed record Recording(string Fingerprint, string? Baseline, Dictionary<string, string[]> Hits, bool Complete, string[] Instrumented,
        string? Inputs = null, string[]? Shared = null, string[]? Skipped = null);

    internal static async Task RecordAsync(ProjectInfo test, ProjectInfo[] projects, TestIndex index, string? baseline, string? signingKey = null, bool incremental = false)
    {
        var outputFile = Path.Combine(index.DirectoryFor(test), "observations.bin");
        var previous = await CacheFile.ReadAsync<Recording>(outputFile, TestIndex.Token);
        var complete = true;
        var instrumented = new HashSet<string>(Repository.PathsComparer);
        var byPath = projects.ToDictionary(p => p.Path, Repository.PathsComparer);
        HashSet<string> Required(string output)
        {
            var framework = test.OutputFrameworks.GetValueOrDefault(output, "");
            var required = new HashSet<string>(Repository.PathsComparer);
            var queue = new Queue<ProjectInfo>();
            queue.Enqueue(test);
            while (queue.TryDequeue(out var node))
            {
                // If the exact framework isn't available, overestimate the
                // closure rather than guessing which compatible target won.
                var references = node.FrameworkReferences.GetValueOrDefault(framework) ?? node.RuntimeReferences;
                foreach (var reference in references.Where(required.Add))
                {
                    if (byPath.TryGetValue(reference, out var dependency))
                    {
                        queue.Enqueue(dependency);
                    }
                    else
                    {
                        complete = false;
                    }
                }
            }

            return required;
        }

        var requirements = test.Outputs.ToDictionary(output => output, Required);
        var dependencies = requirements.Values.SelectMany(set => set).ToHashSet(Repository.PathsComparer);
        // Fingerprint the complete build closure, including source generators and
        // non-runtime references. A commit ID alone would invalidate every suite.
        var closure = new HashSet<string>(dependencies, Repository.PathsComparer) { test.Path };
        var pending = new Queue<string>(closure);
        while (pending.TryDequeue(out var item))
        {
            if (!byPath.TryGetValue(item, out var node))
            {
                continue;
            }

            foreach (var reference in node.References.Where(closure.Add))
            {
                pending.Enqueue(reference);
            }
        }

        var inputs = CacheFile.Digest(string.Join("\n", closure.Where(byPath.ContainsKey)
            .Order(StringComparer.Ordinal).Select(path => TestIndex.Fingerprint(byPath[path])))
            + typeof(Recorder).Assembly.ManifestModule.ModuleVersionId);
        if (incremental && complete && baseline != null && previous is { Complete: true } && previous.Inputs == inputs
            && previous.Baseline != null && (previous.Baseline == baseline ||
                (closure.All(byPath.ContainsKey) && dependencies.Count > 0 &&
                 previous.Hits.Values.SelectMany(values => values).All(key => !key.StartsWith("service:", StringComparison.Ordinal)))))
        {
            if (previous.Baseline != baseline)
            {
                await CacheFile.WriteAsync(outputFile, previous with { Baseline = baseline }, TestIndex.Token);
            }

            Console.WriteLine($"Reusing recording for {test.Path}.");
            return;
        }

        // A cancelled refresh cannot leave a previously complete profile authoritative.
        if (previous != null)
        {
            await CacheFile.WriteAsync(outputFile, previous with { Complete = false }, TestIndex.Token);
        }

        await TestIndex.ExecuteAsync(TestIndex.Dotnet("build", Path.GetFullPath(test.Path)));
        var observations = new Dictionary<string, HashSet<string>>();
        if (test.Outputs.Count == 0)
        {
            throw new InvalidDataException($"No target output for {test.Path}.");
        }

        var shared = new HashSet<string>(StringComparer.Ordinal);
        var skipped = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? observedIds = null;
        foreach (var output in test.Outputs)
        {
            TestIndex.Token.ThrowIfCancellationRequested();
            var source = Path.GetDirectoryName(Path.GetFullPath(output))!;
            // Stay beside the output. Tests may look for repository files above their own directory.
            var location = Path.Combine(Path.GetDirectoryName(source) ?? source, "impact-record-" + Guid.NewGuid().ToString("N")[..8]);
            // Keep it private on Unix, like a system temporary directory. On Windows it has the permissions of the build output.
            var copy = OperatingSystem.IsWindows()
                ? Directory.CreateDirectory(location)
                : Directory.CreateDirectory(location, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                foreach (var path in Directory.EnumerateFiles(source, "*", new EnumerationOptions
                         { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    var destination = Path.Combine(copy.FullName, Path.GetRelativePath(source, path));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(path, destination);
                }

                var current = new HashSet<string>(Repository.PathsComparer);
                var methods = new MethodTable();
                foreach (var group in projects.Where(p => !p.IsTest)
                    .SelectMany(p => p.Assemblies.Select(name => (Project: p, Name: name)))
                    .GroupBy(pair => pair.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var assembly = Path.Combine(copy.FullName, Path.GetFileName(group.Key) + ".dll");
                    if (File.Exists(assembly) && group.Key is not ("TUnit.Engine" or "TUnit.Core"))
                    {
                        if (group.Count() == 1 && Instrument(assembly, signingKey, methods))
                        {
                            current.Add(group.First().Project.Path);
                        }
                        else
                        {
                            complete = false;
                        }
                    }
                }

                complete &= requirements[output].IsSubsetOf(current);
                instrumented.UnionWith(requirements[output].Where(current.Contains));
                var directory = copy.CreateSubdirectory(Guid.NewGuid().ToString("N"));
                var start = TestIndex.Dotnet(Path.Combine(copy.FullName, Path.GetFileName(output)));
                start.Environment["TUNIT_IMPACT_RECORD_DIRECTORY"] = directory.FullName;
                var host = 0;
                await TestIndex.ExecuteAsync(start, started: id => host = id);
                var files = directory.GetFiles($"{host}-*.json");
                if (files.Length != 1)
                {
                    throw new InvalidOperationException($"No unique Impact recording from {output}. Use the matching Impact engine.");
                }

                var result = JsonSerializer.Deserialize(await File.ReadAllTextAsync(files[0].FullName, TestIndex.Token),
                    ImpactJson.Default.ImpactRecording);
                if (result is not { Version: ImpactRecording.CurrentVersion } || result.ProcessId != host || !test.Assemblies.Contains(result.Assembly))
                {
                    throw new InvalidDataException($"Unexpected Impact recording from {output}. Use the matching Impact engine.");
                }

                // Child hosts may inherit the environment. Their test IDs have a different
                // scope, so only trace-correlated remote evidence can cross that boundary.
                complete &= result.Complete && directory.GetFiles("*.json").Length == 1;
                shared.UnionWith(result.Shared.Select(methods.Name));
                skipped.UnionWith(result.Skipped);
                var hits = result.Hits;
                foreach (var id in result.Methods.Keys)
                {
                    hits.TryAdd(id, []);
                }

                observedIds ??= hits.Keys.ToHashSet();
                complete &= observedIds.SetEquals(hits.Keys);
                foreach (var (id, keys) in hits)
                {
                    if (!observations.TryGetValue(id, out var values))
                    {
                        observations.Add(id, values = []);
                    }

                    values.UnionWith(keys);
                    values.UnionWith(result.Methods.GetValueOrDefault(id, []).Select(methods.Name));
                }
            }
            finally
            {
                copy.Delete(true);
            }
        }

        var recording = new Recording(TestIndex.Fingerprint(test), baseline,
            observations.ToDictionary(p => p.Key, p => p.Value.ToArray()), complete, instrumented.ToArray(), inputs,
            shared.ToArray(), skipped.ToArray());
        await CacheFile.WriteAsync(outputFile, recording, TestIndex.Token);
        if (!complete)
        {
            Console.Error.WriteLine("Partial recording. Observations can only add tests.");
        }
        Console.WriteLine($"Recorded dependencies for {observations.Count} tests in {test.Path}.");
    }

    // Method names stay in this process. Embedding one string per method could overflow the
    // user string heap of a large assembly, so instrumented code reports an ID instead.
    internal sealed class MethodTable
    {
        private readonly Dictionary<string, int> _ids = [];
        private readonly List<string> _names = [];

        internal int Id(string name)
        {
            if (!_ids.TryGetValue(name, out var id))
            {
                id = _names.Count;
                _ids.Add(name, id);
                _names.Add(name);
            }

            return id;
        }

        internal string Name(int id) => id >= 0 && id < _names.Count
            ? _names[id]
            : throw new InvalidDataException($"Unknown method ID {id} in the Impact recording.");
    }

    // A string token has 24 bits for the heap offset.
    private const int MaxUserStringHeapSize = 0x1000000;

    // Only rewrite disposable copies. A null callback during module initialization
    // must be harmless, before the test engine starts or after it has shut down.
    internal static bool Instrument(string path, string? signingKey, MethodTable methods)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
        if (module.Assembly.Name.HasPublicKey && signingKey == null || !module.Attributes.HasFlag(ModuleAttributes.ILOnly))
        {
            Console.Error.WriteLine($"Skipping signed or native image {module.Name}.");
            return false;
        }

        var (get, action, invoke) = HitReferences(module);
        var stateMachines = new Dictionary<string, string>();
        foreach (var owner in module.GetTypes().SelectMany(t => t.Methods))
        {
            foreach (var attribute in owner.CustomAttributes.Where(a => a.AttributeType.Name is
                         "AsyncStateMachineAttribute" or "IteratorStateMachineAttribute" or "AsyncIteratorStateMachineAttribute"))
            {
                if (attribute.ConstructorArguments.FirstOrDefault().Value is TypeReference state)
                {
                    stateMachines[state.FullName] = MethodName(owner);
                }
            }
        }

        foreach (var type in module.GetTypes())
        {
            foreach (var method in type.Methods.Where(m => m.HasBody && m.Body.Instructions.Count > 0))
            {
                var il = method.Body.GetILProcessor();
                var first = method.Body.Instructions[0];
                var hit = il.Create(OpCodes.Ldc_I4, methods.Id(stateMachines.GetValueOrDefault(type.FullName) ?? MethodName(method)));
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

        var writer = new WriterParameters();
        var publicKey = module.Assembly.Name.PublicKey;
        if (module.Assembly.Name.HasPublicKey)
        {
            writer.StrongNameKeyBlob = File.ReadAllBytes(signingKey!);
        }

        using var rewritten = new MemoryStream();
        module.Write(rewritten, writer);
        if (!publicKey.SequenceEqual(module.Assembly.Name.PublicKey))
        {
            Console.Error.WriteLine($"Signing key mismatch for {module.Name}. Keeping the original assembly.");
            return false;
        }

        // Cecil rebuilds the heap and does not check its limit. Beyond it, tokens wrap and the
        // application's own literals change, so never run such a copy.
        rewritten.Position = 0;
        using (var image = new PEReader(rewritten, PEStreamOptions.LeaveOpen))
        {
            if (System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(image).GetHeapSize(HeapIndex.UserString) > MaxUserStringHeapSize)
            {
                Console.Error.WriteLine($"Skipping {module.Name}. Its string literals leave no room for instrumentation.");
                return false;
            }
        }

        File.WriteAllBytes(path, rewritten.ToArray());
        return true;
    }

    // Resolve the callback types through the module's own core library. Importing them from
    // this process would reference the worker's System.Private.CoreLib, which an application
    // that targets an older runtime or .NET Framework cannot load.
    internal static (MethodReference Get, TypeReference Action, MethodReference Invoke) HitReferences(ModuleDefinition module)
    {
        var types = module.TypeSystem;
        var appContext = new TypeReference("System", "AppContext", module, types.CoreLibrary);
        var get = new MethodReference("GetData", types.Object, appContext);
        get.Parameters.Add(new ParameterDefinition(types.String));
        var open = new TypeReference("System", "Action`1", module, types.CoreLibrary);
        open.GenericParameters.Add(new GenericParameter("T", open));
        var action = new GenericInstanceType(open);
        action.GenericArguments.Add(types.Int32);
        var invoke = new MethodReference("Invoke", types.Void, action) { HasThis = true };
        invoke.Parameters.Add(new ParameterDefinition(open.GenericParameters[0]));
        return (module.ImportReference(get), module.ImportReference(action), module.ImportReference(invoke));
    }

    private static string MethodName(MethodDefinition method)
    {
        var type = method.DeclaringType;
        var name = method.Name;
        if (name.StartsWith('<') && name.IndexOf('>') is > 1 and var end)
        {
            name = name[1..end];
            while (type.Name.StartsWith('<') && type.DeclaringType != null)
            {
                type = type.DeclaringType;
            }
        }

        return type.FullName.Replace('/', '.') + "::" + SourceImpact.MemberName(name);
    }
}
