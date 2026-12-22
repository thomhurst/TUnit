namespace TUnit.Core.SourceGenerator.Tests;

internal class EntryChunkingTests : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.TestProject",
            "EntryChunkingTests.cs"),
        async generatedFiles =>
        {
            string Source(string name) => generatedFiles.Single(file => file.Contains($"_{name}__TestSource"));

            foreach (var file in generatedFiles)
            {
                await Assert.That(file).DoesNotContain("__classType");
                await Assert.That(file).DoesNotContain("__CreateEntries");
            }

            foreach (var type in new[] { "Task", "ValueTask" })
            {
                var source = Source($"ElevenAsync{type}EntryTests");
                await Assert.That(source).Contains($"__builder.Create{type}(");
                await Assert.That(source).DoesNotContain($"typeof(global::System.Threading.Tasks.{type})");
                await Assert.That(source).DoesNotContain("__FillEntries");
            }

            var driven = Source("ElevenDataDrivenEntryTests");
            await Assert.That(driven).Contains("__FillEntries0(in __builder, entries);");
            await Assert.That(driven).Contains("__FillEntries1(in __builder, entries);");
            await Assert.That(driven).Contains("__FillEntries0(in global::TUnit.Core.TestEntryBuilder<");

            var shared = Source("SharedClassEntryTests");
            await Assert.That(shared).Contains("var __builder = new global::TUnit.Core.TestEntryBuilder<");
            await Assert.That(shared.Split(["createClassDataSources: static () => new global::TUnit.Core.IDataSourceAttribute[]"], StringSplitOptions.None).Length).IsEqualTo(2);
            await Assert.That(shared.Split(["__builder.CreateVoid("], StringSplitOptions.None).Length).IsEqualTo(3);
        });
}
