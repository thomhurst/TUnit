#pragma warning disable TUnitWIP0001

namespace TUnit.TestProject.Bugs._7969;

public class RuntimeDependencySetup
{
    internal static volatile bool Ran;

    [Test]
    public void Setup()
    {
        Ran = true;
    }
}

// The dynamic test's [DependsOn] exists only at run time, so a filter on this class must still keep RuntimeDependencySetup.
public class RuntimeDependencyDynamicTests
{
    [DynamicTestBuilder]
    public void Build(DynamicTestBuilderContext context)
    {
        context.AddTest(new DynamicTest<RuntimeDependencyDynamicTests>
        {
            TestMethod = @class => @class.RequiresSetup(),
            Attributes = [new DependsOnAttribute(typeof(RuntimeDependencySetup))]
        });
    }

    public void RequiresSetup()
    {
        if (!RuntimeDependencySetup.Ran)
        {
            throw new InvalidOperationException("RuntimeDependencySetup.Setup did not run first.");
        }
    }
}
