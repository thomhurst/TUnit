using System.Collections.Concurrent;
using TUnit.Assertions.Abstractions;
using TUnit.Assertions.Adapters;
using TUnit.Assertions.Collections;

namespace TUnit.Assertions.Tests.Bugs;

/// <summary>
/// Regression tests for IsEmpty, HasSingleItem, HasAtLeast, HasAtMost, HasCount and HasCountBetween reading a lazy
/// sequence to its end: they hung on an endless sequence, threw when the sequence threw after the item that decides,
/// and IsEmpty read a sequence three times. A failure lists up to ten items and the number of the others: of a collection
/// in memory all of them, of a lazy sequence those counted up to 1000, with <c>...</c> when it goes on beyond them.
/// </summary>
public class Count_Assertion_Failure_Message_Tests
{
    private static async Task AssertMessage(Func<Task> assertion, string expectation, string actual)
    {
        var exception = await Assert.ThrowsAsync<AssertionException>(assertion);
        var lines = exception!.Message.Split(["\r\n", "\n"], StringSplitOptions.None);

        await Assert.That(lines[0]).IsEqualTo($"Expected {expectation}");
        await Assert.That(lines[1]).IsEqualTo($"but {actual}");
    }

    /// <summary>Endless for the assertions: one that reads to the end fails instead of running for minutes.</summary>
    private static IEnumerable<int> Endless()
    {
        for (var i = 1; i <= 1_000_000; i++)
        {
            yield return i;
        }

        throw new InvalidOperationException("read to the end");
    }

