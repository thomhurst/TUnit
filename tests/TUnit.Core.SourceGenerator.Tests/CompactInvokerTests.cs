using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

/// <summary>
/// Which test methods get a one-line case in the generated <c>__Invoke</c> switch and which need a block.
/// The snapshot harness does not compile the generated code, so this test does: cases without braces share
/// one scope.
/// </summary>
internal class CompactInvokerTests
{
    private const string Source =
        """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using TUnit.Core;

        namespace MyTests;

        public class Awaitable
        {
            public System.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => Task.CompletedTask.GetAwaiter();
        }

        public class Tests
        {
            [Test, Arguments(1)] public void Line_Void(int value) { }
            [Test, Arguments(1)] public Task Line_Task(int value) => Task.CompletedTask;
            [Test, Arguments(1)] public Task<int> Line_TaskOfT(int value) => Task.FromResult(value);
            [Test, Arguments(1)] public ValueTask Line_ValueTask(int value) => default;
            [Test, Arguments(1)] public ValueTask<int> Line_ValueTaskOfT(int value) => new(value);
            [Test, Arguments(1, 2, 3, 4, 5, 6, 7, 8)] public void Line_Eight(int a, int b, int c, int d, int e, int f, int g, int h) { }
            [Test, Arguments(1, 2, 3, 4, 5, 6, 7, 8)] public ValueTask<int> Line_EightOfT(int a, int b, int c, int d, int e, int f, int g, int h) => new(a);
            [Test, Arguments(null, 1, "x")] public void Line_Names(string? instance, int? i, object @class) { }
            [Test, Arguments("x")] public void Line_Dynamic(dynamic value) { }
            [Test, Arguments(null)] public void Line_GenericType(List<(int A, string B)[]> value) { }
            [Test, Arguments(1)] internal void Line_Internal(int value) { }
            [Test, Arguments(1)] public void Line_Overload(int value) { }
            [Test, Arguments("x")] public void Line_Overload(object value) { }

            [Test] public void Line_NoParameters() { }
            [Test, Arguments(1)] public void Block_Token(int value, CancellationToken token) { }
            [Test, Arguments(1)] public void Block_Optional(int value, int other = 2) { }
            [Test, Arguments(1)] public void Block_Params(params int[] values) { }
            [Test, Arguments(null)] public void Block_TrailingArray(int[] values) { }
            [Test, Arguments(null, 1)] public void Line_LeadingArray(string[] values, int value) { }
            [Test, Arguments(null, 1)] public void Line_ReferenceArray(Tests[] values, int value) { }
            [Test, Arguments(null, 1)] public void Line_MultidimensionalArray(int[,] values, int value) { }
            [Test, Arguments(1, 2)] public void Block_Tuple((int A, int B) value) { }
            [Test, Arguments(null, 1)] public void Line_NullableTuple((int A, int B)? value, int other) { }
            [Test, Arguments(null, 1)] public void Line_ReferenceTuple(Tuple<int, int> value, int other) { }
            [Test, Arguments(1)] public void Line_In(in int value) { }
            [Test, Arguments(1)] public Awaitable Block_Awaitable(int value) => new();
            [Test, Arguments(1, 2, 3, 4, 5, 6, 7, 8, 9)] public void Line_Nine(int a, int b, int c, int d, int e, int f, int g, int h, int i) { }
        }
        """;

    [Test]
    public async Task Fixed_Arity_Methods_Get_A_One_Line_Case()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "CompactInvoker",
            [CSharpSyntaxTree.ParseText(Source, parseOptions)],
            ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver
            .Create([new TestMetadataGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        await Assert.That(generatorDiagnostics).IsEmpty();
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty().Because(string.Join("\n", errors.Select(e => e.ToString())));

        var lines = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()))
            .Split('\n').Select(line => line.Trim()).ToArray();
        var cases = lines.Where(line => line.StartsWith("case ", StringComparison.Ordinal) && line.Contains("instance.")).ToArray();

        await Assert.That(cases.Length).IsEqualTo(21);
        await Assert.That(cases.All(line => line.Contains("instance.Line_"))).IsTrue();
        await Assert.That(lines.Count(line => line.Contains("instance.Line_"))).IsEqualTo(21);

        // Every one of them but the method without parameters checks the count first.
        const string guard = ": global::TUnit.Core.Helpers.GeneratedThrowHelper.EnsureArgumentCount(args, ";
        await Assert.That(cases.Count(line => line.Contains(guard))).IsEqualTo(20);
        await Assert.That(cases).Contains("case 13: instance.Line_NoParameters(); return default;");
        await Assert.That(cases).Contains(
            "case 7: global::TUnit.Core.Helpers.GeneratedThrowHelper.EnsureArgumentCount(args, 3); "
            + "instance.Line_Names(global::TUnit.Core.Helpers.CastHelper.Cast<string>(args[0]), "
            + "global::TUnit.Core.Helpers.CastHelper.Cast<int?>(args[1]), "
            + "global::TUnit.Core.Helpers.CastHelper.Cast<object>(args[2])); return default;");
    }
}
