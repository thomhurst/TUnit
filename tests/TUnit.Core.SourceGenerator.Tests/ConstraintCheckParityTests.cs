using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Analyzers;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

/// <summary>
/// TUnit0001 (<c>CompilationExtensions.CanSatisfyConstraints</c>) and the generator
/// (<c>TestMetadataGenerator.HasConstraintViolation</c>) check generic constraints with their own code. Both run
/// here on one table of type arguments and constraints, so a row one accepts and the other rejects fails the build
/// instead of reaching users as a missing or spurious diagnostic (#7891).
/// </summary>
internal class ConstraintCheckParityTests
{
    public static IEnumerable<(string Constraint, string TypeArgument, bool Satisfies)> Cases()
    {
        yield return ("struct", "int", true);
        yield return ("struct", "int?", false);
        yield return ("struct", "string", false);
        yield return ("class", "string", true);
        yield return ("class", "int", false);
        yield return ("class", "int[]", true);
        yield return ("new()", "Subject.WithDefault", true);
        yield return ("new()", "Subject.WithoutDefault", false);
        yield return ("new()", "int", true);
        yield return ("new()", "Subject.Abstract", false);
        yield return ("unmanaged", "int", true);
        yield return ("unmanaged", "string", false);
        yield return ("IComparable", "int", true);
        yield return ("IComparable", "object", false);
        yield return ("IComparable", "int?", false);
        yield return ("IComparable<T>", "int", true);
        yield return ("IComparable<T>", "Subject.WithDefault", false);
        yield return ("IEnumerable<int>", "List<int>", true);
        yield return ("IEnumerable<int>", "List<long>", false);
        yield return ("Subject.Abstract", "Subject.Derived", true);
        yield return ("Subject.Abstract", "Subject.WithDefault", false);
        yield return ("class, new()", "Subject.WithDefault", true);
        yield return ("class, new()", "string", false);
        yield return ("struct, IComparable", "int", true);
        yield return ("struct, IComparable", "Subject.Value", false);
    }

    [Test]
    [MethodDataSource(nameof(Cases))]
    public async Task Analyzer_and_generator_agree(string constraint, string typeArgument, bool satisfies)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            public class Subject
            {
                public class WithDefault { }
                public class WithoutDefault { public WithoutDefault(int value) { } }
                public abstract class Abstract { }
                public class Derived : Abstract { }
                public struct Value { }
                public static void Run<T>() where T : {{constraint}} { }
                public static {{typeArgument}} Argument() => default!;
            }
            """;
        var compilation = CSharpCompilation.Create("Constraints_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            ReferencesHelper.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var subject = compilation.GetTypeByMetadataName("Subject")!;
        await Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var typeParameter = subject.GetMembers("Run").OfType<IMethodSymbol>().Single().TypeParameters.Single();
        var argument = subject.GetMembers("Argument").OfType<IMethodSymbol>().Single().ReturnType;

        var analyzerCheck = typeof(TestDataAnalyzer).Assembly.GetType("TUnit.Analyzers.Extensions.CompilationExtensions")!
            .GetMethod("CanSatisfyConstraints", BindingFlags.NonPublic | BindingFlags.Static)!;
        var analyzerSatisfies = (bool) analyzerCheck.Invoke(null, [compilation, argument, typeParameter, null])!;

        var generatorCheck = typeof(TestMetadataGenerator).GetMethod("HasConstraintViolation", BindingFlags.NonPublic | BindingFlags.Static)!;
        var generatorSatisfies = !(bool) generatorCheck.Invoke(null, [ImmutableArray.Create(typeParameter), new[] { argument }, compilation])!;

        await Assert.That(analyzerSatisfies).IsEqualTo(satisfies);
        await Assert.That(generatorSatisfies).IsEqualTo(satisfies);
    }
}
