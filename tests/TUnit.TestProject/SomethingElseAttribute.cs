using TUnit.Core.Interfaces;

namespace TUnit.TestProject;

public class SomethingElseAttribute : Attribute, ITestStartEventReceiver
{
    public ValueTask OnTestStart(TestContext testContext, CancellationToken cancellationToken)
    {
        return default(ValueTask);
    }

    public int Order => 0;
}
