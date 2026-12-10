namespace TUnit.Mocks.SharedMocks.TargetLib
{
    public class RemoteEndpoint
    {
        public RemoteEndpoint(int port) => Address = $"localhost:{port}";

        public RemoteEndpoint(string host) => Address = host;

        public string Address { get; }

        public virtual string Describe() => Address;
    }
}

namespace TUnit.Mocks
{
    /// <summary>
    /// Stands in for an extension generated against an older RemoteEndpoint that had only the
    /// string constructor: it takes RemoteEndpoint.Mock() and RemoteEndpoint.Mock(string), but not
    /// RemoteEndpoint.Mock(int). A consumer calling Mock(int) must still generate its own overloads.
    /// The bodies are never called; only the overload shapes matter to the generator.
    /// </summary>
    public static class RemoteEndpoint_MockStaticExtension
    {
        extension(global::TUnit.Mocks.SharedMocks.TargetLib.RemoteEndpoint)
        {
            public static Mock<global::TUnit.Mocks.SharedMocks.TargetLib.RemoteEndpoint> Mock()
                => throw new System.NotSupportedException();

            public static Mock<global::TUnit.Mocks.SharedMocks.TargetLib.RemoteEndpoint> Mock(string host)
                => throw new System.NotSupportedException();
        }
    }
}
