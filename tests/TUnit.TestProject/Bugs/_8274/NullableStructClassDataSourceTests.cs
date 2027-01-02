using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8274;

[EngineTest(ExpectedResult.Pass)]
public class NullableStructClassDataSourceTests
{
    [ClassDataSource<ChildValue?>]
    public ChildValue? NullableValue { get; set; }

    [ClassDataSource<ChildValue>]
    public ChildValue NonNullableValue { get; set; }

    [Test]
    public async Task Nullable_Struct_Property_Is_Created()
    {
        await Assert.That(NullableValue).IsNotNull();
        await Assert.That(NullableValue!.Value.X).IsEqualTo(7);
    }

    [Test]
    public async Task Non_Nullable_Struct_Property_Is_Created()
    {
        await Assert.That(NonNullableValue.X).IsEqualTo(7);
    }

    public struct ChildValue
    {
        public int X;

        public ChildValue()
        {
            X = 7;
        }
    }
}
