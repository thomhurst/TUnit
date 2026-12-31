using System.Runtime.CompilerServices;
using TUnit.Assertions.Enums;
using TUnit.Core;
using TUnit.Core.Enums;

namespace TUnit.UnitTests;

/// <summary>
/// The reflective walk is only taken where dynamic code is unavailable, so no job on this
/// repository runs it: these tests call it directly, which is the only way to execute it on a
/// JIT runtime.
/// </summary>
/// <remarks>
/// A row must be read through the enumerator interface belonging to the very
/// <see cref="IAsyncEnumerable{T}"/> whose <c>GetAsyncEnumerator</c> produced the enumerator.
/// Choosing the enumerator interface separately, by scanning the enumerator's own interfaces,
/// is a second and independent choice: for an enumerator that implements
/// <see cref="IAsyncEnumerator{T}"/> for more than one <c>T</c> the two can disagree, and which
/// of them <c>GetInterfaces</c> returns first is not specified. The source below is an
/// <c>IAsyncEnumerable&lt;string&gt;</c> either way, so its rows are strings either way.
/// </remarks>
public class AsyncDataSourceReflectiveEnumerationTests
{
    private static DataGeneratorMetadata Metadata() => new()
    {
        TestBuilderContext = null!,
        MembersToGenerate = [],
        TestInformation = null,
        Type = DataGeneratorType.TestParameters,
        TestSessionId = "reflective-enumeration-tests",
        TestClassInstance = null,
        ClassInstanceArguments = null
    };

