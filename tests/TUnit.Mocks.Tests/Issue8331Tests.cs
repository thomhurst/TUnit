using TUnit.Mocks;

namespace TUnit.Mocks.Tests;

public class NullableGenericService
{
    public virtual T? Find<T>(params object?[]? keyValues) => default;

    public virtual T? Echo<T>(T? value) => value;

    public virtual T? EchoStruct<T>(T? value) where T : struct => value;
}

public abstract class AbstractNullableGenericService
{
    public abstract T? Find<T>(int id);
}

public class Issue8331Tests
{
    [Test]
    public async Task Unconstrained_Nullable_Return_Is_Set_Up_And_Verified()
    {
        var mock = NullableGenericService.Mock();
        mock.Echo<string>("in").Returns("out");
        mock.Echo<int>(1).Returns(2);

        await Assert.That(mock.Object.Echo<string>("in")).IsEqualTo("out");
        await Assert.That(mock.Object.Echo(1)).IsEqualTo(2);
        mock.Echo<string>("in").WasCalled(Times.Once);
        mock.Echo<int>(1).WasCalled(Times.Once);
    }

    [Test]
    public async Task Unconfigured_Overrides_Call_The_Base_Method()
    {
        var mock = NullableGenericService.Mock();

        await Assert.That(mock.Object.Find<string>("key")).IsNull();
        await Assert.That(mock.Object.Echo("same")).IsEqualTo("same");
        await Assert.That(mock.Object.EchoStruct<int>(5)).IsEqualTo(5);
    }

    [Test]
    public async Task Abstract_Method_Is_Set_Up_And_Verified()
    {
        var mock = AbstractNullableGenericService.Mock();
        mock.Find<string>(1).Returns("found");

        await Assert.That(mock.Object.Find<string>(1)).IsEqualTo("found");
        mock.Find<string>(1).WasCalled(Times.Once);
    }

    [Test]
    public async Task Wrapped_Instance_Is_Set_Up_And_Falls_Back()
    {
        var mock = Mock.Wrap(new NullableGenericService());
        mock.Echo<string>("in").Returns("out");

        await Assert.That(mock.Object.Echo<string>("in")).IsEqualTo("out");
        await Assert.That(mock.Object.Echo<string>("other")).IsEqualTo("other");
    }
}
