using NSubstitute;
using TUnit.Core.Interfaces.SourceGenerator;
using TUnit.Core.PropertyInjection;

namespace TUnit.UnitTests;

public class PropertyInjectionPlanBuilderTests
{
    [Test]
    public async Task SourceGeneratedPlan_Handles_A_Property_Hiding_A_Different_Type()
    {
        // Supply metadata explicitly so this plan test also runs with source generation disabled.
        var source = Substitute.For<IPropertySource>();
        source.ShouldInitialize.Returns(true);
        source.GetPropertyMetadata().Returns(new PropertyInjectionMetadata[]
        {
            new()
            {
                PropertyName = nameof(DerivedFixture.Value), PropertyType = typeof(string),
                ContainingType = typeof(DerivedFixture), CreateDataSource = () => new ArgumentsAttribute("derived"),
                SetProperty = (instance, value) => ((DerivedFixture)instance).Value = (string)value!
            }
        });
        PropertySourceRegistry.Register(typeof(DerivedFixture), source);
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
