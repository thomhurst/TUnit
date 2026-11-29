using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

/// <summary>
/// One table of typed-row shapes run through both implementations of generic method inference from a member's
/// declared row type: the generator's <c>TypedDataSourceInference.InferMethodTypeArgumentsFromRowType</c> (Roslyn) and
/// reflection mode's <c>ReflectionTestDataCollector.InferTypesFromTypedRow</c> (System.Type). The test fails when the two
/// disagree, including when only one of them infers nothing (#7386). Run-time value fallbacks may still differ.
/// </summary>
internal class TypedRowInferenceParityTests
{
    public static IEnumerable<(string Parameters, string RowType)> Cases()
    {
        yield return ("T value", "int");
        yield return ("T value", "string");
        yield return ("T[] values", "int[]");
        yield return ("T value", "int[]");
        yield return ("T a, T b", "(int, int)");
        yield return ("T a, string b", "(int, string)");
        yield return ("T a, T b", "(int, string)");
        yield return ("(T, string) row", "(int, string)");
        yield return ("Tuple<T, string> row", "Tuple<int, string>");
        yield return ("T a, string b", "Tuple<int, string>");
        yield return ("List<T> items", "List<int>");
        yield return ("IEnumerable<T> items", "List<int>");
        yield return ("T value", "Func<int>");
        // Reviewed shapes (#7343): nullable tuples, ITuple, reference-array spreads and eight-element tuples
        yield return ("T a, string b", "(int, string)?");
        yield return ("T value", "System.Runtime.CompilerServices.ITuple");
        yield return ("T a, T b", "TUnit.Core.TestDataRow<string[]>");
        yield return ("T a, int b, int c, int d, int e, int f, int g, int h", "(int, int, int, int, int, int, int, int)");
        yield return ("T a, T b, T c, T d, T e, T f, T g, T h, T i", "Tuple<int, int, int, int, int, int, int, Tuple<int, int>>");
    }

    [Test]
    [MethodDataSource(nameof(Cases))]
    public async Task Both_modes_infer_the_same_type_arguments(string parameters, string rowType)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            public class Subject
            {
                public static void Run<T>({{parameters}}) { }
                public static {{rowType}} Row() => throw new Exception();
            }
            """;
        var compilation = CSharpCompilation.Create(
            "RowParity_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var subject = compilation.GetTypeByMetadataName("Subject")!;
        var method = subject.GetMembers("Run").OfType<IMethodSymbol>().Single();
        var row = subject.GetMembers("Row").OfType<IMethodSymbol>().Single().ReturnType;
        var inference = typeof(TestMetadataGenerator).Assembly.GetType("TUnit.Analyzers.Extensions.TypedDataSourceInference")!;
        var generated = (ITypeSymbol[]?)inference.GetMethod("InferMethodTypeArgumentsFromRowType")!.Invoke(null, [method, row]);

        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        await Assert.That(emit.Success).IsTrue();
        var runtimeSubject = System.Reflection.Assembly.Load(stream.ToArray()).GetType("Subject")!;
        var reflected = (Type[]?)typeof(TUnit.Engine.Framework.TestingPlatformBuilderHook).Assembly
            .GetType("TUnit.Engine.Discovery.ReflectionTestDataCollector")!
            .GetMethod("InferTypesFromTypedRow", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [runtimeSubject.GetMethod("Run")!, runtimeSubject.GetMethod("Row")!.ReturnType, 1]);

        var generatedText = generated is null ? "infers nothing" : string.Join(", ", generated.Select(static t => t.ToDisplayString()));
        var reflectedText = reflected is null ? "infers nothing" : string.Join(", ", reflected.Select(FormatType));
        await Assert.That(reflectedText).IsEqualTo(generatedText);
    }

    // Formats a run-time type the way Roslyn's ToDisplayString shows it, for the shapes in the table.
    private static string FormatType(Type type)
    {
        if (type.IsArray)
        {
            return FormatType(type.GetElementType()!) + "[]";
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return FormatType(underlying) + "?";
        }

        if (type.IsGenericType && type.FullName?.StartsWith("System.ValueTuple`", StringComparison.Ordinal) == true)
        {
            return "(" + string.Join(", ", type.GetGenericArguments().Select(FormatType)) + ")";
        }

        if (type.IsGenericType)
        {
            var name = type.FullName![..type.FullName!.IndexOf('`')];
            return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(FormatType))}>";
        }

        return type switch
        {
            _ when type == typeof(int) => "int",
            _ when type == typeof(long) => "long",
            _ when type == typeof(string) => "string",
            _ when type == typeof(object) => "object",
            _ => type.FullName!
        };
    }
}
