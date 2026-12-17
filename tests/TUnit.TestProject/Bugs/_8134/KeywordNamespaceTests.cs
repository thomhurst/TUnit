using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8134.@event;

[EngineTest(ExpectedResult.Pass)]
public class KeywordNamespaceTests
{
    [Test]
    public async Task Id_Does_Not_Escape_The_Keyword()
    {
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo("TUnit.TestProject.Bugs._8134.event.KeywordNamespaceTests.1.1.Id_Does_Not_Escape_The_Keyword.1.1.0");
    }
}
