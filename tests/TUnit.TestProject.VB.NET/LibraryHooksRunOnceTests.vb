Imports TUnit.Assertions
Imports TUnit.Assertions.Extensions
Imports TUnit.Core
Imports TUnit.TestProject.Library

' This project has no generated code, so it runs in reflection mode, but the C# library it references does.
' The library's module initializer must not register its hooks again next to the reflection-discovered ones.
Public Class LibraryHooksRunOnceTests
    Inherits CountingHooks

    <Test>
    Public Async Function Library_Hook_Runs_Once() As Task
        Await Assert.That(BeforeTestCount).IsEqualTo(1)
    End Function

    ' Nothing here references these libraries in code, so only the application directory probe finds them.
    <Test>
    <Arguments("Microsoft.TUnitTestProjectLibrary", "TUnit.TestProject.Library.MicrosoftNamed.MicrosoftNamedSessionHooks")>
    <Arguments("TUnit.TestProject.Library.InternalOnly", "TUnit.TestProject.Library.SameName.SameNameSessionHooks")>
    <Arguments("TUnit.TestProject.Library.NoTypeReference", "TUnit.TestProject.Library.SameName.SameNameSessionHooks")>
    Public Async Function Unreferenced_Library_Session_Hook_Runs_Once(assemblyName As String, typeName As String) As Task
        Dim hooks = System.Reflection.Assembly.Load(assemblyName).GetType(typeName, throwOnError:=True)
        Dim count = CInt(hooks.GetProperty("BeforeTestSessionCount").GetValue(Nothing))

        Await Assert.That(count).IsEqualTo(1)
    End Function
End Class
