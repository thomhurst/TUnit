using System.Reflection;
using Assembly = System.Reflection.Assembly;
using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs.Issue7968;

/// <summary>
/// Companion to <see cref="InternalOnlyLibraryHookTests"/> for https://github.com/thomhurst/TUnit/issues/7968:
/// the test project references this hook library without ever using one of its types in code, so besides the
/// absence of a typeof() anchor there is no compile-time type reference to keep the library alive under
/// trimming either. Source-gen mode must initialize it by name through the generated loader, whose
/// [DynamicDependency] attributes root its hooks, and reflection mode must find it by probing the
/// application directory. The flags are read via reflection to keep the consumer free of type references.
/// Only the [Before(TestSession)] flag is asserted — a session-level [After] hook runs after every test,
/// so no test can observe it.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class NoTypeReferenceLibraryHookTests
{
    [Test]
    public async Task Verify_TestSession_Hook_In_Library_Without_Type_Reference_Executed()
    {
        var hooksType = Assembly.Load("TUnit.TestProject.Library.NoTypeReference")
            .GetType("TUnit.TestProject.Library.NoTypeReference.NoTypeReferenceSessionHooks", throwOnError: true)!;

        var beforeExecuted = (bool)hooksType.GetProperty("BeforeTestSessionWasExecuted", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        await Assert.That(beforeExecuted).IsTrue()
            .Because("[Before(TestSession)] hook in a referenced-but-never-used library should have executed");
    }
}
