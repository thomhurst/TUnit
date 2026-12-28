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
End Class
