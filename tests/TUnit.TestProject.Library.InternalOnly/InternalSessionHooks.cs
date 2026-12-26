using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TUnit.TestProject")]

namespace TUnit.TestProject.Library.InternalOnly;

// Every type in this assembly is internal, so a consumer's generated module initializer has no
// type to anchor a typeof() on (#7968). Its hooks are only registered in time when the consumer
// loads the assembly by name and runs its module constructor before collecting global hooks.
internal static class InternalSessionHooks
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
