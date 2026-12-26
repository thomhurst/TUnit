using Microsoft.CodeAnalysis;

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
    public async Task Extern_Aliased_Copy_Does_Not_Hide_The_Framework_Attribute()
    {
        var reference = CreateExternalAssemblyReference(ExternalContract.Replace("ACCESSIBILITY", "public")).WithAliases(["LibAlias"]);
        var usage = "extern alias LibAlias;\n" + ExternalUsage.Replace("External.", "LibAlias::External.");

        await Assert.That(string.Join("\n", RunGenerator(usage, [reference]))).Contains(Attribute);
    }

    private static void AssertMockCodeCompiles(MetadataReference reference)
    {
        // The pinned test Roslyn predates C# 14 extension blocks, so the files that hold them do not parse.
        // TUnit.Mocks.Aot.Tests compiles the complete output with the SDK.
        var errors = GetGeneratedCompilationErrors(ExternalUsage, [reference])
            .Where(error => error.Location.SourceTree?.FilePath is not { } path
                || !(path.EndsWith("_MockStaticExtension.g.cs", StringComparison.Ordinal)
                    || path.EndsWith("_MockMembers.g.cs", StringComparison.Ordinal)))
            .ToList();

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Generated compilation failed:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }
    }
}
