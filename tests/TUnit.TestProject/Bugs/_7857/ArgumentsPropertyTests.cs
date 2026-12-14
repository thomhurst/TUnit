using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._7857;

[EngineTest(ExpectedResult.Pass)]
[Arguments(1, Properties = ["Group=first"])]
[Arguments(2)]
public class ArgumentsPropertyTests(int group)
{
    [Test]
    [Property("Owner", "team")]
    [Arguments("one", Properties = ["Owner=alpha", "Owner=beta", "Data=a=b", "Empty=", "invalid", "=missing", "  =blank"])]
    [Arguments("two")]
    public async Task PropertiesAreScopedToTheProducingRows(string row)
    {
        var properties = TestContext.Current!.Metadata.TestDetails.CustomProperties;
        await Assert.That(properties.ContainsKey("Group")).IsEqualTo(group == 1);
        if (group == 1)
        {
            await Assert.That(properties["Group"]).IsEquivalentTo(["first"]);
        }

        if (row == "one")
        {
            await Assert.That(properties["Owner"]).IsEquivalentTo(["team", "alpha", "beta"]);
            await Assert.That(properties["Data"]).IsEquivalentTo(["a=b"]);
            await Assert.That(properties["Empty"]).IsEquivalentTo([""]);
            await Assert.That(properties.ContainsKey("invalid")).IsFalse();
            await Assert.That(properties.ContainsKey("")).IsFalse();
            await Assert.That(properties.ContainsKey("  ")).IsFalse();
        }
        else
        {
            await Assert.That(properties["Owner"]).IsEquivalentTo(["team"]);
            await Assert.That(properties.ContainsKey("Data")).IsFalse();
        }
    }

    [Test]
    [Arguments<int>(1, Properties = ["a=b::one::two"], PropertySeparator = "::")]
    [Arguments<int>(2, Properties = ["a=b::ignored"], PropertySeparator = "")]
    public async Task TypedRowsUseTheirOwnSeparator(int row)
    {
        var properties = TestContext.Current!.Metadata.TestDetails.CustomProperties;
        await Assert.That(properties.ContainsKey("a=b")).IsEqualTo(row == 1);
        if (row == 1)
        {
            await Assert.That(properties["a=b"]).IsEquivalentTo(["one::two"]);
        }
    }
}
