namespace TUnit.TestProject.Library.SameName;

// The InternalOnly and NoTypeReference libraries both declare this exact type and hook.
internal static class SameNameSessionHooks
{
    public static int BeforeTestSessionCount { get; private set; }

    [Before(TestSession)]
    public static void BeforeTestSession()
    {
        BeforeTestSessionCount++;
    }
}
