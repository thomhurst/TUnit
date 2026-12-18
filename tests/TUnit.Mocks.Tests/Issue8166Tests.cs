#if NET9_0_OR_GREATER
using TUnit.Mocks.Arguments;

namespace TUnit.Mocks.Tests;

/// <summary>
/// Regression tests for #8166: mocking an interface whose type parameter carries the
/// <c>allows ref struct</c> anti-constraint, such as <see cref="IComparer{T}"/> on .NET 10,
/// generated setup members that passed the type parameter to <c>Arg&lt;T&gt;</c> (CS9244).
/// </summary>
public class Issue8166Tests
{
    public interface IAntiConstrainedService<T> where T : allows ref struct
    {
        int Compare(T x, T y);
        T Create();
        void Accept(T value);
        string Name { get; set; }
        T Current { get; }
        int this[T key] { get; }
    }

    [Test]
    public async Task Comparer_Of_Int_Can_Be_Mocked_And_Configured()
    {
        var mock = Mock.Of<IComparer<int>>();
        mock.Compare(Any(), Any()).Returns(0);
        mock.Compare(1, 2).Returns(-1);

        await Assert.That(mock.Object.Compare(1, 2)).IsEqualTo(-1);
        await Assert.That(mock.Object.Compare(5, 5)).IsEqualTo(0);
        mock.Compare(1, 2).WasCalled(Times.Once);
    }

    [Test]
    public async Task AntiConstrained_Interface_Members_Can_Be_Configured()
    {
        var mock = IAntiConstrainedService<int>.Mock();
        mock.Compare(1, 2).Returns(-1);
        mock.Create().Returns(42);
        mock.Name.Returns("svc");
        mock.Current.Returns(9);
        mock.Item(3).Returns(30);

        mock.Object.Accept(7);

        await Assert.That(mock.Object.Compare(1, 2)).IsEqualTo(-1);
        await Assert.That(mock.Object.Create()).IsEqualTo(42);
        await Assert.That(mock.Object.Name).IsEqualTo("svc");
        await Assert.That(mock.Object.Current).IsEqualTo(9);
        await Assert.That(mock.Object[3]).IsEqualTo(30);
        mock.Accept(7).WasCalled(Times.Once);
    }
}
#endif
