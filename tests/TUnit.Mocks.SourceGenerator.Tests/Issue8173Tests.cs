using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Tests.Shared;

namespace TUnit.Mocks.SourceGenerator.Tests;

/// <summary>
/// A net9.0 project defines <c>NET9_0_OR_GREATER</c> but resolves the net8.0 TUnit.Mocks asset, which has no
/// <c>RefStructArg&lt;T&gt;</c>, so the referenced TUnit.Mocks decides whether generated code uses it (#8173).
/// Issue8173Tests in TUnit.Mocks.Tests runs mocks generated in a real net9.0 project.
/// </summary>
public class Issue8173Tests : SnapshotTestBase
{
    private const string Consumer = """
        using System;
        using TUnit.Mocks;

        public interface IParser
        {
            int Parse(int offset, ReadOnlySpan<char> text);
            TResult Map<TResult>(ReadOnlySpan<char> text);
            void Consume<T>(T value) where T : allows ref struct;
        }

        public class TestUsage
        {
            public void Run() => Mock.Of<IParser>();
        }
        """;

    // Only what discovery binds against. The real assembly this project loads always has RefStructArg<T>.
    private const string MocksWithoutRefStructArg = """
        namespace TUnit.Mocks
        {
            public class Mock<T> where T : class;

            public static class Mock
            {
                public static Mock<T> Of<T>() where T : class => new();
            }
        }

        """;

    [Test]
    public async Task RefStructArg_Is_Not_Used_When_TUnit_Mocks_Does_Not_Have_It()
    {
        var sources = GenerateAgainst(MocksWithoutRefStructArg);

        await Assert.That(sources.Any(source => source.Contains("class IParserMockImpl"))).IsTrue();
        await Assert.That(sources.Any(source => source.Contains("RefStructArg"))).IsFalse();
    }

    [Test]
    public async Task RefStructArg_Is_Used_When_TUnit_Mocks_Has_It()
    {
        var sources = GenerateAgainst(MocksWithoutRefStructArg + """
            namespace TUnit.Mocks.Arguments
            {
                public readonly struct RefStructArg<T> where T : allows ref struct;
            }
            """);

        await Assert.That(sources.Any(source => source.Contains("RefStructArg<"))).IsTrue();
    }

    private static string[] GenerateAgainst(string mocksSource)
    {
        var mocksFileName = Path.GetFileName(typeof(global::TUnit.Mocks.Mock).Assembly.Location);
        var references = TestHostReferences.CreateReferences(
            path => !string.Equals(Path.GetFileName(path), mocksFileName, StringComparison.OrdinalIgnoreCase));
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var mocks = CSharpCompilation.Create("TUnit.Mocks", [GeneratorTestInput.Parse(mocksSource)], references, options);
        var compilation = CSharpCompilation.Create(
            "TestAssembly", [GeneratorTestInput.Parse(Consumer)], [.. references, mocks.ToMetadataReference()], options);

        var errors = mocks.GetDiagnostics().Concat(compilation.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        return CSharpGeneratorDriver
            .Create([new MockGenerator().AsSourceGenerator()], parseOptions: GeneratorTestInput.ParseOptions)
            .RunGenerators(compilation)
            .GetRunResult()
            .GeneratedTrees
            .Select(tree => tree.GetText().ToString())
            .ToArray();
    }
}
