using System;
using System.Threading.Tasks;
using TUnit.Assertions.Attributes;
using TUnit.Assertions.Core;

namespace TUnit.Assertions.Tests.TestData;

/// <summary>An assertion with an obsolete constructor: only its own generated method is obsolete.</summary>
[AssertionExtension("IsReproValue", NegatedMethodName = "IsNotReproValue")]
public sealed class IsReproValueAssertion : Assertion<int>
{
    // NegatedMethodName requires a trailing `bool negated` on every public constructor; it is
    // supplied by the generated methods and never appears on them.
    public IsReproValueAssertion(AssertionContext<int> context, bool negated = false) : base(context) { _ = negated; }

    [Obsolete("Use the parameterless overload.")]
    public IsReproValueAssertion(AssertionContext<int> context, int legacy, bool negated = false) : base(context) { _ = legacy; _ = negated; }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a repro value";
}

/// <summary>An obsolete assertion class: every generated method is obsolete, an error where the class says so.</summary>
[Obsolete("Use IsReproValue instead.", true)]
[AssertionExtension("IsLegacyReproValue")]
public sealed class IsLegacyReproValueAssertion : Assertion<int>
{
    public IsLegacyReproValueAssertion(AssertionContext<int> context) : base(context) { }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a legacy repro value";
}

/// <summary>Several attributes: the generated method keeps RequiresUnreferencedCode and gets the others.</summary>
[System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Reads members by reflection.", Url = "https://example.com/trim")]
[System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Builds a type at run time.", Url = "https://example.com/aot")]
[AssertionExtension("IsReflectedReproValue")]
public sealed class IsReflectedReproValueAssertion : Assertion<int>
{
    [Obsolete("Use IsReproValue instead.")]
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public IsReflectedReproValueAssertion(AssertionContext<int> context) : base(context) { }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a reflected repro value";
}

/// <summary>Obsolete with no message but an error flag: the generated attribute must stay compilable.</summary>
[Obsolete(null, true)]
[AssertionExtension("IsMessagelessObsoleteReproValue")]
public sealed class IsMessagelessObsoleteReproValueAssertion : Assertion<int>
{
    public IsMessagelessObsoleteReproValueAssertion(AssertionContext<int> context) : base(context) { }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a messageless obsolete repro value";
}

/// <summary>An error on the class wins over a warning on a constructor, as for a caller of that constructor.</summary>
[Obsolete("Retired.", true)]
[AssertionExtension("IsMixedReproValue")]
public sealed class IsMixedReproValueAssertion : Assertion<int>
{
    [Obsolete("Use the other constructor.")]
    public IsMixedReproValueAssertion(AssertionContext<int> context, int legacy) : base(context) { _ = legacy; }

    protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<int> metadata) => Task.FromResult(AssertionResult.Passed);

    protected override string GetExpectation() => "a mixed repro value";
}
