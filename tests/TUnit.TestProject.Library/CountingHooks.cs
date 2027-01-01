namespace TUnit.TestProject.Library;

/// <summary>
/// Base class whose hook counts its runs, so a derived test can prove the hook was registered only once.
/// </summary>
public abstract class CountingHooks
{
    protected int BeforeTestCount { get; private set; }

    [Before(Test)]
    public void CountBeforeTest()
    {
        BeforeTestCount++;
    }
}
