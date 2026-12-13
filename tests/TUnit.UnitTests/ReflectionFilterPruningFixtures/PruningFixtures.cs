namespace TUnit.UnitTests.ReflectionFilterPruningFixtures;

// Fixture classes for ReflectionFilterPruningTests: type selection reads only the [DependsOn] attributes, so the
// classes have no [Test] methods and add no tests to this project.

public class PruningDependent
{
    [DependsOn(typeof(PruningMiddle), nameof(PruningMiddle.Run))]
    public void Run()
    {
    }
}

[DependsOn(typeof(PruningGenericRoot<>))]
public class PruningMiddle
{
    public void Run()
    {
    }
}

public class PruningGenericRoot<T>
{
    public void Run()
    {
    }
}

public class PruningClosedGenericChild : PruningGenericRoot<int>;

public class PruningUnrelated
{
    public void Run()
    {
    }
}

public class PruningGenericOuter<T>
{
    public class Inner
    {
        public void Run()
        {
        }
    }
}

public class PruningRuntimeDependency
{
    public void Run()
    {
    }
}
