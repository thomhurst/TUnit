using TUnit.Core;

namespace TUnit.Playwright;

internal static class PlaywrightWorkerSessionHooks
{
    [Before(HookType.TestSession, "", 0)]
    public static Task InitializeWorkerDriverAsync(TestSessionContext context) =>
        context.TestClasses.Any(static testClass => typeof(PlaywrightTest).IsAssignableFrom(testClass.ClassType))
            ? PlaywrightTest.PlaywrightSetup()
            : Task.CompletedTask;
}
