using TUnit.TestProject.Attributes;

namespace TUnit.TestProject;

/// <summary>
/// Tests whose parameter signatures repeat within one class. The generator writes one
/// <c>__SigN()</c> factory per distinct signature and has every entry with that signature call it, so the
/// <c>ParameterMetadata[]</c> expression is bound and emitted once instead of once per test.
///
/// The factory must hand out a fresh array of fresh instances on every call.
/// <c>ParameterMetadataFactory.Attach</c> writes a resolver and a position into the elements it is given, so if
/// the entries shared one array the last test to attach would own all of it and the others would resolve to its
/// <c>MethodInfo</c>. Each test below therefore asserts that its own parameters point back at itself.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class SharedParameterSignatureTests
{
    [Test]
    [Arguments(1, "one")]
    public async Task Shared_Signature_First(int value, string text)
    {
        var parameters = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters;

        await Assert.That(parameters[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Signature_First));
        await Assert.That(parameters[1].ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Signature_First));
        await Assert.That(parameters[0].ReflectionInfo.Name).IsEqualTo(nameof(value));
        await Assert.That(parameters[1].ReflectionInfo.Name).IsEqualTo(nameof(text));
    }

    [Test]
    [Arguments(2, "two")]
    public async Task Shared_Signature_Second(int value, string text)
    {
        var parameters = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters;

        await Assert.That(parameters[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Signature_Second));
        await Assert.That(parameters[1].ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Signature_Second));
        await Assert.That(parameters[0].ReflectionInfo.Name).IsEqualTo(nameof(value));
        await Assert.That(parameters[1].ReflectionInfo.Name).IsEqualTo(nameof(text));
    }

    [Test]
    [Arguments(3, "three")]
    public async Task Shared_Signature_Third(int value, string text)
    {
        var parameters = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters;

        await Assert.That(parameters[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Signature_Third));
        await Assert.That(parameters[1].ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Signature_Third));
    }

    [Test]
    [Arguments(4)]
    internal async Task Shared_NonPublic_First(int value)
    {
        var parameter = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters[0];

        await Assert.That(parameter.ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_NonPublic_First));
        await Assert.That(parameter.ReflectionInfo.Name).IsEqualTo(nameof(value));
    }

    [Test]
    [Arguments(5)]
    internal async Task Shared_NonPublic_Second(int value)
    {
        var parameter = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters[0];

        await Assert.That(parameter.ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_NonPublic_Second));
        await Assert.That(parameter.ReflectionInfo.Name).IsEqualTo(nameof(value));
    }

    /// <summary>
    /// The only test in this class with this signature, so its array expression stays where it was, inline in
    /// the entry.
    /// </summary>
    [Test]
    [Arguments(6.5)]
    public async Task Unique_Signature(double measurement)
    {
        var parameter = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters[0];

        await Assert.That(parameter.ReflectionInfo.Member.Name).IsEqualTo(nameof(Unique_Signature));
        await Assert.That(parameter.ReflectionInfo.Name).IsEqualTo(nameof(measurement));
    }

    /// <summary>
    /// Generic test methods. Each one is emitted into its own generated class with a single MethodMetadata, so
    /// they never reach the per-class signature table; they are here to prove the two paths still agree.
    /// </summary>
    [EngineTest(ExpectedResult.Pass)]
    public class Generic
    {
        [Test]
        [Arguments(7)]
        public async Task Shared_Generic_First<T>(T value)
        {
            var parameter = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters[0];

            await Assert.That(parameter.ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Generic_First));
            await Assert.That(parameter.ReflectionInfo.Name).IsEqualTo(nameof(value));
        }

        [Test]
        [Arguments(8)]
        public async Task Shared_Generic_Second<T>(T value)
        {
            var parameter = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters[0];

            await Assert.That(parameter.ReflectionInfo.Member.Name).IsEqualTo(nameof(Shared_Generic_Second));
            await Assert.That(parameter.ReflectionInfo.Name).IsEqualTo(nameof(value));
        }
    }

    /// <summary>
    /// A class whose only test takes parameters: nothing to share, so the class gets no signature table at all.
    /// </summary>
    [EngineTest(ExpectedResult.Pass)]
    public class SingleTest
    {
        [Test]
        [Arguments(9, "nine")]
        public async Task Only_Test(int value, string text)
        {
            var parameters = TestContext.Current!.Metadata.TestDetails.MethodMetadata.Parameters;

            await Assert.That(parameters[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(Only_Test));
            await Assert.That(parameters[1].ReflectionInfo.Name).IsEqualTo(nameof(text));
        }
    }
}
