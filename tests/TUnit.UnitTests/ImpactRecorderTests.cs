extern alias analysis;

using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using analysis::TUnit.ImpactAnalysis;

namespace TUnit.UnitTests;

public class ImpactRecorderTests
{
    private const string HitKey = "TUnit.Impact.Hit";

    // The string heap of an assembly can address 16 MiB. The method names here need more.
    [Test]
    [NotInParallel(HitKey)]
    public async Task Instrumentation_Of_Many_Long_Method_Names_Keeps_Literals_And_Names()
    {
        const int count = 9_000;
        var type = "Type" + new string('x', 1_000);
        var code = new StringBuilder($"public static class {type} {{");
        for (var i = 0; i < count; i++)
        {
            code.Append($"public static string M{i}() => \"literal-{i}\";\n");
        }

        code.Append("public static async System.Threading.Tasks.Task<string> Later() { await System.Threading.Tasks.Task.Yield(); return \"later\"; }}");
        var directory = Directory.CreateTempSubdirectory("impact-recorder-test-");
        var context = new AssemblyLoadContext(nameof(ImpactRecorderTests), isCollectible: true);
        var previous = AppContext.GetData(HitKey);
        try
        {
            var path = Compile(directory, code.ToString());
            var methods = new Recorder.MethodTable();
            await Assert.That(Recorder.Instrument(path, null, methods)).IsTrue();

            using var stream = new MemoryStream(await File.ReadAllBytesAsync(path));
            var instrumented = context.LoadFromStream(stream).GetType(type, throwOnError: true)!;
            var hits = new List<int>();
            AppContext.SetData(HitKey, (Action<int>)(id =>
            {
                lock (hits)
                {
                    hits.Add(id);
                }
            }));

            foreach (var i in new[] { 0, count / 2, count - 1 })
            {
                hits.Clear();
                await Assert.That(instrumented.GetMethod($"M{i}")!.Invoke(null, null)).IsEqualTo($"literal-{i}");
                await Assert.That(hits.Select(methods.Name)).IsEquivalentTo([$"{type}::M{i}"]);
            }

            hits.Clear();
            await Assert.That(await (Task<string>)instrumented.GetMethod("Later")!.Invoke(null, null)!).IsEqualTo("later");
            await Assert.That(hits.Select(methods.Name).Distinct()).IsEquivalentTo([$"{type}::Later"]);

            // Instrumented code can run before the engine starts and after it stops.
            AppContext.SetData(HitKey, null);
            await Assert.That(instrumented.GetMethod("M1")!.Invoke(null, null)).IsEqualTo("literal-1");
        }
        finally
        {
            AppContext.SetData(HitKey, previous);
            context.Unload();
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Assembly_Without_Room_For_Instrumentation_Is_Left_Unchanged()
    {
        // The second literal starts just below the limit, so one more string pushes it over.
        var code = $"public static class Full {{ public static string A() => \"{new string('a', 8_388_597)}\"; public static string B() => \"last\"; }}";
        var directory = Directory.CreateTempSubdirectory("impact-recorder-test-");
        try
        {
            var path = Compile(directory, code);
            var before = await File.ReadAllBytesAsync(path);
            await Assert.That(Recorder.Instrument(path, null, new Recorder.MethodTable())).IsFalse();
            await Assert.That((await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(before)).IsTrue();
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task Unknown_Method_Id_Is_Rejected()
    {
        var methods = new Recorder.MethodTable();
        var id = methods.Id("Store.Order::Total");
        await Assert.That(methods.Id("Store.Order::Total")).IsEqualTo(id);
        await Assert.That(methods.Name(id)).IsEqualTo("Store.Order::Total");
        await Assert.That(() => methods.Name(id + 1)).Throws<InvalidDataException>();
    }

    private static string Compile(DirectoryInfo directory, string code)
    {
        var path = Path.Combine(directory.FullName, "Large.dll");
        var result = CSharpCompilation.Create("Large", [CSharpSyntaxTree.ParseText(code)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(path);
        return result.Success ? path : throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
    }
}
