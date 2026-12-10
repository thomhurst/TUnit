using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7430;

// Instance hooks declared on an open generic class run for each closed instance, including hooks on a
// generic base class and a hook whose name has a non-hook overload. Generated
// mode binds them without reflecting over instance.GetType(), which Native AOT cannot analyse.

public abstract class GenericHookBase<T>
{
    public List<string> Calls { get; } = [];

    [Before(Test)]
    public void TypeSetup() => Calls.Add($"type:{typeof(T).Name}");

    [Before(Test)]
    public Task Setup(TestContext context)
    {
        Calls.Add($"context:{context.Metadata.TestName}");
        return Task.CompletedTask;
    }

    // Not a hook: an overload the generated lookup must not confuse with the hook above.
    public void Setup(int value) => Calls.Add($"overload:{value}");
}

[EngineTest(ExpectedResult.Pass)]
public class ClosedDerivedHookTests : GenericHookBase<int>
{
    [Test]
    public async Task Base_Hooks_Ran()
    {
        await Assert.That(Calls).IsEquivalentTo(["type:Int32", "context:Base_Hooks_Ran"]);
    }
}

[EngineTest(ExpectedResult.Pass)]
[Arguments("text")]
public class GenericClassHookTests<T>(T value)
{
    private readonly List<string> _calls = [];

    [Before(Test)]
    public async ValueTask Setup(CancellationToken cancellationToken)
    {
        await Task.Yield();
        _calls.Add($"setup:{value}");
    }

    [Test]
    public async Task Hook_Ran()
    {
        await Assert.That(_calls).IsEquivalentTo(["setup:text"]);
    }
}
