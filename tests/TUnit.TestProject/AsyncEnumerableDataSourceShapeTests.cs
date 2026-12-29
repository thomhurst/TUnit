using System.Runtime.CompilerServices;
using TUnit.Assertions;

namespace TUnit.TestProject;

// A method data source returning IAsyncEnumerable<T> is enumerated through the interface, so the
// shapes that reflection over the concrete type reads differently must all behave the same: an
// explicitly implemented interface, a custom struct enumerator, and a compiler-generated iterator.
public class AsyncEnumerableDataSourceShapeTests
{
    private sealed class ExplicitlyImplemented : IAsyncEnumerable<int>
    {
        IAsyncEnumerator<int> IAsyncEnumerable<int>.GetAsyncEnumerator(CancellationToken cancellationToken)
            => Enumerate(cancellationToken).GetAsyncEnumerator(cancellationToken);

        private static async IAsyncEnumerable<int> Enumerate([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return 1;
            yield return 2;
        }
    }

    private sealed class StructEnumerated : IAsyncEnumerable<int>
    {
        public Enumerator GetAsyncEnumerator(CancellationToken cancellationToken = default) => new();

        IAsyncEnumerator<int> IAsyncEnumerable<int>.GetAsyncEnumerator(CancellationToken cancellationToken)
            => new Enumerator();

        public struct Enumerator : IAsyncEnumerator<int>
        {
            private int _index;

            public int Current { get; private set; }

            public ValueTask<bool> MoveNextAsync()
            {
                if (_index++ >= 2)
                {
                    return new ValueTask<bool>(false);
                }

                Current = _index;
                return new ValueTask<bool>(true);
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    public static IAsyncEnumerable<int> FromExplicitInterface() => new ExplicitlyImplemented();

    public static IAsyncEnumerable<int> FromStructEnumerator() => new StructEnumerated();

    public static async IAsyncEnumerable<int> FromIterator()
    {
        await Task.Yield();
        yield return 1;
        yield return 2;
    }

    // Declared as object, so the generated code cannot see that this yields rows asynchronously
    // and emits DataSourceFactories.FromRuntimeValue, which decides from the runtime value. That
    // is the one way source-generated mode — including Native AOT — reaches the same enumeration
    // the reflection-mode sources above use.
    public static object FromRuntimeValueTypedAsObject() => FromIterator();

    // A test with a parameter runs once per row and sees one value, so it can only say that the
    // value is one of the two the source yields; it cannot tell [1, 2] from [1, 1]. The engine
    // test pins the row count, and AsyncDataSourceReflectiveEnumerationTests in TUnit.UnitTests
    // reads each shape as a whole sequence and pins the order.
    [Test]
    [MethodDataSource(nameof(FromRuntimeValueTypedAsObject))]
    public async Task A_runtime_typed_source_yields_both_rows(int value)
    {
        await Assert.That(value).IsGreaterThanOrEqualTo(1);
        await Assert.That(value).IsLessThanOrEqualTo(2);
    }

    [Test]
    [MethodDataSource(nameof(FromExplicitInterface))]
    [MethodDataSource(nameof(FromStructEnumerator))]
    [MethodDataSource(nameof(FromIterator))]
    public async Task Every_shape_yields_both_rows(int value)
    {
        await Assert.That(value).IsGreaterThanOrEqualTo(1);
        await Assert.That(value).IsLessThanOrEqualTo(2);
    }
}
