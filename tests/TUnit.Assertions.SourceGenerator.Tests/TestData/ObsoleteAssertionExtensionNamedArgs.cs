#if NET
using System;
using System.Threading.Tasks;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Tests.TestData;

/// <summary>Obsolete with only a diagnostic id: the generated attribute must stay compilable.</summary>
[Obsolete(DiagnosticId = "ASSERT001")]
[AssertionExtension("IsDiagnosticIdObsoleteReproValue")]
public sealed class IsDiagnosticIdObsoleteReproValueAssertion : Assertion<int>
{
    public IsDiagnosticIdObsoleteReproValueAssertion(AssertionContext<int> context) : base(context) { }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a diagnostic-id obsolete repro value";
}

/// <summary>Obsolete with only a URL format: the generated attribute must stay compilable.</summary>
[Obsolete(UrlFormat = "https://example.com/{0}")]
[AssertionExtension("IsUrlFormatObsoleteReproValue")]
public sealed class IsUrlFormatObsoleteReproValueAssertion : Assertion<int>
{
    public IsUrlFormatObsoleteReproValueAssertion(AssertionContext<int> context) : base(context) { }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a url-format obsolete repro value";
}
#endif