// Both classes share this file and namespace on purpose: see Issue7963Tests.
namespace TUnit.Mocks.Tests.Issue7963Scope;

public interface IPrivatelyScoped
{
    int Value();
}

// Declared before Sibling, so its call site is probed first: a probe memoized for the whole
// namespace would hand its answer (binds to an existing extension) to Sibling.
public static class PrivateScoped_MockStaticExtension
{
    extension(IPrivatelyScoped)
    {
        private static Mock<IPrivatelyScoped> Mock() => throw new NotSupportedException();
    }

    public static object CreateInside() => IPrivatelyScoped.Mock();
}

public static class Sibling
{
    public static IPrivatelyScoped Create()
    {
        var mock = IPrivatelyScoped.Mock();
        mock.Value().Returns(7);
        return mock.Object;
    }
}
