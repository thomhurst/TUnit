#if NET9_0_OR_GREATER
using TUnit.Mocks.Arguments;

namespace TUnit.Mocks.Tests;

/// <summary>
/// Regression tests for #8169: a generic method whose own type parameter has the
/// <c>allows ref struct</c> anti-constraint generated an implementation that boxed the argument
/// (CS0029) and setup members that passed the type parameter to <c>Arg&lt;T&gt;</c> (CS9244).
/// Such a value is handled like a ref struct: it is matched with <c>RefStructArg&lt;T&gt;.Any</c>
/// and a method returning it returns the default.
/// </summary>
public class Issue8169Tests
{
    public readonly ref struct Payload(int value)
    {
        public int Value { get; } = value;
    }

    public interface IMeasurer
    {
        int Measure<U>(U value) where U : allows ref struct;
        void Accept<U>(string name, U value) where U : allows ref struct;
        U Create<U>() where U : allows ref struct;
    }

    public abstract class MeasurerBase
    {
        public abstract int Measure<U>(U value) where U : allows ref struct;
    }

    public class VirtualMeasurer
    {
        public virtual int Measure<U>(U value) where U : allows ref struct => -1;
        public virtual void Accept<U>(string name, U value) where U : allows ref struct { }

        // U cannot be inferred from the arguments, so pass-through must name it.
        public virtual string Describe<U>() where U : allows ref struct => typeof(U).Name;
    }

    [Test]
    public async Task Method_With_AntiConstrained_Type_Parameter_Can_Be_Configured()
    {
        var mock = IMeasurer.Mock();
        mock.Measure<int>(RefStructArg<int>.Any).Returns(5);
        mock.Measure<Payload>(RefStructArg<Payload>.Any).Returns(7);

        await Assert.That(mock.Object.Measure(42)).IsEqualTo(5);
        await Assert.That(mock.Object.Measure(new Payload(1))).IsEqualTo(7);
        await Assert.That(mock.Object.Measure("unconfigured")).IsEqualTo(0);
        mock.Measure<int>(RefStructArg<int>.Any).WasCalled(Times.Once);
        mock.Measure<Payload>(RefStructArg<Payload>.Any).WasCalled(Times.Once);
    }

    [Test]
    public async Task Other_Arguments_Are_Still_Matched()
    {
        var mock = IMeasurer.Mock();

        mock.Object.Accept("first", new Payload(1));
        mock.Object.Accept("second", 2);

        mock.Accept<Payload>("first", RefStructArg<Payload>.Any).WasCalled(Times.Once);
        mock.Accept<int>("second", RefStructArg<int>.Any).WasCalled(Times.Once);
        mock.Accept<int>("first", RefStructArg<int>.Any).WasNeverCalled();
        await Assert.That(mock.Object.Create<int>()).IsEqualTo(0);
    }

    [Test]
    public async Task Partial_Mock_Of_Abstract_Method_Can_Be_Configured()
    {
        var mock = MeasurerBase.Mock();
        mock.Measure<int>(RefStructArg<int>.Any).Returns(3);

        await Assert.That(mock.Object.Measure(1)).IsEqualTo(3);
        await Assert.That(mock.Object.Measure(new Payload(1))).IsEqualTo(0);
    }

    [Test]
    public async Task Virtual_Method_Setup_Only_Answers_Its_Own_Type_Argument()
    {
        // The value is never matched, so only the type argument tells these calls apart.
        var mock = VirtualMeasurer.Mock();
        mock.Measure<int>(RefStructArg<int>.Any).Returns(5);

        await Assert.That(mock.Object.Measure(1)).IsEqualTo(5);
        await Assert.That(mock.Object.Measure(new Payload(1))).IsEqualTo(-1);
        await Assert.That(mock.Object.Measure("text")).IsEqualTo(-1);
    }

    [Test]
    public async Task Virtual_Method_Verification_Only_Counts_Its_Own_Type_Argument()
    {
        var mock = VirtualMeasurer.Mock();

        mock.Object.Accept("name", new Payload(1));

        mock.Accept<int>("name", RefStructArg<int>.Any).WasNeverCalled();
        mock.Accept<Payload>("name", RefStructArg<Payload>.Any).WasCalled(Times.Once);
        await Assert.That(mock.Object.Measure(2)).IsEqualTo(-1);
    }

    [Test]
    public async Task Wrapped_Virtual_Method_Setup_Only_Answers_Its_Own_Type_Argument()
    {
        var mock = Mock.Wrap(new VirtualMeasurer());
        mock.Measure<int>(RefStructArg<int>.Any).Returns(5);

        await Assert.That(mock.Object.Measure(1)).IsEqualTo(5);
        await Assert.That(mock.Object.Measure(new Payload(1))).IsEqualTo(-1);
    }

    [Test]
    public async Task Wrapped_Virtual_Method_Passes_Its_Type_Argument_Through()
    {
        var mock = Mock.Wrap(new VirtualMeasurer());
        mock.Describe<int>().Returns("configured");

        await Assert.That(mock.Object.Describe<int>()).IsEqualTo("configured");
        await Assert.That(mock.Object.Describe<Payload>()).IsEqualTo(nameof(Payload));
    }
}
#endif
