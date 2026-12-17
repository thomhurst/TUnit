using TUnit.Core.PropertyInjection;

namespace TUnit.UnitTests;

public class PropertyInjectionPlanBuilderTests
{
    [Test]
    public async Task SourceGeneratedPlan_Handles_A_Property_Hiding_A_Different_Type()
    {
        var plan = PropertyInjectionPlanBuilder.BuildSourceGeneratedPlan(typeof(DerivedFixture));

        await Assert.That(plan.SourceGeneratedProperties).Count().IsEqualTo(1);
        await Assert.That(plan.SourceGeneratedProperties[0].PropertyType).IsEqualTo(typeof(string));
    }

    public class BaseFixture
    {
        public int Value { get; set; }
    }

    public class DerivedFixture : BaseFixture
    {
        [Arguments("derived")]
        public new string Value { get; set; } = null!;
    }
}
