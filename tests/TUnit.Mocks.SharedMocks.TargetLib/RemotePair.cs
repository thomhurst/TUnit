namespace TUnit.Mocks.SharedMocks.TargetLib
{
    public class RemotePair<TFirst, TSecond>
    {
        public RemotePair(string label) => Label = label;

        public string Label { get; }

        public virtual TFirst? First => default;

        public virtual TSecond? Second => default;
    }

    public class RemoteStructBox<T>
    {
        public RemoteStructBox(string label) => Label = label;

        public string Label { get; }

        public virtual T? Value => default;
    }
}

namespace TUnit.Mocks
{
    /// <summary>
    /// Stands in for an open extension whose receiver repeats a type parameter: it extends
    /// RemotePair&lt;int, int&gt; but not RemotePair&lt;int, string&gt;. A consumer mocking
    /// RemotePair&lt;int, string&gt; must still generate its own Mock(string): no generic fallback takes constructor arguments.
    /// The bodies are never called; only the overload shapes matter to the generator.
    /// </summary>
    public static class RemotePairOfSame_MockStaticExtension
    {
        extension<T>(global::TUnit.Mocks.SharedMocks.TargetLib.RemotePair<T, T>)
        {
            public static Mock<global::TUnit.Mocks.SharedMocks.TargetLib.RemotePair<T, T>> Mock(string label)
                => throw new System.NotSupportedException();
        }
    }

    /// <summary>
    /// Stands in for an open extension with a constraint: it extends RemoteStructBox&lt;int&gt; but
    /// not RemoteStructBox&lt;string&gt;. A consumer mocking RemoteStructBox&lt;string&gt; must still
    /// generate its own Mock(string).
    /// </summary>
    public static class RemoteStructBoxOfValue_MockStaticExtension
    {
        extension<T>(global::TUnit.Mocks.SharedMocks.TargetLib.RemoteStructBox<T>) where T : struct
        {
            public static Mock<global::TUnit.Mocks.SharedMocks.TargetLib.RemoteStructBox<T>> Mock(string label)
                => throw new System.NotSupportedException();
        }
    }
}
