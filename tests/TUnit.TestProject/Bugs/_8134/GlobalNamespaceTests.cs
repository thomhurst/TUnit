using TUnit.TestProject.Attributes;

// Deliberately declared in the global namespace: source-generated and reflection mode must give these tests
// the same ids (#8134).
#pragma warning disable CA1050 // Declare types in namespaces

[EngineTest(ExpectedResult.Pass)]
public class Issue8134GlobalNamespaceTests
{
    [Test]
    public async Task Id_Has_An_Empty_Namespace()
    {
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo(".Issue8134GlobalNamespaceTests.1.1.Id_Has_An_Empty_Namespace.1.1.0");
    }

    [EngineTest(ExpectedResult.Pass)]
    public class Nested
    {
        [Test]
        public async Task Nested_Id_Has_An_Empty_Namespace()
        {
            await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
                .IsEqualTo(".Issue8134GlobalNamespaceTests+Nested.1.1.Nested_Id_Has_An_Empty_Namespace.1.1.0");
        }
    }
}

[EngineTest(ExpectedResult.Pass)]
[GenerateGenericTest(typeof(int))]
public class Issue8134GlobalNamespaceGenericTests<T>
{
    [Test]
    public async Task Generic_Id_Has_An_Empty_Namespace()
    {
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo(".Issue8134GlobalNamespaceGenericTests<System.Int32>.1.1.Generic_Id_Has_An_Empty_Namespace.1.1.0");
    }
}
