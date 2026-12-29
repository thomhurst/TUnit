using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Tests.Shared;

namespace TUnit.Mocks.SourceGenerator.Tests;

/// <summary>
/// Regression tests for #8217: <c>[DynamicallyAccessedMembers]</c> on a mocked type parameter (for
/// example <c>IOptions&lt;TOptions&gt;</c>) was missing from the generated declarations, so a Native
/// AOT publish reported IL2091 for the generated mock.
/// </summary>
public class Issue8217Tests : SnapshotTestBase
{
    private const string Attribute = "global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers";

    private const string ExternalContract = """
        namespace External
        {
            using System.Diagnostics.CodeAnalysis;

            public interface IOptionsSource<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions>
            {
                TOptions Value { get; }
            }
        }

        namespace System.Diagnostics.CodeAnalysis
        {
            ACCESSIBILITY enum DynamicallyAccessedMemberTypes { PublicParameterlessConstructor = 1 }

            ACCESSIBILITY sealed class DynamicallyAccessedMembersAttribute : Attribute
            {
                public DynamicallyAccessedMembersAttribute(DynamicallyAccessedMemberTypes memberTypes) { }
            }
        }
        """;

    private const string ExternalUsage = """
        public class Usage
        {
            void M()
            {
                _ = TUnit.Mocks.Mock.Of<External.IOptionsSource<string>>();
            }
        }
        """;

    [Test]
    public Task Dynamically_Accessed_Members_Snapshot()
        => VerifyGeneratorOutput("""
            using System;
            using System.Diagnostics.CodeAnalysis;
            using TUnit.Mocks;

            public interface IOptionsSource<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions, TKey>
                where TOptions : class
            {
                TOptions Value { get; }
                TOptions Get(TKey key, string? name);
                TService Resolve<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TService>(string name);
                event EventHandler<TOptions>? Changed;
            }

            public class Usage
            {
                void M()
                {
                    _ = Mock.Of<IOptionsSource<string, int>>();
                }
            }
            """);

    [Test]
    public async Task Generic_Method_Override_Keeps_The_Attribute()
    {
        var sources = RunGenerator("""
            using System.Diagnostics.CodeAnalysis;
            using TUnit.Mocks;

            public abstract class Resolver
            {
                public abstract T Resolve<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>();
            }

            public class Usage
            {
                void M()
                {
                    _ = Mock.Of<Resolver>();
                }
            }
            """);

        await Assert.That(string.Join("\n", sources)).Contains($"override T Resolve<[{Attribute}(");
    }

    [Test]
    public async Task Each_Interface_Slot_Keeps_Its_Own_Annotations()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using TUnit.Mocks;

            public interface IBase
            {
                T Resolve<T>();
                IEnumerable<T> GetAll<T>();
            }

            public interface IMiddle : IBase
            {
                new T Resolve<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T>();
            }

            public interface IDerived : IMiddle
            {
                new T Resolve<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>();
                new List<T> GetAll<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>();
            }

            public class Usage
            {
                void M()
                {
                    _ = Mock.Of<IDerived>();
                }
            }
            """;

        AssertMockCodeCompiles(source);
        var sources = RunGenerator(source);
        var impl = sources.Single(s => s.Contains("class IDerivedMockImpl"));
        var wrapper = sources.Single(s => s.Contains("class IDerivedMock "));
        const string types = "(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes)";
        const string constructors = $"[{Attribute}({types}(3))] T";
        const string methods = $"[{Attribute}({types}(8))] T";

        await Assert.That(impl).Contains($"public T Resolve<{constructors}>()");
        await Assert.That(impl).Contains($"T global::IMiddle.Resolve<{methods}>()");
        await Assert.That(impl).Contains("T global::IBase.Resolve<T>()");
        await Assert.That(wrapper).Contains($"T global::IDerived.Resolve<{constructors}>()");
        await Assert.That(wrapper).Contains($"T global::IMiddle.Resolve<{methods}>()");
        await Assert.That(wrapper).Contains("T global::IBase.Resolve<T>()");

        // GetAll's T is annotated, so calling it from the unannotated slot is IL2091.
        await Assert.That(impl).Contains("UnconditionalSuppressMessage(\"Trimming\", \"IL2091\"");
        await Assert.That(impl).Contains("global::IBase.GetAll<T>() => GetAll<T>();");
    }

    [Test]
    [Arguments("T", "Mock.Of<IAll>()")]
    [Arguments("[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T", "Mock.Of<IAll>()")]
    [Arguments("[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T", "Mock.Of<IFirst, ISecond, IThird>()")]
    [Arguments("[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T", "Mock.Of<Base, ISecond, IThird>()")]
    [Arguments("[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T", "Mock.Of<Base, IAll, IThird>()")]
    public async Task Slot_Repeating_A_Colliding_Return_Type_Gets_Its_Own_Implementation(string thirdTypeParameter, string mock)
    {
        var source = $$"""
            using System.Diagnostics.CodeAnalysis;
            using TUnit.Mocks;

