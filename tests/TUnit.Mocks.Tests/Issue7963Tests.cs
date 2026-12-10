using TUnit.Mocks.SharedMocks.TargetLib;

namespace TUnit.Mocks.Tests;

/// <summary>
/// A referenced assembly already generates the public IRemoteClock.Mock() and IRemoteStore&lt;T&gt;.Mock()
/// extensions. This project must reuse them, not generate its own: a second copy makes every call
/// below ambiguous (CS0121), so a regression fails the build of this project. The referenced
/// RemoteEndpoint extension takes Mock() and Mock(string) but not Mock(int), so this project must
/// still generate its own: a regression there fails the build on RemoteEndpoint.Mock(8080). The
/// referenced RemoteBox&lt;int&gt; extension does not apply to RemoteBox&lt;string&gt;.
/// </summary>
public class Issue7963Tests
{
    [Test]
    public async Task Mock_Generated_By_A_Referenced_Assembly_Is_Reused()
    {
        var mock = IRemoteClock.Mock();
        mock.Now().Returns(42);

        IRemoteClock clock = mock.Object;

        await Assert.That(clock.Now()).IsEqualTo(42);
    }

    [Test]
    public async Task Generic_Mock_Generated_By_A_Referenced_Assembly_Is_Reused_Inside_A_Generic_Method()
    {
        IRemoteStore<string> store = CreateStore("value");

        await Assert.That(store.Load(1)).IsEqualTo("value");
    }

    [Test]
    public async Task Constructor_Overload_Missing_From_A_Visible_Extension_Is_Still_Generated()
    {
        var mock = RemoteEndpoint.Mock(8080);

        await Assert.That(mock.Object.Address).IsEqualTo("localhost:8080");
    }

    [Test]
    public async Task Overloads_The_Visible_Extension_Provides_Stay_Unambiguous_Alongside_Generated_Ones()
    {
        // Mock(int) above makes this project generate RemoteEndpoint's extension; the overloads the
        // referenced extension already declares must not be generated again (CS0121). Mock(string)
        // and Mock() bind to the referenced stand-in, whose bodies throw.
        await Assert.That(() => RemoteEndpoint.Mock("example.org")).Throws<NotSupportedException>();
        await Assert.That(() => RemoteEndpoint.Mock()).Throws<NotSupportedException>();
    }

    [Test]
    public async Task Extension_For_Another_Instantiation_Of_A_Generic_Class_Does_Not_Suppress_Generation()
    {
        // The referenced assembly generates RemoteBox<int>.Mock(string) only. RemoteBox<string>.Mock(string)
        // must still be generated here: no generic fallback takes constructor arguments, so a
        // regression fails the build on this line. RemoteBox<int>.Mock(string) keeps binding to the
        // referenced extension without ambiguity.
        var mock = RemoteBox<string>.Mock("text-box");
        mock.Value.Returns("boxed");

        await Assert.That(mock.Object.Label).IsEqualTo("text-box");
        await Assert.That(mock.Object.Value).IsEqualTo("boxed");
        await Assert.That(RemoteBox<int>.Mock("int-box").Object.Label).IsEqualTo("int-box");
    }

    [Test]
    public async Task Open_Extension_Repeating_A_Type_Parameter_Does_Not_Suppress_Other_Instantiations()
    {
        // The referenced extension<T>(RemotePair<T, T>) takes RemotePair<int, int> only.
        // Mock(string) for RemotePair<int, string> must still be generated here: no generic
        // fallback takes constructor arguments, so a regression fails the build on this line.
        var mock = RemotePair<int, string>.Mock("pair");
        mock.Second.Returns("second");

        await Assert.That(mock.Object.Label).IsEqualTo("pair");
        await Assert.That(mock.Object.Second).IsEqualTo("second");
        await Assert.That(() => RemotePair<int, int>.Mock("same")).Throws<NotSupportedException>();
    }

    [Test]
    public async Task Open_Extension_With_Unsatisfied_Constraint_Does_Not_Suppress_Generation()
    {
        // The referenced extension<T>(RemoteStructBox<T>) where T : struct does not take
        // RemoteStructBox<string>, so Mock(string) for it must still be generated here.
        var mock = RemoteStructBox<string>.Mock("text");
        mock.Value.Returns("boxed");

        await Assert.That(mock.Object.Label).IsEqualTo("text");
        await Assert.That(mock.Object.Value).IsEqualTo("boxed");
        await Assert.That(() => RemoteStructBox<int>.Mock("value")).Throws<NotSupportedException>();
    }

    [Test]
    public async Task Private_Extension_In_One_Class_Does_Not_Hide_Generation_From_A_Sibling()
    {
        // Issue7963Scope.PrivateScoped_MockStaticExtension binds IPrivatelyScoped.Mock() to its own
        // private member; the sibling below cannot see that member, so the generator must emit
        // the public extension for it, or Issue7963Scope.Sibling fails to build.
        await Assert.That(() => Issue7963Scope.PrivateScoped_MockStaticExtension.CreateInside()).Throws<NotSupportedException>();
        await Assert.That(Issue7963Scope.Sibling.Create().Value()).IsEqualTo(7);
    }

    private static IRemoteStore<T> CreateStore<T>(T value)
    {
        // The method's T is in scope only inside this method.
        var mock = IRemoteStore<T>.Mock();
        mock.Load(1).Returns(value);
        return mock.Object;
    }
}

/// <summary>
/// The referenced assembly generates open Mock() extensions whose constraints name a type nested in
/// a generic class (RemoteOuter&lt;int&gt;.Base, RemoteOuter&lt;TKey&gt;.Base). This project must
/// reuse them: generating its own copy makes the Mock() calls below ambiguous (CS0121). Mock.Of
/// builds a model for each type in this project, which is what made the generator emit a copy.
/// </summary>
public class Issue7963NestedConstraintTests
{
    [Test]
    public async Task Extension_Constrained_To_A_Closed_Nested_Type_Is_Reused()
    {
        var viaOf = Mock.Of<IRemoteHandler<RemoteIntEntity>>();
        var mock = IRemoteHandler<RemoteIntEntity>.Mock();

        await Assert.That(mock.Object.Handle(new RemoteIntEntity())).IsEqualTo(0);
        await Assert.That(viaOf.Object).IsNotNull();
    }

    [Test]
    public async Task Extension_Constrained_To_A_Nested_Type_Of_An_Inferred_Containing_Type_Is_Reused()
    {
        var viaOf = Mock.Of<IRemoteKeyedHandler<RemoteIntEntity, int>>();
        var mock = IRemoteKeyedHandler<RemoteIntEntity, int>.Mock();

        await Assert.That(mock.Object.Handle(new RemoteIntEntity(), 5)).IsEqualTo(0);
        await Assert.That(viaOf.Object).IsNotNull();
    }
}