    private static IEnumerable<T> Iterate<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }

    private static IEnumerable<int> ThreeItemsThenThrows()
    {
        yield return 1;
        yield return 2;
        yield return 3;

        throw new InvalidOperationException("read too far");
    }

    private sealed class Unprintable
    {
        public override string ToString() => throw new InvalidOperationException("cannot be printed");
    }

    /// <summary>A collection that knows its count, but throws when it is read.</summary>
    private sealed class CountOnly(int count) : IReadOnlyCollection<int>
    {
        public int Count => count;

        public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException("cannot be read");

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A collection that another thread uses: it has another number of items by the time it is read.</summary>
    private sealed class ChangedAfterCounting(int count, int items) : IReadOnlyCollection<int>
    {
        public int Count => count;

        public IEnumerator<int> GetEnumerator() => Enumerable.Range(1, items).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CanceledWhenPrinted
    {
        public override string ToString() => throw new OperationCanceledException("printing");
    }

    /// <summary>A sequence of 0, 1, 2, ... that counts how often its Current is read, and throws there from an item on.</summary>
    private class CurrentCounting(
        int count, int throwsFrom, Exception? exception = null, bool throwsAtEnd = false, Exception? whenDisposed = null) : IEnumerable<int>
    {
        public int CurrentReads { get; private set; }

        public int Moves { get; private set; }

        public IEnumerator<int> GetEnumerator() => new Enumerator(this);

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(CurrentCounting owner) : IEnumerator<int>
        {
            private int _index = -1;

            public int Current
            {
                get
                {
                    owner.CurrentReads++;
                    return _index >= owner._throwsFrom ? throw owner._exception : _index;
                }
            }

            object System.Collections.IEnumerator.Current => Current;

            public bool MoveNext()
            {
                owner.Moves++;
                return ++_index < owner._count || (owner._throwsAtEnd ? throw new InvalidOperationException("end") : false);
            }

            public void Reset() => _index = -1;

            public void Dispose()
            {
                if (owner._whenDisposed is { } exception)
                {
                    throw exception;
                }
            }
        }

        private readonly int _count = count;

        private readonly int _throwsFrom = throwsFrom;

        private readonly Exception _exception = exception ?? new InvalidOperationException("current");

        private readonly bool _throwsAtEnd = throwsAtEnd;

        private readonly Exception? _whenDisposed = whenDisposed;
    }

    /// <summary>A collection that knows its count, with an item whose Current throws, or that throws at its end.</summary>
    private sealed class CollectionWhoseCurrentThrows(int count, int throwsFrom, bool throwsAtEnd = false)
        : CurrentCounting(count, throwsFrom, throwsAtEnd: throwsAtEnd), IReadOnlyCollection<int>
    {
        public int Count { get; } = count;
    }

    /// <summary>
    /// A sequence of 1, 2, 3, ... that throws when its enumerator is disposed, and optionally already after its last item.
    /// </summary>
    private class ThrowsWhenDisposed(int count, Exception? exception = null, Exception? atEnd = null) : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator() => new Enumerator(count, exception ?? new InvalidOperationException("disposed"), atEnd);

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(int last, Exception exception, Exception? atEnd) : IEnumerator<int>
        {
            public int Current { get; private set; }

            object System.Collections.IEnumerator.Current => Current;

            public bool MoveNext() => ++Current <= last || (atEnd is null ? false : throw atEnd);

            public void Reset() => Current = 0;

            public void Dispose() => throw exception;
        }
    }

    /// <summary>
    /// A collection that knows its count and throws when its enumerator is disposed, and optionally already instead of
    /// giving its last item.
    /// </summary>
    private sealed class CollectionThatThrowsWhenDisposed(int count, Exception? atLast = null) : ThrowsWhenDisposed(atLast is null ? count : count - 1, atEnd: atLast), IReadOnlyCollection<int>
    {
        public int Count { get; } = count;
    }

    /// <summary>An adapter of another library that counts by reading the sequence, and gives it only once.</summary>
    private sealed class CountingAdapter<T>(IEnumerable<T> source) : ICollectionAdapter<T>
    {
        private bool _taken;

        public int Count => source.Count();

        public bool IsEmpty => !source.Any();

        public string? Description => null;

        public IEnumerable<T> AsEnumerable()
        {
            if (_taken)
            {
                throw new InvalidOperationException("taken twice");
            }

            _taken = true;
            return source;
        }
    }

    /// <summary>An adapter with an index, whose items need not be enumerated to count them.</summary>
    private sealed class IndexedAdapter(int count) : ICollectionAdapter<int>, IIndexable<int>
    {
        public int Count => count;

        public int Length => count;

        public bool IsEmpty => count == 0;

        public string? Description => null;

        public int this[int index] => index;

        public IEnumerable<int> AsEnumerable() => throw new InvalidOperationException("enumerated");
    }

    private static IEnumerable<int> ThreeItemsThenCanceled()
    {
        yield return 1;
        yield return 2;
        yield return 3;

        throw new OperationCanceledException("canceled");
    }

    private static IEnumerable<int> FifteenItemsThenThrows()
    {
        for (var i = 1; i <= 15; i++)
        {
            yield return i;
        }

        throw new InvalidOperationException("read too far");
    }

    private static IEnumerable<int> EightItemsThenThrows()
    {
        for (var i = 1; i <= 8; i++)
        {
            yield return i;
        }

        throw new InvalidOperationException("read too far");
    }

    private static IEnumerable<T> Once<T>(params T[] items)
    {
        var reads = 0;

        return Read();

        IEnumerable<T> Read()
        {
            if (++reads > 1)
            {
                throw new InvalidOperationException("read twice");
            }

            foreach (var item in items)
            {
                yield return item;
            }
        }
    }

    [Test]
    public async Task A_Collection_In_Memory_Lists_Its_Items()
    {
        int[] fifteen = [.. Enumerable.Range(1, 15)];
        const string fifteenItems = "15: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 5 more...]";

        await AssertMessage(async () => await Assert.That(fifteen).HasAtMost(2), "to have at most 2 item(s)", $"found {fifteenItems}");
        await AssertMessage(async () => await Assert.That(new List<int> { 1, 2 }).HasAtLeast(3), "to have at least 3 item(s)", "found 2: [1, 2]");
        await AssertMessage(async () => await Assert.That(Array.Empty<int>()).HasAtLeast(1), "to have at least 1 item(s)", "found 0");
        await AssertMessage(async () => await Assert.That(new[] { 1, 2 }).HasCount(3), "to have count 3", "received 2: [1, 2]");
        await AssertMessage(async () => await Assert.That(fifteen).HasCountBetween(2, 3), "to have count between 2 and 3", $"found {fifteenItems}");
        await AssertMessage(async () => await Assert.That(new[] { 1, 2, 3 }).HasSingleItem(), "to have exactly one item", "received 3 item(s): [1, 2, 3]");
        await AssertMessage(async () => await Assert.That(Array.Empty<int>()).HasSingleItem(), "to have exactly one item", "received 0 item(s)");
        await AssertMessage(async () => await Assert.That(new[] { 1, 2, 3 }).IsEmpty(), "to be empty", "collection contains items: [1, 2, 3]");
        await AssertMessage(async () => await Assert.That(fifteen.AsMemory()).HasSingleItem(), "to have a single item",
            "received 15 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 5 more...]");
        await AssertMessage(async () => await Assert.That(fifteen.AsMemory()).IsEmpty(), "to be empty",
            "collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 5 more...]");
    }

    [Test]
    public async Task A_Lazy_Sequence_Lists_The_Items_Read()
    {
        await AssertMessage(async () => await Assert.That(Endless()).HasAtMost(2), "to have at most 2 item(s)", "found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate(1, 2, 3, 4, 5)).HasAtMost(2), "to have at most 2 item(s)", "found 5: [1, 2, 3, 4, 5]");
        await AssertMessage(async () => await Assert.That(Endless()).HasAtMost(12), "to have at most 12 item(s)",
            "found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Endless()).HasAtMost(2000), "to have at most 2000 item(s)",
            "found more than 2000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate(1, 2)).HasAtLeast(3), "to have at least 3 item(s)", "found 2: [1, 2]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 15)])).HasAtLeast(20), "to have at least 20 item(s)",
            "found 15: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 5 more...]");
        await AssertMessage(async () => await Assert.That(Iterate<int>()).HasAtLeast(1), "to have at least 1 item(s)", "found 0");
        await AssertMessage(async () => await Assert.That(Endless()).HasCount(3), "to have count 3", "received more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate(1, 2, 3, 4, 5)).HasCount(3), "to have count 3", "received 5: [1, 2, 3, 4, 5]");
        await AssertMessage(async () => await Assert.That(Iterate(1, 2)).HasCount(3), "to have count 3", "received 2: [1, 2]");
        await AssertMessage(async () => await Assert.That(Endless()).HasCountBetween(2, 3), "to have count between 2 and 3",
            "found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate(1)).HasCountBetween(2, 3), "to have count between 2 and 3", "found 1: [1]");
        await AssertMessage(async () => await Assert.That(Endless()).HasSingleItem(), "to have exactly one item", "received more than 1000 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 12)])).HasSingleItem(), "to have exactly one item",
            "received 12 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 2 more...]");
        await AssertMessage(async () => await Assert.That(Iterate(1, 2, 3)).HasSingleItem(), "to have exactly one item", "received 3 item(s): [1, 2, 3]");
        await AssertMessage(async () => await Assert.That(Iterate<int>()).HasSingleItem(), "to have exactly one item", "received 0 item(s)");
        await AssertMessage(async () => await Assert.That(Endless()).IsEmpty(), "to be empty",
            "collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 10)])).IsEmpty(), "to be empty",
            "collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 11)])).IsEmpty(), "to be empty",
            "collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 1 more...]");
    }

    [Test]
    public async Task A_Failing_Assertion_Counts_A_Lazy_Sequence_Up_To_1000_Items()
    {
        var matches = Enumerable.Range(1, 100).ToList().Where(item => item % 2 == 0);

        await AssertMessage(async () => await Assert.That(matches).HasCount(3), "to have count 3",
            "received 50: [2, 4, 6, 8, 10, 12, 14, 16, 18, 20, and 40 more...]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 1000)])).HasAtMost(2), "to have at most 2 item(s)",
            "found 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 990 more...]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 1001)])).HasAtMost(2), "to have at most 2 item(s)",
            "found more than 1000: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 1001)])).HasSingleItem(), "to have exactly one item",
            "received more than 1000 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]");
        await AssertMessage(async () => await Assert.That(Iterate([.. Enumerable.Range(1, 1000)])).IsEmpty(), "to be empty",
            "collection contains items: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 990 more...]");
    }

    [Test]
    public async Task Null_And_Blank_Items_Are_Shown_As_In_Other_Lists()
    {
        string?[] items = ["a", null, ""];

        await AssertMessage(async () => await Assert.That(Iterate(items)).HasAtMost(1), "to have at most 1 item(s)", "found 3: [a, null, \"\"]");
        await AssertMessage(async () => await Assert.That(Iterate(items)).HasAtLeast(5), "to have at least 5 item(s)", "found 3: [a, null, \"\"]");
        await AssertMessage(async () => await Assert.That(items).HasAtLeast(5), "to have at least 5 item(s)", "found 3: [a, null, \"\"]");
        await AssertMessage(async () => await Assert.That(Iterate(items)).HasSingleItem(), "to have exactly one item", "received 3 item(s): [a, null, \"\"]");
        await AssertMessage(async () => await Assert.That(Iterate(items)).IsEmpty(), "to be empty", "collection contains items: [a, null, \"\"]");
    }

    [Test]
    public async Task The_Items_Shown_Are_The_Items_Read()
    {
        var random = new Random();
        var read = new List<int>();

        IEnumerable<int> RandomNumbers()
        {
            for (var i = 0; i < 1_000_000; i++)
            {
                var number = random.Next(1_000);
                read.Add(number);
                yield return number;
            }

            throw new InvalidOperationException("read to the end");
        }

        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(RandomNumbers()).HasAtMost(4));

        await Assert.That(read).HasCount(1001);
        await Assert.That(exception!.Message).Contains($"but found more than 1000: [{string.Join(", ", read.Take(10))}, ...]");
    }

    [Test]
    public async Task An_Endless_Sequence_Gets_A_Result()
    {
        await Assert.That(Endless()).HasAtLeast(1_000);
        await Assert.That(Endless()).IsNotEmpty();
        await Assert.That(async () => await Assert.That(Endless()).HasAtMost(1_000)).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(Endless()).HasCount(1_000)).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(Endless()).HasCountBetween(1, 1_000)).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(Endless()).HasSingleItem()).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(Endless()).IsEmpty()).Throws<AssertionException>();
    }

    [Test]
    [Timeout(30_000)]
    public async Task A_Sequence_That_Waits_For_Its_Next_Item_Gets_A_Result(CancellationToken cancellationToken)
    {
        using var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IEnumerable<int> ThreeItemsThenWaits()
        {
            yield return 1;
            yield return 2;
            yield return 3;

            waits.SetResult();
            stopWaiting.Token.WaitHandle.WaitOne();
            stopWaiting.Token.ThrowIfCancellationRequested();
        }

        // A passing assertion does not ask for the next item.
        await Assert.That(ThreeItemsThenWaits()).HasAtLeast(3);
        await Assert.That(waits.Task.IsCompleted).IsFalse();

        // A failing one counts on for its message, so it waits for the next item, as before.
        var failing = Task.Run(async () => await Assert.That(ThreeItemsThenWaits()).HasSingleItem(), cancellationToken);
        await waits.Task.WaitAsync(cancellationToken);
        await Assert.That(failing.IsCompleted).IsFalse();

        await stopWaiting.CancelAsync();
        await Assert.That(async () => await failing).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task A_Queue_That_Is_Completed_Is_Read_To_Its_End()
    {
        using var queue = new BlockingCollection<int>();
        foreach (var item in Enumerable.Range(1, 12))
        {
            queue.Add(item);
        }

        queue.CompleteAdding();

        await AssertMessage(async () => await Assert.That(queue.GetConsumingEnumerable()).HasSingleItem(), "to have exactly one item",
            "received 12 item(s): [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 2 more...]");
    }

    [Test]
    public async Task A_Sequence_That_Throws_After_The_Item_That_Decides_Gets_A_Result()
    {
        await Assert.That(ThreeItemsThenThrows()).HasAtLeast(3);
        await Assert.That(ThreeItemsThenThrows()).HasAtMost(2).Or.HasAtLeast(1);
    }

    [Test]
    public async Task A_Sequence_That_Throws_While_The_Message_Is_Read_Is_Named_With_Its_Exception()
    {
        const string threw = ", then the sequence threw InvalidOperationException";

        await AssertMessage(async () => await Assert.That(ThreeItemsThenThrows()).HasAtMost(2), "to have at most 2 item(s)", $"found 3: [1, 2, 3]{threw}");
        await AssertMessage(async () => await Assert.That(ThreeItemsThenThrows()).HasCount(2), "to have count 2", $"received 3: [1, 2, 3]{threw}");
        await AssertMessage(async () => await Assert.That(ThreeItemsThenThrows()).HasCountBetween(1, 2), "to have count between 1 and 2",
            $"found 3: [1, 2, 3]{threw}");
        await AssertMessage(async () => await Assert.That(ThreeItemsThenThrows()).HasSingleItem(), "to have exactly one item",
            $"received 3 item(s): [1, 2, 3]{threw}");
        await AssertMessage(async () => await Assert.That(ThreeItemsThenThrows()).IsEmpty(), "to be empty", $"collection contains items: [1, 2, 3]{threw}");
        await AssertMessage(async () => await Assert.That(EightItemsThenThrows()).HasSingleItem(), "to have exactly one item",
            $"received 8 item(s): [1, 2, 3, 4, 5, 6, 7, 8]{threw}");

        Func<Task>[] assertions =
        [
            async () => await Assert.That(EightItemsThenThrows()).HasSingleItem(),
            async () => await Assert.That(ThreeItemsThenThrows()).HasAtMost(2),
            async () => await Assert.That(ThreeItemsThenThrows()).HasCount(2),
            async () => await Assert.That(ThreeItemsThenThrows()).HasCountBetween(1, 2),
            async () => await Assert.That(ThreeItemsThenThrows()).IsEmpty(),
        ];

        foreach (var assertion in assertions)
        {
            var exception = await Assert.ThrowsAsync<AssertionException>(assertion);
            await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
            await Assert.That(exception.InnerException!.Message).IsEqualTo("read too far");
        }
    }

    [Test]
    public async Task A_Cancellation_While_The_Message_Is_Read_Is_Not_Caught()
    {
        await Assert.That(async () => await Assert.That(ThreeItemsThenCanceled()).HasAtMost(2)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(ThreeItemsThenCanceled()).HasSingleItem()).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(ThreeItemsThenCanceled()).IsEmpty()).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task A_Sequence_That_Throws_Before_The_Item_That_Decides_Still_Throws()
    {
        await Assert.That(async () => await Assert.That(ThreeItemsThenThrows()).HasCount(3)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(ThreeItemsThenThrows()).HasAtMost(3)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(ThreeItemsThenThrows()).HasAtLeast(4)).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_Sequence_That_Throws_When_Disposed_Is_Named_With_Its_Exception()
    {
        const string threw = ", then the sequence threw InvalidOperationException";
        const string goesOn = $"[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...]{threw}";
        var endless = new ThrowsWhenDisposed(int.MaxValue - 1);
        var three = new ThrowsWhenDisposed(3);

        // Disposed at the item that shows that the sequence goes on.
        await AssertMessage(async () => await Assert.That(endless).HasAtMost(2), "to have at most 2 item(s)", $"found more than 1000: {goesOn}");
        await AssertMessage(async () => await Assert.That(endless).HasCount(3), "to have count 3", $"received more than 1000: {goesOn}");
        await AssertMessage(async () => await Assert.That(endless).HasCountBetween(1, 2), "to have count between 1 and 2",
            $"found more than 1000: {goesOn}");
        await AssertMessage(async () => await Assert.That(endless).HasSingleItem(), "to have exactly one item",
            $"received more than 1000 item(s): {goesOn}");
        await AssertMessage(async () => await Assert.That(endless).IsEmpty(), "to be empty", $"collection contains items: {goesOn}");

        // Disposed at the end of the sequence.
        await AssertMessage(async () => await Assert.That(three).HasAtMost(2), "to have at most 2 item(s)", $"found 3: [1, 2, 3]{threw}");

        // A collection that knows its count, read for the message only.
        await AssertMessage(async () => await Assert.That(new CollectionThatThrowsWhenDisposed(15)).HasAtMost(2), "to have at most 2 item(s)",
            $"found 15: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 5 more...]{threw}");
        await AssertMessage(async () => await Assert.That(new CollectionThatThrowsWhenDisposed(3)).HasAtMost(2), "to have at most 2 item(s)",
            $"found 3: [1, 2, 3]{threw}");

        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(endless).HasAtMost(2));
        await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
        await Assert.That(exception.InnerException!.Message).IsEqualTo("disposed");
    }

    [Test]
    public async Task An_Exception_When_Disposed_Is_Not_Hidden_By_A_Passing_Assertion()
    {
        var three = new ThrowsWhenDisposed(3);

        await Assert.That(async () => await Assert.That(three).HasAtLeast(2)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(three).HasAtLeast(3)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(three).HasAtMost(3)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(three).HasCount(3)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(three).HasCountBetween(1, 3)).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(new ThrowsWhenDisposed(1)).HasSingleItem()).Throws<InvalidOperationException>();
        await Assert.That(async () => await Assert.That(new ThrowsWhenDisposed(0)).IsEmpty()).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_Cancellation_When_Disposed_Is_Not_Caught()
    {
        var endless = new ThrowsWhenDisposed(int.MaxValue - 1, new OperationCanceledException("disposed"));

        await Assert.That(async () => await Assert.That(endless).HasAtMost(2)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(endless).HasSingleItem()).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(endless).IsEmpty()).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task A_Cancellation_Is_Not_Hidden_By_An_Exception_When_Disposed()
    {
        var canceled = new OperationCanceledException("canceled");
        var lazy = new ThrowsWhenDisposed(3, atEnd: canceled);

        await Assert.That(async () => await Assert.That(lazy).HasAtMost(2)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(lazy).HasAtMost(2).Or.HasAtLeast(0)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(lazy).HasCount(5)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(new CollectionThatThrowsWhenDisposed(3, atLast: canceled)).HasAtMost(2))
            .Throws<OperationCanceledException>();

        // Also the other way around: canceled when disposed, after an exception of the sequence.
        var canceledWhenDisposed = new ThrowsWhenDisposed(3, canceled, atEnd: new InvalidOperationException("read too far"));
        await Assert.That(async () => await Assert.That(canceledWhenDisposed).HasAtMost(2)).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task The_Exception_Of_The_Sequence_Is_Not_Replaced_When_Disposed()
    {
        var atEnd = new InvalidOperationException("read too far");

        var failure = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(new ThrowsWhenDisposed(3, atEnd: atEnd)).HasAtMost(2));
        await Assert.That(failure!.InnerException).IsSameReferenceAs(atEnd);

        failure = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(new CollectionThatThrowsWhenDisposed(3, atLast: atEnd)).HasAtMost(2));
        await Assert.That(failure!.InnerException).IsSameReferenceAs(atEnd);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await Assert.That(new ThrowsWhenDisposed(3, atEnd: atEnd)).HasCount(5));
        await Assert.That(thrown).IsSameReferenceAs(atEnd);
    }

    [Test]
    public async Task An_Adapter_Widened_To_A_Base_Type_Reads_A_Lazy_Sequence_Once()
    {
        // ICollectionAdapter<out TItem> is covariant, so the checks can get an EnumerableAdapter<string> as adapter of object.
        ICollectionAdapter<object> Widened(params string[] items) => new EnumerableAdapter<string>(Once(items));

        await Assert.That(CollectionChecks.CheckHasSingleItem(Widened("a"), out var item).IsPassed).IsTrue();
        await Assert.That(item).IsEqualTo("a");
        await Assert.That(CollectionChecks.CheckHasAtLeast(Widened("a", "b"), 2).IsPassed).IsTrue();
        await Assert.That(CollectionChecks.CheckHasAtMost(Widened("a", "b"), 1).Message).IsEqualTo("found 2: [a, b]");
        await Assert.That(CollectionChecks.CheckIsEmpty(Widened("a", "b")).Message).IsEqualTo("collection contains items: [a, b]");

        ICollectionAdapter<object> endless = new EnumerableAdapter<string>(Endless().Select(number => $"{number}"));
        await Assert.That(CollectionChecks.CheckHasAtLeast(endless, 2).IsPassed).IsTrue();
    }

    [Test]
    public async Task An_Adapter_That_Counts_By_Reading_Is_Read_Once()
    {
        await Assert.That(CollectionChecks.CheckHasSingleItem(new CountingAdapter<int>(Once(7)), out var item).IsPassed).IsTrue();
        await Assert.That(item).IsEqualTo(7);
        await Assert.That(CollectionChecks.CheckHasAtMost(new CountingAdapter<int>(Once(1, 2)), 1).Message).IsEqualTo("found 2: [1, 2]");
        await Assert.That(CollectionChecks.CheckHasAtLeast(new CountingAdapter<int>(Endless()), 2).IsPassed).IsTrue();

        // Also when the sequence knows its count, and is read for the message or to return its item.
        await Assert.That(CollectionChecks.CheckHasAtMost(new CountingAdapter<int>([1, 2]), 1).Message).IsEqualTo("found 2: [1, 2]");
        await Assert.That(CollectionChecks.CheckHasSingleItem(new CountingAdapter<int>([7]), out item).IsPassed).IsTrue();
        await Assert.That(item).IsEqualTo(7);
    }

    [Test]
    public async Task An_Adapter_With_An_Index_Knows_Its_Count()
    {
        ICollectionAdapter<object> memory = new ReadOnlyMemoryAdapter<string>(new[] { "a", "b" });
        ICollectionAdapter<object> list = new ListAdapter<string>(["a", "b"]);

        foreach (var adapter in new[] { memory, list })
        {
            await Assert.That(CollectionChecks.CheckHasAtLeast(adapter, 2).IsPassed).IsTrue();
            await Assert.That(CollectionChecks.CheckHasAtMost(adapter, 1).Message).IsEqualTo("found 2: [a, b]");
        }

        // Memory copies all its items when it is enumerated, so the index is used, also for the message.
        await Assert.That(CollectionChecks.CheckHasAtLeast(new IndexedAdapter(2), 2).IsPassed).IsTrue();
        await Assert.That(CollectionChecks.CheckIsEmpty(new IndexedAdapter(0)).IsPassed).IsTrue();
        await Assert.That(CollectionChecks.CheckHasSingleItem(new IndexedAdapter(1), out var item).IsPassed).IsTrue();
        await Assert.That(item).IsEqualTo(0);
        await Assert.That(CollectionChecks.CheckHasAtMost(new IndexedAdapter(15), 1).Message)
            .IsEqualTo("found 15: [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, and 5 more...]");
    }

    [Test]
    public async Task A_Sequence_That_Can_Be_Read_Once()
    {
        await AssertMessage(async () => await Assert.That(Once(1, 2, 3)).IsEmpty(), "to be empty", "collection contains items: [1, 2, 3]");
        await Assert.That(Once(1, 2, 3)).HasAtLeast(2);
        await Assert.That(Once(1, 2, 3)).HasAtMost(3);
        await Assert.That(Once(1, 2, 3)).HasCountBetween(1, 3);

        int item = await Assert.That(Once(7)).HasSingleItem();
        await Assert.That(item).IsEqualTo(7);
    }

    [Test]
    public async Task An_Item_That_Throws_In_ToString_Leaves_Out_Only_The_List()
    {
        Unprintable[] two = [new(), new()];

        await AssertMessage(async () => await Assert.That(two).HasAtMost(1), "to have at most 1 item(s)", "found 2");
        await AssertMessage(async () => await Assert.That(Iterate(two)).HasAtMost(1), "to have at most 1 item(s)", "found 2");
        await AssertMessage(async () => await Assert.That(Iterate(two)).HasAtLeast(3), "to have at least 3 item(s)", "found 2");
        await AssertMessage(async () => await Assert.That(two).HasSingleItem(), "to have exactly one item", "received 2 item(s)");
        await AssertMessage(async () => await Assert.That(Iterate(two)).HasSingleItem(), "to have exactly one item", "received 2 item(s)");
        await AssertMessage(async () => await Assert.That(two).IsEmpty(), "to be empty", "collection contains items");
        await AssertMessage(async () => await Assert.That(Iterate(two)).IsEmpty(), "to be empty", "collection contains items");

        await Assert.That(two).HasAtMost(1).Or.HasAtLeast(2);
    }

    [Test]
    public async Task A_Collection_That_Throws_When_Read_For_The_Message_Still_Fails()
    {
        var collection = new CountOnly(3);
        const string Threw = ", then the sequence threw InvalidOperationException";

        await AssertMessage(async () => await Assert.That(collection).HasAtMost(2), "to have at most 2 item(s)", "found 3" + Threw);
        await AssertMessage(async () => await Assert.That(collection).HasCount(2), "to have count 2", "received 3" + Threw);
        await AssertMessage(async () => await Assert.That(collection).HasSingleItem(), "to have exactly one item", "received 3 item(s)" + Threw);
        await AssertMessage(async () => await Assert.That(collection).IsEmpty(), "to be empty", "collection contains items" + Threw);

        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(collection).HasAtMost(2));
        await Assert.That(exception!.InnerException!.Message).IsEqualTo("cannot be read");
    }

    [Test]
    public async Task A_Collection_With_A_Negative_Count_Fails()
    {
        var collection = new CountOnly(-1);

        await AssertMessage(async () => await Assert.That(collection).HasCount(3), "to have count 3",
            $"received {-1}, then the sequence threw InvalidOperationException");
        await Assert.That(async () => await Assert.That(collection).HasSingleItem()).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(collection).IsEmpty()).Throws<AssertionException>();
    }

    [Test]
    public async Task A_Query_With_A_Count_That_Throws_When_Read_For_The_Message_Names_The_Exception()
    {
        // Select over a list knows its count without running the selector; the message reads the items, which throws.
        var query = Enumerable.Range(1, 10).ToList().Select(item => item == 5 ? throw new InvalidOperationException("selector") : item);
        const string Threw = ": [1, 2, 3, 4], then the sequence threw InvalidOperationException";

        await AssertMessage(async () => await Assert.That(query).HasAtMost(2), "to have at most 2 item(s)", "found 10" + Threw);
        await AssertMessage(async () => await Assert.That(query).HasCount(3), "to have count 3", "received 10" + Threw);
        await AssertMessage(async () => await Assert.That(query).HasSingleItem(), "to have exactly one item", "received 10 item(s)" + Threw);
        await AssertMessage(async () => await Assert.That(query).IsEmpty(), "to be empty", "collection contains items" + Threw);

        foreach (var assertion in new Func<Task>[]
                 {
                     async () => await Assert.That(query).HasCount(3),
                     async () => await Assert.That(query).HasSingleItem(),
                     async () => await Assert.That(query).IsEmpty(),
                 })
        {
            var exception = await Assert.ThrowsAsync<AssertionException>(assertion);
            await Assert.That(exception!.InnerException!.Message).IsEqualTo("selector");
        }
    }

    [Test]
    public async Task A_Cancellation_While_A_Known_Count_Is_Read_For_The_Message_Is_Not_Caught()
    {
        var query = Enumerable.Range(1, 10).ToList().Select(item => item == 5 ? throw new OperationCanceledException("canceled") : item);

        await Assert.That(async () => await Assert.That(query).HasAtMost(2)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(query).HasSingleItem()).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(query).IsEmpty()).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task The_Current_Item_Is_Read_Only_For_The_Items_A_Message_Shows()
    {
        var sequence = new CurrentCounting(count: 1000, throwsFrom: int.MaxValue);
        var lateThrowing = new CurrentCounting(count: 15, throwsFrom: 10);

        await Assert.That(sequence).HasCount(1000);
        await Assert.That(sequence.CurrentReads).IsEqualTo(10);

        // An item past the first ten is never read.
        await Assert.That(lateThrowing).HasCount(15);
        await Assert.That(lateThrowing).HasAtMost(15);
        await Assert.That(lateThrowing).HasAtLeast(15);
        await Assert.That(lateThrowing).HasCountBetween(1, 15);
        await Assert.That(lateThrowing.CurrentReads).IsEqualTo(4 * 10);
    }

    [Test]
    public async Task A_Sequence_That_Throws_After_More_Than_Ten_Items_Keeps_Its_Count()
    {
        const string items = "[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 5 more...], then the sequence threw InvalidOperationException";

        await AssertMessage(async () => await Assert.That(FifteenItemsThenThrows()).IsEmpty(), "to be empty", $"collection contains items: {items}");
        await AssertMessage(async () => await Assert.That(FifteenItemsThenThrows()).HasSingleItem(), "to have exactly one item", $"received 15 item(s): {items}");
        await AssertMessage(async () => await Assert.That(FifteenItemsThenThrows()).HasAtMost(2), "to have at most 2 item(s)", $"found 15: {items}");
    }

    [Test]
    public async Task A_Failing_Count_Reads_The_Current_Item_Only_For_The_Items_It_Shows()
    {
        var lateThrowing = new CurrentCounting(count: 15, throwsFrom: 10);
        var earlyThrowing = new CurrentCounting(count: 15, throwsFrom: 3);

        await AssertMessage(async () => await Assert.That(lateThrowing).HasAtMost(1), "to have at most 1 item(s)",
            "found 15: [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, and 5 more...]");
        await Assert.That(lateThrowing.CurrentReads).IsEqualTo(10);
        await AssertMessage(async () => await Assert.That(earlyThrowing).HasAtMost(8), "to have at most 8 item(s)",
            "found more than 8: [0, 1, 2], then the sequence threw InvalidOperationException");
        await Assert.That(earlyThrowing.CurrentReads).IsEqualTo(4);
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task An_Item_Whose_Current_Throws_Does_Not_Change_What_Passes(int throwsFrom)
    {
        var sequence = new CurrentCounting(count: 5, throwsFrom);

        await Assert.That(sequence).HasCount(5);
        await Assert.That(sequence).HasAtLeast(1);
        await Assert.That(sequence).HasAtLeast(5);
        await Assert.That(sequence).HasAtMost(5);
        await Assert.That(sequence).HasCountBetween(1, 5);
    }

    [Test]
    public async Task An_Item_Whose_Current_Throws_Ends_The_List_But_Not_The_Count()
    {
        const string threw = ", then the sequence threw InvalidOperationException";
        var two = new CurrentCounting(count: 5, throwsFrom: 2);
        var none = new CurrentCounting(count: 5, throwsFrom: 0);
        var endless = new CurrentCounting(count: int.MaxValue, throwsFrom: 2);

        await AssertMessage(async () => await Assert.That(two).HasSingleItem(), "to have exactly one item", $"received more than 2 item(s): [0, 1]{threw}");
        await AssertMessage(async () => await Assert.That(two).HasAtLeast(6), "to have at least 6 item(s)", $"found 5: [0, 1]{threw}");
        await AssertMessage(async () => await Assert.That(two).HasCount(4), "to have count 4", $"received more than 4: [0, 1]{threw}");
        await AssertMessage(async () => await Assert.That(two).IsEmpty(), "to be empty", $"collection contains items: [0, 1]{threw}");
        await AssertMessage(async () => await Assert.That(none).HasAtMost(4), "to have at most 4 item(s)", $"found more than 4{threw}");
        await AssertMessage(async () => await Assert.That(endless).HasAtMost(4), "to have at most 4 item(s)", $"found more than 4: [0, 1]{threw}");

        var exception = await Assert.ThrowsAsync<AssertionException>(async () => await Assert.That(two).HasAtMost(4));
        await Assert.That(exception!.InnerException!.Message).IsEqualTo("current");

        // Of two exceptions, the first is named.
        exception = await Assert.ThrowsAsync<AssertionException>(
            async () => await Assert.That(new CurrentCounting(count: 5, throwsFrom: 2, whenDisposed: new InvalidOperationException("disposed"))).HasAtMost(4));
        await Assert.That(exception!.InnerException!.Message).IsEqualTo("current");
    }

    [Test]
    public async Task A_Cancellation_Thrown_By_Current_Is_Thrown_Only_When_The_Message_Needs_The_Item()
    {
        var sequence = new CurrentCounting(count: 5, throwsFrom: 2, new OperationCanceledException("current"));

        await Assert.That(sequence).HasAtMost(5);
        await Assert.That(sequence).HasCount(5);
        await Assert.That(async () => await Assert.That(sequence).HasAtMost(1)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(sequence).HasAtLeast(6)).Throws<OperationCanceledException>();
        await Assert.That(async () => await Assert.That(sequence).HasSingleItem()).Throws<OperationCanceledException>();
    }

    [Test]
    [Arguments(0, 5, 5)]
    [Arguments(2, 5, 5)]
    [Arguments(6, 5, 7)]
    public async Task A_Failed_Assertion_Reads_No_Further_Than_An_Item_Whose_Current_Throws(int throwsFrom, int decidesAt, int expectedMoves)
    {
        // The next item could be one to wait for, and there is nothing to list any more.
        var sequence = new CurrentCounting(count: 50, throwsFrom);
        var canceled = new CurrentCounting(count: 50, throwsFrom, new OperationCanceledException("current"));

        await Assert.That(async () => await Assert.That(sequence).HasAtMost(decidesAt - 1)).Throws<AssertionException>();
        await Assert.That(async () => await Assert.That(canceled).HasAtMost(decidesAt - 1)).Throws<OperationCanceledException>();

        await Assert.That(sequence.Moves).IsEqualTo(expectedMoves);
        await Assert.That(canceled.Moves).IsEqualTo(expectedMoves);
    }

    [Test]
    public async Task A_Collection_Is_Not_Read_Past_An_Item_Whose_Current_Throws()
    {
        // The count is known, so further items would only be for the list, which has ended.
        var collection = new CollectionWhoseCurrentThrows(count: 15, throwsFrom: 2);

        await AssertMessage(async () => await Assert.That(collection).HasAtMost(4), "to have at most 4 item(s)",
            "found 15: [0, 1], then the sequence threw InvalidOperationException");
        await Assert.That(collection.Moves).IsEqualTo(3);
    }

    [Test]
    public async Task A_Single_Item_Whose_Current_Throws_Cannot_Be_Returned()
    {
        // HasSingleItem returns the item, so it throws at once, and a later exception does not replace this one.
        var sequence = new CurrentCounting(count: 1, throwsFrom: 0, throwsAtEnd: true, whenDisposed: new InvalidOperationException("disposed"));
        var canceled = new CurrentCounting(count: 1, throwsFrom: 0, new OperationCanceledException("current"), whenDisposed: new InvalidOperationException("disposed"));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Assert.That(sequence).HasSingleItem());

        await Assert.That(exception!.Message).IsEqualTo("current");
        await Assert.That(sequence.Moves).IsEqualTo(1);
        await Assert.That(async () => await Assert.That(canceled).HasSingleItem()).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task The_Single_Item_Of_A_Collection_Is_Read_Without_Looking_For_A_Second()
    {
        var collection = new CollectionWhoseCurrentThrows(count: 1, throwsFrom: 1, throwsAtEnd: true);

        await Assert.That(await Assert.That(collection).HasSingleItem()).IsEqualTo(0);
        await Assert.That(collection.Moves).IsEqualTo(1);

        // Another thread took the item after the count.
        await AssertMessage(async () => await Assert.That(new ChangedAfterCounting(count: 1, items: 0)).HasSingleItem(), "to have exactly one item",
            "received 0 item(s)");
    }

    [Test]
    public async Task A_Count_That_Is_Not_Known_Throws_The_Exception_Of_The_Sequence()
    {
        // The count does not need the item, so what Current throws does not matter.
        foreach (var current in new Exception[] { new InvalidOperationException("current"), new OperationCanceledException("current") })
        {
            var sequence = new CurrentCounting(count: 1, throwsFrom: 0, current, throwsAtEnd: true);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Assert.That(sequence).HasAtLeast(2));
            await Assert.That(exception!.Message).IsEqualTo("end");
            exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Assert.That(sequence).HasAtMost(2));
            await Assert.That(exception!.Message).IsEqualTo("end");
        }
    }

    [Test]
    public async Task A_Message_Does_Not_List_More_Items_Than_It_Counted()
    {
        await AssertMessage(async () => await Assert.That(new ChangedAfterCounting(count: 1, items: 3)).HasAtLeast(2), "to have at least 2 item(s)",
            "found 1: [1]");
        await AssertMessage(async () => await Assert.That(new ChangedAfterCounting(count: 3, items: 15)).HasAtMost(2), "to have at most 2 item(s)",
            "found 3: [1, 2, 3]");
    }

    [Test]
    public async Task A_Sequence_With_More_Items_Than_An_Int_Can_Count()
    {
        // The count of this query overflows, so it is read as a lazy sequence.
        var query = Enumerable.Range(0, int.MaxValue).Concat(Enumerable.Range(0, 5));

        await Assert.That(query).HasAtLeast(3);
        await AssertMessage(async () => await Assert.That(query).HasSingleItem(), "to have exactly one item",
            "received more than 1000 item(s): [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, ...]");
    }

    [Test]
    public async Task A_Cancellation_Thrown_By_ToString_Leaves_Out_The_List()
    {
        IEnumerable<CanceledWhenPrinted> items = [new(), new()];

        await AssertMessage(async () => await Assert.That(Iterate(items.ToArray())).HasAtMost(1), "to have at most 1 item(s)", "found 2");
    }

    [Test]
    public async Task A_Selector_Is_Not_Run_When_The_Count_Decides()
    {
        var calls = 0;
        var query = new List<int> { 1, 2, 3 }.Select(item =>
        {
            calls++;
            return item;
        });

        await Assert.That(query).HasCount(3);
        await Assert.That(query).HasAtLeast(2);
        await Assert.That(query).HasAtMost(3);
        await Assert.That(query).IsNotEmpty();

        await Assert.That(calls).IsEqualTo(0);
    }
}
