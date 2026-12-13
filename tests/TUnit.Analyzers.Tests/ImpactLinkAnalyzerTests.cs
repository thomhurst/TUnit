using Verifier = TUnit.Analyzers.Tests.Verifiers.CSharpAnalyzerVerifier<TUnit.Analyzers.ImpactLinkAnalyzer>;

namespace TUnit.Analyzers.Tests;

public class ImpactLinkAnalyzerTests
{
    [Test]
    public async Task Rejects_Invalid_Links()
    {
        await Verifier.VerifyAnalyzerAsync("""
            using TUnit.Core;
            #pragma warning disable TUNITEXP002
            [CoversFiles({|#0:"../external/**"|})]
            [CoversComponent({|#1:""|})]
            [Covers(typeof(string), {|#2:"Missing"|})]
            [Covers(typeof(string), nameof(string.Length))]
            public class Suite { }
            """,
            Verifier.Diagnostic(ImpactLinkAnalyzer.InvalidLink).WithLocation(0).WithArguments("use a repository-relative path with forward slashes"),
            Verifier.Diagnostic(ImpactLinkAnalyzer.InvalidLink).WithLocation(1).WithArguments("a nonempty value is required"),
            Verifier.Diagnostic(ImpactLinkAnalyzer.InvalidLink).WithLocation(2).WithArguments("the named member does not exist on this type"));
    }
}
