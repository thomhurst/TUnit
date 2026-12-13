using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7785;

// An overriding test method inherits attributes from the methods it overrides in both modes,
// following AttributeUsage: Inherited = false is not inherited, and an attribute without AllowMultiple
// declared lower down hides the base one. As at run time, only the attribute class's own
// AttributeUsage counts, so a subclass without one gets the defaults and is inherited.

[AttributeUsage(AttributeTargets.Method)]
public class SingleMarkerAttribute(string value) : Attribute
{
    public string Value { get; } = value;
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class MultiMarkerAttribute(string value) : Attribute
{
    public string Value { get; } = value;
}

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public class NotInheritedMarkerAttribute : Attribute;

public class DerivedNotInheritedMarkerAttribute : NotInheritedMarkerAttribute;

public abstract class GrandBase
{
    [Category("FromGrandBase")]
    [MultiMarker("grand-base")]
    [SingleMarker("grand-base")]
    public virtual Task Run() => Task.CompletedTask;
}

public abstract class Base : GrandBase
{
    [Category("FromBase")]
    [Property("Origin", "Base")]
    [MultiMarker("base")]
    [NotInheritedMarker]
    [DerivedNotInheritedMarker]
    public override Task Run() => Task.CompletedTask;
}

[EngineTest(ExpectedResult.Pass)]
public class Derived : Base
{
    [Test]
    [SingleMarker("derived")]
    public override async Task Run()
    {
        var details = TestContext.Current!.Metadata.TestDetails;

        await Assert.That(details.Categories).Contains("FromBase");
        await Assert.That(details.Categories).Contains("FromGrandBase");
        await Assert.That(details.CustomProperties["Origin"]).IsEquivalentTo(["Base"]);
        await Assert.That(details.GetAttributes<MultiMarkerAttribute>().Select(a => a.Value))
            .IsEquivalentTo(["base", "grand-base"]);
        await Assert.That(details.GetAttributes<SingleMarkerAttribute>().Select(a => a.Value))
            .IsEquivalentTo(["derived"]);
        await Assert.That(details.GetAttributes<NotInheritedMarkerAttribute>()).IsEmpty();
        await Assert.That(details.GetAttributes<DerivedNotInheritedMarkerAttribute>()).Count().IsEqualTo(1);
    }
}

// Inherited without the test method declaring any attribute of its own besides [Test].
[EngineTest(ExpectedResult.Pass)]
public class DerivedWithoutOwnAttributes : GrandBase
{
    [Test]
    public override async Task Run()
    {
        var categories = TestContext.Current!.Metadata.TestDetails.Categories;
        await Assert.That(categories).Contains("FromGrandBase");
        await Assert.That(categories).DoesNotContain("FromBase");
    }
}
