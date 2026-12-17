using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8135;

/// <summary>
/// Source-generated and reflection mode give an inherited test the same id, whose suffix counts the
/// steps from the test class to the class that declares the test (#8135).
/// </summary>
public abstract class InheritedTestIdsBase
{
    [Test]
    public async Task Declared_In_Base()
    {
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo($"TUnit.TestProject.Bugs._8135.{GetType().Name}.1.1.Declared_In_Base.1.1.0_inherited{DepthOfBase}");
    }

    [Test]
    public virtual async Task Overridden_In_Middle()
    {
        await Assert.That(GetType()).IsEqualTo(typeof(InheritedTestIdsBase));
    }

    protected abstract int DepthOfBase { get; }
}

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class InheritedTestIdsMiddle : InheritedTestIdsBase
{
    protected override int DepthOfBase => 1;

    [Test]
    public override async Task Overridden_In_Middle()
    {
        var suffix = GetType() == typeof(InheritedTestIdsMiddle) ? "" : "_inherited1";

        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo($"TUnit.TestProject.Bugs._8135.{GetType().Name}.1.1.Overridden_In_Middle.1.1.0{suffix}");
    }
}

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class InheritedTestIdsDerived : InheritedTestIdsMiddle
{
    protected override int DepthOfBase => 2;

    [Test]
    public async Task Declared_In_Derived()
    {
        await Assert.That(TestContext.Current!.Metadata.TestDetails.TestId)
            .IsEqualTo("TUnit.TestProject.Bugs._8135.InheritedTestIdsDerived.1.1.Declared_In_Derived.1.1.0");
    }
}
