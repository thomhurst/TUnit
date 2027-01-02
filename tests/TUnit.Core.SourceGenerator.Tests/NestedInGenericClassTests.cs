using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.CodeGenerators;
using TUnit.Core.SourceGenerator.Generators;

namespace TUnit.Core.SourceGenerator.Tests;

/// <summary>
/// Regression tests for https://github.com/thomhurst/TUnit/issues/8283.
///
/// A class nested in a generic class is open even when it declares no type parameters of its own, so generated
/// code must not name the outer type parameter. The snapshot harness only inspects generator diagnostics, so
/// these tests compile the generated output.
/// </summary>
public class NestedInGenericClassTests
{
    [Test]
    [Arguments("WithStatic")]
    [Arguments("WithStatic<U>")]
    public async Task Static_property_in_nested_class_is_skipped(string nestedClass)
    {
        var source = $$"""
            public class Outer<T>
            {
                public class {{nestedClass}}
                {
                    [TUnit.Core.Arguments("x")]
                    public static string? Value { get; set; }
                }
            }
            """;

        var generated = await RunAndCompile(new StaticPropertyInitializationGenerator(), source);

        await Assert.That(generated).IsEmpty();
    }

    [Test]
    public async Task Static_property_is_initialised_through_a_closed_subclass()
    {
        const string source = """
            public class Outer<T>
            {
                public class WithStatic
                {
                    [TUnit.Core.Arguments("x")]
                    public static string? Value { get; set; }
                }
            }

            public class Closed : Outer<int>.WithStatic;
            """;

        var generated = await RunAndCompile(new StaticPropertyInitializationGenerator(), source);

        await Assert.That(generated).Contains("global::Outer<int>.WithStatic");
    }

    [Test]
    [Arguments("WithHook", "global::Outer<>.WithHook")]
    [Arguments("WithHook<U>", "global::Outer<>.WithHook<>")]
    [Arguments("WithHook<U, V>", "global::Outer<>.WithHook<,>")]
    public async Task Hooks_in_nested_class_use_the_open_type(string nestedClass, string expectedType)
    {
        var source = $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using TUnit.Core;

            public class Outer<T>
            {
                public class {{nestedClass}}
                {
                    public T? Item { get; set; }
                    public static T? Shared { get; set; }

                    [Before(HookType.Class)]
                    public static void BeforeClass() { }

                    [After(HookType.Class)]
                    public static Task AfterClass(ClassHookContext context, CancellationToken token) => Task.CompletedTask;

                    [Before(HookType.Test)]
                    public void BeforeTest() { }

                    [After(HookType.Test)]
                    public Task AfterTest(TestContext context) => Task.CompletedTask;
                }
            }
            """;

        var generated = await RunAndCompile(new HookMetadataGenerator(), source);

        await Assert.That(generated).Contains($"BeforeClassHooks, typeof({expectedType})");
        await Assert.That(generated).Contains($"BeforeTestHooks, typeof({expectedType})");
    }

    [Test]
    public async Task Hooks_in_deeply_nested_class_use_the_open_type()
    {
        const string source = """
            using TUnit.Core;

            namespace @event;

            public class Outer<T, U>
            {
                public class Middle
                {
                    public class Inner
                    {
                        [Before(HookType.Class)]
                        public static void BeforeClass() { }

                        [Before(HookType.Test)]
                        public void BeforeTest() { }
                    }
                }
            }
            """;

        var generated = await RunAndCompile(new HookMetadataGenerator(), source);

        await Assert.That(generated).Contains("typeof(global::@event.Outer<,>.Middle.Inner)");
    }

    private static async Task<string> RunAndCompile(IIncrementalGenerator generator, string source)
    {
        // The generated hook files rely on the usings that TUnit.Core's build props add to every test project.
        const string globalUsings = """
            global using global::System;
            global using global::System.Threading.Tasks;
            global using global::TUnit.Core;
            global using static global::TUnit.Core.HookType;
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create("NestedInGenericClass",
            [CSharpSyntaxTree.ParseText(source, parseOptions), CSharpSyntaxTree.ParseText(globalUsings, parseOptions)],
            ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        await Assert.That(errors).IsEmpty().Because(string.Join("\n", errors.Select(e => e.ToString())));
        await Assert.That(driver.GetRunResult().Results[0].Exception).IsNull();

        return string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
    }
}
