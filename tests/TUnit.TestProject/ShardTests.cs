namespace TUnit.TestProject;

public class ShardRoot
{
    [Test]
    public void Prerequisite() { }
}

public class ShardLeft
{
    [Test, Category("ShardSample"), DependsOn<ShardRoot>(nameof(ShardRoot.Prerequisite))]
    public void Left() { }
}

public class ShardRight
{
    [Test, Category("ShardSample"), DependsOn<ShardRoot>(nameof(ShardRoot.Prerequisite))]
    public void Right() { }
}

public class ShardIndependent
{
    [Test, Category("ShardSample")]
    public void First() { }

    [Test, Category("ShardSample")]
    public void Second() { }

    [Test]
    public void ExcludedByFilter() { }
}
