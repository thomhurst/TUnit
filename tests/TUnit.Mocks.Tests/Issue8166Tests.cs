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

    public readonly ref struct Payload(int value)
    {
        public int Value { get; } = value;
    }

    public delegate int Handler<T>(T value) where T : allows ref struct;

    // T only appears inside types that box safely, so the mock may still be closed over a ref struct.
    public interface IHandlerService<T> where T : allows ref struct
    {
        Handler<T>? Callback { get; set; }
        Func<T, int> Converter(string name);
        (int T, string Name) Describe();
    }

    // The outer mock keeps 'allows ref struct', but the returned interface takes T by value, so its
    // generated factory does not allow ref structs.
    public interface IComparerSource<T> where T : allows ref struct
    {
        IValueComparer<T> Comparer();
        IValueComparer<U> ComparerFor<U>() where U : allows ref struct;
        IValueComparer<T> CurrentComparer { get; }
    }

    // The outer mock drops 'allows ref struct' itself, so the returned interface is still auto-mocked.
    public interface IComparingSource<T> where T : allows ref struct
    {
        IValueComparer<T> Comparer();
        int Measure(T value);
    }

    public interface IValueComparer<T> where T : allows ref struct
    {
        int Compare(T x, T y);
    }

    public abstract class SeededBase<T> where T : allows ref struct
    {
        protected SeededBase(T seed) { }

        public abstract int Size();
    }

    [Test]
    public async Task Boxable_Uses_Keep_Ref_Struct_Type_Arguments_Available()
    {
        var mock = IHandlerService<Payload>.Mock();
        Handler<Payload> handler = payload => payload.Value * 2;
        mock.Callback.Returns(handler);
        mock.Describe().Returns((1, "payload"));

        await Assert.That(mock.Object.Callback!(new Payload(21))).IsEqualTo(42);
        await Assert.That(mock.Object.Describe().Name).IsEqualTo("payload");
    }

    [Test]
    public async Task Returned_Interface_Taking_Type_Parameter_By_Value_Compiles()
    {
        var mock = IComparerSource<int>.Mock();
        var comparer = IValueComparer<int>.Mock();
        comparer.Compare(1, 2).Returns(-1);
        mock.Comparer().Returns(comparer.Object);

        await Assert.That(mock.Object.Comparer().Compare(1, 2)).IsEqualTo(-1);

        // These members have no generated auto-mock factory; calling them must still not throw.
        _ = mock.Object.ComparerFor<string>();
        _ = mock.Object.CurrentComparer;
    }

    [Test]
    public async Task Returned_Interface_Is_Auto_Mocked_When_Type_Parameter_Cannot_Be_A_Ref_Struct()
    {
        var mock = IComparingSource<int>.Mock();

        await Assert.That(mock.Object.Comparer()).IsNotNull();
    }

    [Test]
    public async Task Constructor_Value_Of_Type_Parameter_Compiles()
    {
        var mock = SeededBase<int>.Mock(5);
        mock.Size().Returns(3);

        await Assert.That(mock.Object.Size()).IsEqualTo(3);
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
