using System.ComponentModel;
using Microsoft.Playwright;
using TUnit.Core;

namespace TUnit.Playwright;

public class PlaywrightTest : WorkerAwareTest
{
    /// <summary>
    /// The browser to launch. Defaults to the <c>BROWSER</c> environment variable
    /// (<c>chromium</c>, <c>firefox</c> or <c>webkit</c>), or <c>chromium</c> when it is unset.
    /// Override to pin a browser regardless of the environment.
    /// </summary>
    public virtual string BrowserName => PlaywrightEnvironment.DefaultBrowserName;
    public IBrowserType BrowserType => Playwright[BrowserName];

    // Started on first use, so a session without PlaywrightTest classes never starts the driver.
    // Assigned before startup does any work, so cleanup sees a startup that is still in flight.
    private static Task<IPlaywright>? _playwrightTask;
    private static readonly object PlaywrightTaskLock = new();

    public static IPlaywright Playwright { get; private set; } = null!;

    /// <summary>
    /// Starts the shared Playwright driver, or returns the task that already started it.
    /// </summary>
    public static Task PlaywrightSetup() => GetOrStartPlaywright();

    private static Task<IPlaywright> GetOrStartPlaywright()
    {
        var task = Volatile.Read(ref _playwrightTask);
        if (task is not null)
        {
            return task;
        }

        lock (PlaywrightTaskLock)
        {
            // Task.Run publishes the task before the driver process starts.
            return _playwrightTask ??= Task.Run(CreatePlaywrightAsync);
        }
    }

    /// <summary>
    /// Starts the driver before any test is constructed when the selected tests include a
    /// <see cref="PlaywrightTest"/> class, so field initializers can use <see cref="Playwright"/>.
    /// </summary>
    [Before(HookType.TestSession, "", 0)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Task PlaywrightSessionSetup(TestSessionContext context) =>
        context.TestClasses.Any(static testClass => typeof(PlaywrightTest).IsAssignableFrom(testClass.ClassType))
            ? PlaywrightSetup()
            : Task.CompletedTask;

    /// <summary>
    /// Starts the driver before a class's tests are constructed when the session hook did not
    /// see the class, such as one added with <c>AddDynamicTest</c> after the session started.
    /// Returns the completed startup task otherwise.
    /// </summary>
    [Before(HookType.Class, "", 0)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Task PlaywrightClassSetup() => PlaywrightSetup();

    private static async Task<IPlaywright> CreatePlaywrightAsync()
    {
        var playwright = await Microsoft.Playwright.Playwright.CreateAsync().ConfigureAwait(false);
        playwright.Selectors.SetTestIdAttribute("data-testid");
        Playwright = playwright;
        return playwright;
    }

    /// <summary>
    /// Disposes the shared Playwright driver. Waits for a startup that is still in flight,
    /// and does nothing when no test started the driver.
    /// </summary>
    [After(HookType.TestSession, "", 0)]
    public static async Task PlaywrightCleanup()
    {
        var task = Volatile.Read(ref _playwrightTask);
        if (task is null)
        {
            return;
        }

        IPlaywright playwright;
        try
        {
            playwright = await task.ConfigureAwait(false);
        }
        catch
        {
            // Startup failed and the setup hook already reported it; there is nothing to dispose.
            return;
        }

        playwright.Dispose();
    }

    public static void SetDefaultExpectTimeout(float timeout) => Microsoft.Playwright.Assertions.SetDefaultExpectTimeout(timeout);

    public ILocatorAssertions Expect(ILocator locator) => Microsoft.Playwright.Assertions.Expect(locator);

    public IPageAssertions Expect(IPage page) => Microsoft.Playwright.Assertions.Expect(page);

    public IAPIResponseAssertions Expect(IAPIResponse response) => Microsoft.Playwright.Assertions.Expect(response);
}
