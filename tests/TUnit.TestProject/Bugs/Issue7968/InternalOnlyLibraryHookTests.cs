using TUnit.TestProject.Attributes;
using TUnit.TestProject.Library.InternalOnly;

namespace TUnit.TestProject.Bugs.Issue7968;

/// <summary>
/// Reproduction test for https://github.com/thomhurst/TUnit/issues/7968
/// Tests that [Before(TestSession)] hooks in a referenced library whose types are ALL internal
/// are executed. Unlike issue #4583's library, this one gives the consumer's generated module
/// initializer no type to anchor a typeof() on, so the assembly must be loaded by name.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class InternalOnlyLibraryHookTests
{
    [Test]
    public async Task Verify_TestSession_Hook_In_Internal_Only_Library_Executed()
    {
        await Assert.That(InternalSessionHooks.BeforeTestSessionWasExecuted).IsTrue()
            .Because("[Before(TestSession)] hook in an internal-only referenced library should have executed");
    }
}