    private static async Task<List<object?>> ReadReflectively(object source)
    {
        var rows = new List<object?>();

        await foreach (var row in MethodDataSourceAttribute.EnumerateReflectively(source, CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }

    private static async Task<List<object?>> ReadThroughDataSource(object source)
    {
        var rows = new List<object?>();

        await foreach (var row in MethodDataSourceAttribute.GetRowsFromRuntimeValueAsync(source, Metadata()))
        {
            rows.Add((await row())?[0]);
        }

        return rows;
    }

    // Both enumerators below yield "first" and "second" through IAsyncEnumerator<string> and
    // 10 and 20 through IAsyncEnumerator<int>, with separate state, so reading the wrong one is
    // visible in the rows rather than only in their type. The two differ solely in the order
    // they declare the interfaces, so whichever order GetInterfaces reports, at least one of
    // them is read through the wrong interface by a walk that picks the first match.
    private sealed class RowsWithIntInterfaceFirst : IAsyncEnumerable<string>
    {
        public IAsyncEnumerator<string> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator();

        private sealed class Enumerator : IAsyncEnumerator<int>, IAsyncEnumerator<string>
        {
            private int _ints;
            private int _strings;

            int IAsyncEnumerator<int>.Current => _ints * 10;

            string IAsyncEnumerator<string>.Current => _strings == 1 ? "first" : "second";

            ValueTask<bool> IAsyncEnumerator<int>.MoveNextAsync() => new(++_ints <= 2);

            ValueTask<bool> IAsyncEnumerator<string>.MoveNextAsync() => new(++_strings <= 2);

            public ValueTask DisposeAsync() => default;
        }
    }

    private sealed class RowsWithStringInterfaceFirst : IAsyncEnumerable<string>
    {
        public IAsyncEnumerator<string> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator();

        private sealed class Enumerator : IAsyncEnumerator<string>, IAsyncEnumerator<int>
        {
            private int _ints;
            private int _strings;

            int IAsyncEnumerator<int>.Current => _ints * 10;

            string IAsyncEnumerator<string>.Current => _strings == 1 ? "first" : "second";

            ValueTask<bool> IAsyncEnumerator<int>.MoveNextAsync() => new(++_ints <= 2);

            ValueTask<bool> IAsyncEnumerator<string>.MoveNextAsync() => new(++_strings <= 2);

            public ValueTask DisposeAsync() => default;
        }
    }

    [Test]
    public async Task ReflectiveWalkReadsTheElementTypeOfTheEnumerableWhenIntComesFirst()
    {
        var rows = await ReadReflectively(new RowsWithIntInterfaceFirst());

        await Assert.That(rows).IsEquivalentTo(new object?[] { "first", "second" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReflectiveWalkReadsTheElementTypeOfTheEnumerableWhenStringComesFirst()
    {
        var rows = await ReadReflectively(new RowsWithStringInterfaceFirst());

        await Assert.That(rows).IsEquivalentTo(new object?[] { "first", "second" }, CollectionOrdering.Matching);
    }

    // The three shapes the end-to-end test project covers, read here as whole sequences: a
    // per-row test sees one value at a time and so cannot tell [1, 2] from [1, 1].
    private sealed class ExplicitlyImplemented : IAsyncEnumerable<int>
    {
        IAsyncEnumerator<int> IAsyncEnumerable<int>.GetAsyncEnumerator(CancellationToken cancellationToken)
            => Iterator().GetAsyncEnumerator(cancellationToken);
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

    private static async IAsyncEnumerable<int> Iterator([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return 1;
        yield return 2;
    }

    [Test]
    public async Task EveryShapeYieldsTheRowsInOrderThroughTheDelegatePath()
    {
        await Assert.That(await ReadThroughDataSource(new ExplicitlyImplemented())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
        await Assert.That(await ReadThroughDataSource(new StructEnumerated())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
        await Assert.That(await ReadThroughDataSource(Iterator())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task EveryShapeYieldsTheRowsInOrderThroughTheReflectiveWalk()
    {
        await Assert.That(await ReadReflectively(new ExplicitlyImplemented())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
        await Assert.That(await ReadReflectively(new StructEnumerated())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
        await Assert.That(await ReadReflectively(Iterator())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
    }

    // The row assertions above cannot observe the walk's finally block: the rows are the same
    // whether or not the enumerator is disposed, and the delegate-path disposal tests never reach
    // the reflective walk on a JIT runtime. This source counts DisposeAsync calls instead, through
    // one enumerator shape for both a full enumeration and an early break.
    private sealed class DisposalRecording : IAsyncEnumerable<int>
    {
        public int Disposals;

        public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator(this);

        private sealed class Enumerator(DisposalRecording owner) : IAsyncEnumerator<int>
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

            public ValueTask DisposeAsync()
            {
                owner.Disposals++;
                return default;
            }
        }
    }

    [Test]
    public async Task ReflectiveWalkDisposesTheEnumerator_AfterFullEnumerationAndAfterAnEarlyBreak()
    {
        var source = new DisposalRecording();

        await Assert.That(await ReadReflectively(source)).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
        await Assert.That(source.Disposals).IsEqualTo(1);

        await foreach (var _ in MethodDataSourceAttribute.EnumerateReflectively(source, CancellationToken.None))
        {
            break;
        }

        await Assert.That(source.Disposals).IsEqualTo(2);
    }

    // An AOT-only runtime cannot be simulated here, so the failing factory is injected. The two
    // failures are the two moments at which such a runtime reports that code for an element type
    // was never compiled: while creating the delegate, or at its first call.
    [Test]
    public async Task AdapterThatCannotBeCreatedFallsBackToTheReflectiveWalk()
    {
        var adapter = MethodDataSourceAttribute.CreateAdapterOrFallBack(
            typeof(StructEnumerated),
            static _ => throw new NotSupportedException("no code was generated"));

        await Assert.That(await Read(adapter, new StructEnumerated())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task AdapterThatCannotBeCalledFallsBackToTheReflectiveWalk()
    {
        var adapter = MethodDataSourceAttribute.CreateAdapterOrFallBack(
            typeof(StructEnumerated),
            static _ => static (_, _) => throw new NotSupportedException("no code was generated"));

        await Assert.That(await Read(adapter, new StructEnumerated())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
    }

    // Calling an async iterator only allocates it, so a runtime missing the code for its
    // MoveNext reports that at the first MoveNextAsync, after the call already succeeded.
    [Test]
    public async Task AdapterThatFailsAtItsFirstMoveNextFallsBackToTheReflectiveWalk()
    {
        var adapter = MethodDataSourceAttribute.CreateAdapterOrFallBack(
            typeof(StructEnumerated),
            static _ => static (_, _) => new FailsAtMoveNext());

        await Assert.That(adapter.Method.Name).IsEqualTo(nameof(MethodDataSourceAttribute.EnumerateReflectively));
        await Assert.That(await Read(adapter, new StructEnumerated())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
    }

    private sealed class FailsAtMoveNext : IAsyncEnumerable<object?>, IAsyncEnumerator<object?>
    {
        public object? Current => null;

        public IAsyncEnumerator<object?> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;

        public ValueTask<bool> MoveNextAsync() => throw new NotSupportedException("no code was generated");

        public ValueTask DisposeAsync() => default;
    }

    // The fallback yields the same rows, so a delegate path that stopped working would otherwise
    // go unnoticed and only cost the speed it exists for. The probe enumerates the delegate once,
    // which must neither reject it nor leave state behind, for a value-type and a reference-type
    // element alike.
    [Test]
    public async Task AdapterIsTheDelegateWhereDynamicCodeIsSupported()
    {
        var adapter = MethodDataSourceAttribute.CreateAdapterOrFallBack(
            typeof(StructEnumerated),
            MethodDataSourceAttribute.CreateDelegateAdapter);

        await Assert.That(adapter.Method.Name).IsEqualTo("EnumerateAsObjects");
        await Assert.That(await Read(adapter, new StructEnumerated())).IsEquivalentTo(new object?[] { 1, 2 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task AdapterIsTheDelegateForAReferenceTypeElement()
    {
        var adapter = MethodDataSourceAttribute.CreateAdapterOrFallBack(
            typeof(RowsWithIntInterfaceFirst),
            MethodDataSourceAttribute.CreateDelegateAdapter);

        await Assert.That(adapter.Method.Name).IsEqualTo("EnumerateAsObjects");
        await Assert.That(await Read(adapter, new RowsWithIntInterfaceFirst())).IsEquivalentTo(new object?[] { "first", "second" }, CollectionOrdering.Matching);
    }

    private static async Task<List<object?>> Read(
        Func<object, CancellationToken, IAsyncEnumerable<object?>> adapter,
        object source)
    {
        var rows = new List<object?>();

        await foreach (var row in adapter(source, CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }
}
