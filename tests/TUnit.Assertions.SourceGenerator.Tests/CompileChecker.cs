using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Tests.Shared;

namespace TUnit.Assertions.SourceGenerator.Tests;

/// <summary>
/// Parses generator output as C# and asserts there are no error-severity diagnostics.
/// Pins the entire class of source-generator emit bugs (mis-paired brackets, wrong
/// default-value rendering, invalid generic parameter lists) regardless of the specific
/// diagnostic id. Use alongside content-shape assertions when the test wants both a
/// targeted regression check and a structural compile-clean gate.
/// </summary>
internal static class CompileChecker
{
#if NETFRAMEWORK
    // Generated code uses attributes that .NET Framework does not ship
    // (CallerArgumentExpressionAttribute, UnconditionalSuppressMessageAttribute). A real
    // .NET Framework consumer gets them from the Polyfill package, which declares them as
    // source in the consumer's own compilation (the TUnit template adds that package for
    // .NET Framework). The test's reference set cannot supply them: Polyfill embeds its
    // copies in the test assembly as internal types, so they are invisible to this
    // compilation. Declare them here the same way Polyfill does for a consumer.
    internal const string NetFrameworkPolyfills =
        """
        namespace System.Runtime.CompilerServices
        {
            [System.AttributeUsage(System.AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
            internal sealed class CallerArgumentExpressionAttribute : System.Attribute
            {
                public CallerArgumentExpressionAttribute(string parameterName) => ParameterName = parameterName;
                public string ParameterName { get; }
            }
        }

        namespace System.Diagnostics.CodeAnalysis
        {
            [System.AttributeUsage(System.AttributeTargets.All, Inherited = false, AllowMultiple = true)]
            internal sealed class UnconditionalSuppressMessageAttribute : System.Attribute
            {
                public UnconditionalSuppressMessageAttribute(string category, string checkId)
                {
                    Category = category;
                    CheckId = checkId;
                }

                public string Category { get; }
                public string CheckId { get; }
                public string Scope { get; set; }
                public string Target { get; set; }
                public string MessageId { get; set; }
                public string Justification { get; set; }
            }

            [System.AttributeUsage(System.AttributeTargets.All, Inherited = false, AllowMultiple = true)]
            internal sealed class RequiresUnreferencedCodeAttribute : System.Attribute
            {
                public RequiresUnreferencedCodeAttribute(string message) => Message = message;
                public string Message { get; }
                public string? Url { get; set; }
            }

            [System.AttributeUsage(System.AttributeTargets.All, Inherited = false, AllowMultiple = true)]
            internal sealed class RequiresDynamicCodeAttribute : System.Attribute
            {
                public RequiresDynamicCodeAttribute(string message) => Message = message;
                public string Message { get; }
                public string? Url { get; set; }
            }
        }
        """;
#endif

    /// <summary>
    /// Compiles the sources together and returns every diagnostic, for tests that check what a caller of the
    /// generated code sees, such as an obsolete warning.
    /// </summary>
    public static Diagnostic[] Diagnostics(IEnumerable<string> sources)
    {
        var trees = sources
#if NETFRAMEWORK
            .Append(NetFrameworkPolyfills)
#endif
            .Select(source => GeneratorTestInput.Parse(source))
            .ToArray();

        return CSharpCompilation.Create(
                "DiagnosticsCheck",
                trees,
                ReferencesHelper.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .GetDiagnostics()
            .ToArray();
    }

    public static async Task AssertNoErrors(IEnumerable<string> generatedFiles)
    {
        var trees = generatedFiles
#if NETFRAMEWORK
            .Append(NetFrameworkPolyfills)
#endif
            .Select(source => GeneratorTestInput.Parse(source))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "CompileCheck",
            trees,
            ReferencesHelper.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Id}: {d.GetMessage()}")
            .ToArray();

        await Assert.That(errors).IsEmpty();
    }

    /// <summary>
    /// Error diagnostics from a compile check, excluding errors the test expects on purpose
    /// (such as obsolete-as-error on specific caller lines).
    /// </summary>
    public static string[] UnexpectedErrors(Diagnostic[] diagnostics, Func<Diagnostic, bool> isExpected)
        => diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Where(d => !isExpected(d))
            .Select(d => $"{d.Id}: {d.GetMessage()} at line {d.Location.GetLineSpan().StartLinePosition.Line + 1}")
            .ToArray();
}
