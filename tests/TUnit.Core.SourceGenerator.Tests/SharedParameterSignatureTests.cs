using System.Text.RegularExpressions;

namespace TUnit.Core.SourceGenerator.Tests;

internal class SharedParameterSignatureTests : TestsBase
{
    [Test]
    public Task Test() => RunTest(Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.TestProject",
            "SharedParameterSignatureTests.cs"),
        async generatedFiles =>
        {
            var generated = string.Join(Environment.NewLine, generatedFiles);

            // (int value, string text) is used by three tests and (int value) by two, so the class gets two
            // signature factories and no more. Numbering follows first use, which is declaration order.
            await Assert.That(Count(generated, @"private static global::TUnit\.Core\.ParameterMetadata\[\] __Sig0\(\)")).IsEqualTo(1);
            await Assert.That(Count(generated, @"private static global::TUnit\.Core\.ParameterMetadata\[\] __Sig1\(\)")).IsEqualTo(1);
            await Assert.That(generated).DoesNotContain("__Sig2()");

            await Assert.That(generated).Contains("__Sig0() => new global::TUnit.Core.ParameterMetadata[]");
            await Assert.That(Count(generated, @"""Shared_Signature_(First|Second|Third)"", false, __Sig0\(\)\)")).IsEqualTo(3);
            await Assert.That(Count(generated, @"__Sig1\(\)\)")).IsEqualTo(2);

            // Each factory builds a new array of new ParameterMetadata every call; nothing is cached in a field.
            await Assert.That(generated).DoesNotContain("__Sig0;");
            await Assert.That(generated).DoesNotContain("= __Sig0");

            // A signature only one test in the class uses is not worth a method, so it stays inline.
            await Assert.That(generated).Contains(
                "\"Unique_Signature\", false, new global::TUnit.Core.ParameterMetadata[]");

            // The single-test class has nothing to share and keeps its inline array.
            await Assert.That(generated).Contains(
                "\"Only_Test\", false, new global::TUnit.Core.ParameterMetadata[]");
        });

    private static int Count(string text, string pattern) => Regex.Matches(text, pattern).Count;
}
