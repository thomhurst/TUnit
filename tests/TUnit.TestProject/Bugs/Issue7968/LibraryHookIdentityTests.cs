using System.Reflection;
using TUnit.TestProject.Attributes;
using Assembly = System.Reflection.Assembly;

namespace TUnit.TestProject.Bugs.Issue7968;

/// <summary>
/// A library's hooks must be found whatever the library or its types are called: an assembly name with a
/// framework prefix does not make it a framework assembly, and two libraries can declare the same type.
/// </summary>
[EngineTest(ExpectedResult.Pass)]
public class LibraryHookIdentityTests
{
    [Test]
    [Arguments("Microsoft.TUnitTestProjectLibrary", "TUnit.TestProject.Library.MicrosoftNamed.MicrosoftNamedSessionHooks")]
    [Arguments("TUnit.TestProject.Library.InternalOnly", "TUnit.TestProject.Library.SameName.SameNameSessionHooks")]
    [Arguments("TUnit.TestProject.Library.NoTypeReference", "TUnit.TestProject.Library.SameName.SameNameSessionHooks")]
    public async Task Library_Session_Hook_Runs_Once(string assemblyName, string typeName)
    {
        var count = (int) Assembly.Load(assemblyName)
            .GetType(typeName, throwOnError: true)!
            .GetProperty("BeforeTestSessionCount", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

        await Assert.That(count).IsEqualTo(1);
    }
}
