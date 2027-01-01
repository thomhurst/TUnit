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

            // CreateData attaches the parameters of public methods. The two tests that use __Sig1 are internal,
            // so they keep Create and an attach call of their own.
            await Assert.That(generated).Contains("__Sig0() => new global::TUnit.Core.ParameterMetadata[]");
            await Assert.That(Count(generated, @"__builder\.CreateData\(""Shared_Signature_(First|Second|Third)"", .*, null, __Sig0\(\),")).IsEqualTo(3);
            await Assert.That(Count(generated, @"__Sig1\(\)\)")).IsEqualTo(2);

            // Each factory builds a new array of new ParameterMetadata every call; nothing is cached in a field.
            await Assert.That(generated).DoesNotContain("__Sig0;");
            await Assert.That(generated).DoesNotContain("= __Sig0");

            // A signature only one test in the class uses is not worth a method, so it stays inline.
            await Assert.That(Count(generated, @"__builder\.CreateData\(""Unique_Signature"", .*, null, new global::TUnit\.Core\.ParameterMetadata\[\]")).IsEqualTo(1);

            // The single-test class has nothing to share and keeps its inline array.
            await Assert.That(Count(generated, @"__builder\.CreateData\(""Only_Test"", .*, null, new global::TUnit\.Core\.ParameterMetadata\[\]")).IsEqualTo(1);
        });

    private static int Count(string text, string pattern) => Regex.Matches(text, pattern).Count;
}