            public interface IFirst
            {
                string Get<T>();
            }

            public interface ISecond
            {
                int Get<T>();
            }

            public interface IThird
            {
                int Get<{{thirdTypeParameter}}>();
            }

            public interface IAll : IFirst, ISecond, IThird
            {
            }

            public abstract class Base
            {
                public abstract string Get<T>();
            }

            public class Usage
            {
                void M()
                {
                    _ = {{mock}};
                }
            }
            """;

        AssertMockCodeCompiles(source);
        var impl = RunGenerator(source).Single(s => s.Contains("int global::IThird.Get<") && s.Contains("MockImpl :"));

        await Assert.That(impl).Contains("int global::ISecond.Get<");
        await Assert.That(impl).DoesNotContain("string global::IThird.Get<");
    }

    [Test]
    public void Slots_With_Covariant_Return_Types_Compile()
        => AssertMockCodeCompiles("""
            using System.Collections;
            using System.Collections.Generic;
            using TUnit.Mocks;

            public interface IFirst
            {
                IEnumerable<T> Get<T>();
            }

            public interface ISecond
            {
                IEnumerable Get<T>();
            }

            public interface IThird
            {
                IEnumerable Get<T>();
            }

            public interface IAll : IFirst, ISecond, IThird
            {
            }

            public class Usage
            {
                void M()
                {
                    _ = Mock.Of<IAll>();
                }
            }
            """);

    [Test]
    public async Task Internal_Copy_In_The_Mocked_Assembly_Resolves_To_The_Framework_Attribute()
    {
        var reference = CreateExternalAssemblyReference(ExternalContract.Replace("ACCESSIBILITY", "internal"));

        AssertMockCodeCompiles(reference);
        await Assert.That(string.Join("\n", RunGenerator(ExternalUsage, [reference]))).Contains(Attribute);
    }

    [Test]
    public async Task Ambiguous_Attribute_Is_Left_Out()
    {
        // The generated code cannot name an attribute that two references declare (CS0433).
        var reference = CreateExternalAssemblyReference(ExternalContract.Replace("ACCESSIBILITY", "public"));

        AssertMockCodeCompiles(reference);
        await Assert.That(string.Join("\n", RunGenerator(ExternalUsage, [reference]))).DoesNotContain(Attribute);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Other_Declaration_Of_Only_The_Enum_Leaves_The_Attribute_Out(bool inReference)
    {
        // The attribute resolves, but the cast to its enum would be ambiguous (CS0433) or name an enum
        // that the attribute does not take (CS1503).
        const string enumOnly = """
            namespace System.Diagnostics.CodeAnalysis
            {
                public enum DynamicallyAccessedMemberTypes { PublicParameterlessConstructor = 1 }
            }
            """;
        var contract = CreateExternalAssemblyReference(ExternalContract.Replace("ACCESSIBILITY", "internal"));
        var usage = inReference ? ExternalUsage : ExternalUsage + enumOnly;
        MetadataReference[] references = inReference
            ? [contract, CreateExternalAssemblyReference(enumOnly, "EnumOnly")]
            : [contract];

        AssertMockCodeCompiles(usage, references);
        await Assert.That(string.Join("\n", RunGenerator(usage, references))).DoesNotContain(Attribute);
    }

    [Test]
    [Arguments("string Tag { get; }", "int Tag { get; set; }", "int Tag { get; }")]
    [Arguments("string this[int i] { get; }", "int this[int i] { get; set; }", "int this[int i] { get; }")]
    [Arguments("T Echo<T>(T x)", "U Echo<U>(U x)", "V Echo<V>(V x)")]
    [Arguments("static abstract string Get()", "static abstract string Get()", "static abstract int Get()")]
    [Arguments("static abstract string Tag { get; }", "static abstract string Tag { get; set; }", "static abstract int Tag { get; }")]
    [Arguments("static abstract event System.Action E", "static abstract event System.Action E", "static abstract event System.EventHandler E")]
    public void Inherited_Colliding_Slots_Are_All_Implemented(string first, string second, string third)
    {
        static string Declare(string name, string member) => $"public interface {name} {{ {member}{(member.EndsWith('}') ? "" : ";")} }}";

        AssertMockCodeCompiles($"""
            [assembly: TUnit.Mocks.GenerateMock(typeof(IAll))]
            {Declare("IFirst", first)}
            {Declare("ISecond", second)}
            {Declare("IThird", third)}
            public interface IAll : IFirst, ISecond, IThird;
            """);
    }

    [Test]
    public async Task Extern_Aliased_Copy_Does_Not_Hide_The_Framework_Attribute()
    {
        var reference = CreateExternalAssemblyReference(ExternalContract.Replace("ACCESSIBILITY", "public")).WithAliases(["LibAlias"]);
        var usage = "extern alias LibAlias;\n" + ExternalUsage.Replace("External.", "LibAlias::External.");

        await Assert.That(string.Join("\n", RunGenerator(usage, [reference]))).Contains(Attribute);
    }

    [Test]
    [Arguments("T Get<T>() where T : class", "U Get<U>() where U : struct")]
    [Arguments("T Get<T>() where T : class", "T Get<T>() where T : struct")]
    [Arguments("T Get<T>() where T : class", "U Get<U>()")]
    [Arguments("T Get<T>()", "U Get<U>() where U : class")]
    [Arguments("T Get<T>() where T : System.IDisposable", "U Get<U>() where U : System.IComparable<U>")]
    [Arguments("void Get<T>() where T : new()", "void Get<U>()")]
    [Arguments("void Get<T>(T x) where T : class", "void Get<U>(U x) where U : struct")]
    [Arguments("System.IDisposable Get<T>() where T : class", "System.IDisposable Get<U>() where U : struct")]
    [Arguments("System.Collections.Generic.IEnumerable<T> Get<T>() where T : class", "System.Collections.IEnumerable Get<U>()")]
    [Arguments("T Get<T>() where T : System.IDisposable, System.IComparable", "U Get<U>() where U : System.IComparable, System.IDisposable")]
    [Arguments("void Get<T>() where T : notnull", "void Get<U>()")]
    [Arguments("System.IDisposable Get<T>()", "System.IDisposable Get<T>() where T : class")]
    [Arguments("System.IDisposable Get<T>()", "System.IDisposable Get<T>() where T : allows ref struct")]
    [Arguments("System.Collections.Generic.IEnumerable<int> Get<T>()", "System.Collections.IEnumerable Get<T>() where T : allows ref struct")]
    public void Slots_With_Different_Constraints_Compile(string first, string second)
        => AssertMockCodeCompiles($$"""
            public interface IFirst { {{first}}; }
            public interface ISecond { {{second}}; }
            public interface IBoth : IFirst, ISecond;
            public abstract class Base { public abstract {{first}}; }
            class Usage
            {
                void Mocks()
                {
                    _ = TUnit.Mocks.Mock.Of<IFirst, ISecond>();
                    _ = TUnit.Mocks.Mock.Of<IBoth>();
                    _ = TUnit.Mocks.Mock.Of<Base, ISecond>();
                }
            }
            """);

    private static void AssertMockCodeCompiles(MetadataReference reference)
        => AssertMockCodeCompiles(ExternalUsage, [reference]);

    internal static void AssertMockCodeCompiles(string source, MetadataReference[]? references = null)
    {
        var parseOptions = GeneratorTestInput.ParseOptions;
        var trees = RunGenerator(source, references)
            .Select(RemoveExtensionBlocks)
            .Prepend(source)
            .Select(text => CSharpSyntaxTree.ParseText(text, parseOptions));

        var errors = CSharpCompilation.Create(
                "TestAssembly",
                trees,
                [.. GetCachedReferences(), .. references ?? []],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Generated compilation failed:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }
    }

    /// <summary>
    /// The pinned test Roslyn predates C# 14 extension blocks, and one it cannot parse derails the rest
    /// of its file. Without them, everything else in the file has to compile. TUnit.Mocks.Aot.Tests
    /// compiles the complete output with the SDK.
    /// </summary>
    private static string RemoveExtensionBlocks(string source)
    {
        var kept = new List<string>();
        string? blockEnd = null;

        foreach (var line in source.ReplaceLineEndings("\n").Split('\n'))
        {
            if (blockEnd is not null)
            {
                if (line == blockEnd)
                {
                    blockEnd = null;
                }

                continue;
            }

            var content = line.TrimStart();
            if (content.StartsWith("extension<", StringComparison.Ordinal) || content.StartsWith("extension(", StringComparison.Ordinal))
            {
                blockEnd = line[..^content.Length] + "}";
                continue;
            }

            kept.Add(line);
        }

        return string.Join('\n', kept);
    }
}
