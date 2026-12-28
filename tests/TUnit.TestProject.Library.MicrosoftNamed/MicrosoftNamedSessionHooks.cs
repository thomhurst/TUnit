namespace TUnit.TestProject.Library.MicrosoftNamed;

// No code references this library; the tests read the counter through reflection.
internal static class MicrosoftNamedSessionHooks
{
    public static int BeforeTestSessionCount { get; private set; }

    [Before(TestSession)]
    public static void BeforeTestSession()
    {
        BeforeTestSessionCount++;
    }
}
