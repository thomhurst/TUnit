using Microsoft.CodeAnalysis;
using TUnit.Assertions.SourceGenerator.Generators;

namespace TUnit.Assertions.SourceGenerator.Tests;

/// <summary>
/// Pins what <see cref="AssertionExtensionGenerator"/> emits for
/// <c>[AssertionExtension(NegatedMethodName = "...")]</c>: the negated method must construct the
/// assertion with <c>negated: true</c>, not just rename the positive one, and a class that cannot
/// receive the flag must be reported rather than given a method that silently asserts the positive.
/// </summary>
internal class NegatedAssertionExtensionTests
{
    private const string NegatableSource =
        """
        using System.Threading.Tasks;
        using TUnit.Assertions.Attributes;
        using TUnit.Assertions.Core;

        namespace Negation;

        [AssertionExtension("IsTrue", NegatedMethodName = "IsFalse")]
        public class TruthAssertion : Assertion<bool>
        {
            private readonly bool _negated;

            public TruthAssertion(AssertionContext<bool> context, bool negated = false) : base(context)
            {
                _negated = negated;
            }

            protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<bool> metadata)
                => Task.FromResult(metadata.Value != _negated ? AssertionResult.Passed : AssertionResult.Failed("wrong"));

            protected override string GetExpectation() => _negated ? "to be false" : "to be true";
        }
        """;

    private const string NonNegatableSource =
        """
        using System.Threading.Tasks;
        using TUnit.Assertions.Attributes;
        using TUnit.Assertions.Core;

        namespace Negation;

        [AssertionExtension("IsTrue", NegatedMethodName = "IsFalse")]
        public class TruthAssertion : Assertion<bool>
        {
            public TruthAssertion(AssertionContext<bool> context) : base(context)
            {
            }

            protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<bool> metadata)
                => Task.FromResult(AssertionResult.Passed);

            protected override string GetExpectation() => "to be true";
        }
        """;

    [Test]
    public async Task Negated_Method_Constructs_The_Assertion_With_Negation()
    {
        var (sources, diagnostics) = AssertionMethodGeneratorRunner.Run<AssertionExtensionGenerator>(NegatableSource);

        await Assert.That(diagnostics).IsEmpty();

        var extensions = sources.Single();

        // The two methods must differ in the argument they pass, not only in their name. Before this
        // was fixed both read `new TruthAssertion(source.Context)`, so IsFalse asserted that the value
        // was true: a test using it was green whatever the value was.
        await Assert.That(extensions).Contains("public static TruthAssertion IsTrue(this IAssertionSource<bool> source)");
        await Assert.That(extensions).Contains("return new TruthAssertion(source.Context, negated: false);");
        await Assert.That(extensions).Contains("public static TruthAssertion IsFalse(this IAssertionSource<bool> source)");
        await Assert.That(extensions).Contains("return new TruthAssertion(source.Context, negated: true);");

        // The flag is the generator's to supply, so it is not a parameter of either method and gets
        // no CallerArgumentExpression companion.
        await Assert.That(extensions).DoesNotContain("bool negated");
        await Assert.That(extensions).DoesNotContain("negatedExpression");

        await CompileChecker.AssertNoErrors([NegatableSource, .. sources]);
    }

    [Test]
    public async Task Constructor_Without_A_Negation_Parameter_Is_Reported()
    {
        var (sources, diagnostics) = AssertionMethodGeneratorRunner.Run<AssertionExtensionGenerator>(NonNegatableSource);

        var diagnostic = diagnostics.Single(d => d.Id == "TUNITGEN009");
        await Assert.That(diagnostic.Severity).IsEqualTo(DiagnosticSeverity.Error);

        // Located on the attribute that asked for the negated method, in the compilation's own tree,
        // so #pragma and per-file .editorconfig severities apply and the IDE can navigate to it.
        await Assert.That(diagnostic.Location.IsInSource).IsTrue();
        await Assert.That(diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan))
            .IsEqualTo("""AssertionExtension("IsTrue", NegatedMethodName = "IsFalse")""");

        // The positive surface still generates; the negated name does not, because a method under it
        // could only construct the positive assertion.
        var extensions = sources.Single();
        await Assert.That(extensions).Contains("IsTrue(this IAssertionSource<bool> source)");
        await Assert.That(extensions).DoesNotContain("IsFalse");
    }

    private const string MixedConstructorsSource =
        """
        using System.Threading.Tasks;
        using TUnit.Assertions.Attributes;
        using TUnit.Assertions.Core;

        namespace Negation;

        [AssertionExtension("IsTrue", NegatedMethodName = "IsFalse")]
        public class TruthAssertion : Assertion<bool>
        {
            public TruthAssertion(AssertionContext<bool> context) : base(context)
            {
            }

            public TruthAssertion(AssertionContext<bool> context, bool negated) : base(context)
            {
            }

            protected override Task<AssertionResult> CheckAsync(EvaluationMetadata<bool> metadata)
                => Task.FromResult(AssertionResult.Passed);

            protected override string GetExpectation() => "to be true";
        }
        """;

    /// <summary>
    /// Negation support is a property of the class, not of one constructor. When one constructor
    /// lacks the parameter, the class is reported and every positive method keeps its full
    /// signature: trimming `negated` from the second constructor here would collapse both positive
    /// methods into the same signature, and the generated file would not compile.
    /// </summary>
    [Test]
    public async Task A_Class_Where_Only_Some_Constructors_Accept_Negation_Keeps_Distinct_Positive_Overloads()
    {
        var (sources, diagnostics) = AssertionMethodGeneratorRunner.Run<AssertionExtensionGenerator>(MixedConstructorsSource);

        await Assert.That(diagnostics.Single(d => d.Id == "TUNITGEN009").Severity).IsEqualTo(DiagnosticSeverity.Error);

        var extensions = sources.Single();
        await Assert.That(extensions).Contains("IsTrue(this IAssertionSource<bool> source)");
        await Assert.That(extensions).Contains("bool negated");
        await Assert.That(extensions).DoesNotContain("IsFalse");

        await CompileChecker.AssertNoErrors([MixedConstructorsSource, .. sources]);
    }
}
