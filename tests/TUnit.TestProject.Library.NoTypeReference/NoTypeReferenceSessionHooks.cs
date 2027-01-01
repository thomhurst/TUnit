namespace TUnit.TestProject.Library.NoTypeReference;

// Unlike the InternalOnly library (which has InternalsVisibleTo and is asserted directly), no code in
// TUnit.TestProject references any type from this assembly — not even the test that verifies it, which
// reads the flags below via reflection. The consumer's generated module initializer therefore has no
// typeof() anchor and no code reference to lean on (#7968): source-gen mode must load the assembly by
// name, and reflection mode must find it by probing the application directory.
internal static class NoTypeReferenceSessionHooks
{
    public static bool BeforeTestSessionWasExecuted { get; private set; }
    public static bool AfterTestSessionWasExecuted { get; private set; }

    [Before(TestSession)]
    public static Task BeforeTestSession()
    {
        BeforeTestSessionWasExecuted = true;
        return Task.CompletedTask;
    }

    [After(TestSession)]
    public static Task AfterTestSession()
    {
        AfterTestSessionWasExecuted = true;
        return Task.CompletedTask;
    }
}
