using System.Globalization;
using System.Text;
using TUnit.Assertions.Conditions;
using TUnit.Assertions.Core;
using TUnit.Core.Executors;

namespace TUnit.Assertions.Tests;

/// <summary>
/// <c>WaitsFor</c> on a value mapped from a delegate source (a type check, a member, a parsed string) must read the
/// source again on every attempt, as it does on the source itself. Each source here turns ready on its third read, so
/// the tests pass only when the source is read again, and never depend on timing; the timeout only bounds a hang.
/// </summary>
public class WaitsForDerivedValueTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollingInterval = TimeSpan.FromMilliseconds(10);

    /// <summary>The timeout of a wait that must fail: long enough that a slow runner still starts polling within it.</summary>
    private static readonly TimeSpan FailingTimeout = TimeSpan.FromSeconds(2);

    public sealed record Order(string Status);

    /// <summary>The value is 5 on the first read, throws on the second and third, and is a real 0 from the fourth.</summary>
    private sealed class Gauge(int read)
    {
        public int Value => read switch
        {
            1 => 5,
            < 4 => throw new InvalidOperationException("not ready"),
            _ => 0,
        };
    }

    private sealed record Settings(IReadOnlyDictionary<string, int> Values);

    private sealed class LiveOrder
    {
        private int _reads;

        public string Status => ++_reads >= 3 ? "ready" : "starting";
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => (object) (++reads >= 3 ? 5 : 0)).IsTypeOf<int>()
            .And.WaitsFor(value => value.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_On_A_Member_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => new Order(++reads >= 3 ? "ready" : "starting"))
            .Member(order => order.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_WhenParsedInto_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => Task.FromResult((++reads >= 3 ? 5 : 0).ToString(CultureInfo.InvariantCulture)))
            .WhenParsedInto<int>()
            .WaitsFor(value => value.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsNotNull_On_A_Nullable_Value_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => (int?) (++reads >= 3 ? 5 : 0)).IsNotNull()
            .And.WaitsFor(value => value.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Returns_The_Fresh_Value()
    {
        var reads = 0;

        var value = await Assert.That(() => (object) (++reads >= 3 ? 5 : 0)).IsTypeOf<int>()
            .And.WaitsFor(current => current.IsEqualTo(5), Timeout, PollingInterval);

        await Assert.That(value).IsEqualTo(5);
    }

    [Test]
    public async Task WaitsFor_On_A_Member_Of_One_Object_Reads_The_Member_Again()
    {
        var order = new LiveOrder();

        await Assert.That(order)
            .Member(o => o.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));
    }

    [Test]
    public async Task WaitsFor_After_HasSingleItem_Checks_The_Captured_Item_Without_Reading_The_Source_Again()
    {
        var reads = 0;

        // The source hands out its one collection once, as a queue does.
        IEnumerable<int> Read() => ++reads == 1 ? [42] : throw new InvalidOperationException("already taken");

        await Assert.That(() => Read()).HasSingleItem().Item.WaitsFor(value => value.IsEqualTo(42), Timeout, PollingInterval);

        await Assert.That(reads).IsEqualTo(1);
    }

    [Test]
    public async Task WaitsFor_On_A_Member_Of_The_Single_Item_Reads_The_Member_Again()
    {
        var reads = 0;
        var order = new LiveOrder();

        IEnumerable<LiveOrder> Read() => ++reads == 1 ? [order] : throw new InvalidOperationException("already taken");

        await Assert.That(() => Read()).HasSingleItem().Item
            .Member(o => o.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));

        await Assert.That(reads).IsEqualTo(1);
    }

    [Test]
    public async Task WaitsFor_After_Throws_Does_Not_Run_The_Action_Again()
    {
        var calls = 0;

        await Assert.That(() =>
            {
                calls++;
                throw new InvalidOperationException("boom");
            })
            .Throws<InvalidOperationException>()
            .And.WaitsFor(exception => exception.HasMessage("boom"), Timeout, PollingInterval);

        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task WaitsFor_After_Two_Maps_Reads_The_Source_Again()
    {
        var reads = 0;

        await Assert.That(() => (object) new Order(++reads >= 3 ? "ready" : "starting")).IsTypeOf<Order>()
            .And.Member(order => order.Status, status => status.WaitsFor(value => value.IsEqualTo("ready"), Timeout, PollingInterval));

        await Assert.That(reads).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Reads_The_Source_Once_Per_Attempt()
    {
        var reads = 0;
        var attempts = 0;

        await Assert.That(() => (object) (++reads >= 3 ? 5 : 0)).IsTypeOf<int>()
            .And.WaitsFor(
                value =>
                {
                    attempts++;
                    return value.IsEqualTo(5);
                },
                Timeout,
                PollingInterval);

        // One read for the type check, then one per attempt.
        await Assert.That(reads).IsEqualTo(attempts + 1);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Does_Not_Pass_On_A_Failed_Cast()
    {
        var reads = 0;

        // The type check passes on the first read; the next two reads are not an int, so the cast fails and the
        // mapped value is the default 0. Only the fourth read returns a real 0.
        object Read() => ++reads switch
        {
            1 => 5,
            < 4 => "starting",
            _ => 0,
        };

        await Assert.That(() => Read()).IsTypeOf<int>()
            .And.WaitsFor(value => value.IsEqualTo(0), Timeout, PollingInterval);

        await Assert.That(reads).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsFor_After_WhenParsedInto_Does_Not_Pass_On_A_Failed_Parse()
    {
        var reads = 0;

        // The second and third reads do not parse, which leaves the default 0; only the fourth read is a real "0".
        string Read() => ++reads switch
        {
            1 => "5",
            < 4 => "starting",
            _ => "0",
        };

        await Assert.That(() => Task.FromResult(Read())).WhenParsedInto<int>()
            .WaitsFor(value => value.IsEqualTo(0), Timeout, PollingInterval);

        await Assert.That(reads).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsFor_On_A_Member_Does_Not_Pass_While_The_Member_Throws()
    {
        var reads = 0;

        await Assert.That(() => new Gauge(++reads))
            .Member(gauge => gauge.Value, value => value.WaitsFor(current => current.IsEqualTo(0), Timeout, PollingInterval));

        await Assert.That(reads).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsFor_After_IsAssignableTo_Does_Not_Pass_On_A_Value_That_Is_Not_Assignable()
    {
        var reads = 0;

        // The second and third reads are not an int; the mapping must not turn them into the default 0.
        object Read() => ++reads switch
        {
            1 => 5,
            < 4 => "starting",
            _ => 0,
        };

        await Assert.That(() => Read()).IsAssignableTo<int>()
            .And.WaitsFor(value => value.IsEqualTo(0), Timeout, PollingInterval);

        await Assert.That(reads).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsFor_After_ContainsKey_Value_Does_Not_Pass_When_The_Key_Is_Gone()
    {
        var reads = 0;

        // ContainsKey checks the first read once; the second and third reads lack the key, which must not give the
        // default 0. Only the fourth read has a real 0.
        IReadOnlyDictionary<string, int> Read() => ++reads switch
        {
            1 => new Dictionary<string, int> { ["k"] = 5 },
            < 4 => new Dictionary<string, int>(),
            _ => new Dictionary<string, int> { ["k"] = 0 },
        };

        await Assert.That(() => new Settings(Read()))
            .Member(settings => settings.Values, values => values.ContainsKey("k").And.Value
                .WaitsFor(value => value.IsEqualTo(0), Timeout, PollingInterval));

        await Assert.That(reads).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsFor_After_ContainsKey_With_A_Comparer_Does_Not_Pass_When_The_Key_Is_Gone()
    {
        var reads = 0;

        IReadOnlyDictionary<string, int> Read() => ++reads switch
        {
            1 => new Dictionary<string, int> { ["K"] = 5 },
            < 4 => new Dictionary<string, int>(),
            _ => new Dictionary<string, int> { ["K"] = 0 },
        };

        await Assert.That(() => new Settings(Read()))
            .Member(settings => settings.Values, values => values.ContainsKey("k", StringComparer.OrdinalIgnoreCase).And.Value
                .WaitsFor(value => value.IsEqualTo(0), Timeout, PollingInterval));

        await Assert.That(reads).IsEqualTo(4);
    }

    [Test]
    public async Task WaitsFor_On_A_Task_Member_Does_Not_End_When_The_Delegate_Throws_Before_Its_Task()
    {
        var calls = 0;

        Task Start() => ++calls == 2 ? throw new InvalidOperationException("not ready") : Task.CompletedTask;

        // The task context of a delegate that returns a task.
        await ((IAssertionSource<Task>) Assert.That(Start)).Member(task => task.Status, status => status.WaitsFor(
            value => value.IsEqualTo(TaskStatus.RanToCompletion), Timeout, PollingInterval));

        // The second call throws before it returns a task; that attempt fails and the third call passes.
        await Assert.That(calls).IsEqualTo(3);
    }

    [Test]
    public async Task Task_State_Check_On_A_Delegate_That_Throws_Before_Its_Task_Reports_That_Exception()
    {
        static Task Start() => throw new InvalidOperationException("not ready");

        // Outside WaitsFor, the delegate's own exception still ends the check, as it did before.
        await Assert.That(async () => await Assert.That(Start).IsCompleted())
            .Throws<InvalidOperationException>()
            .WithMessage("not ready");
    }

    [Test]
    [TestExecutor<DedicatedThreadExecutor>]
    public async Task WaitsFor_Reads_The_Delegate_On_The_Thread_Of_The_Test()
    {
        // The executor runs the test and each continuation of it on one thread, as an STA or UI thread does, so a
        // value that only that thread may read must still be read there on every attempt.
        var testThread = Environment.CurrentManagedThreadId;
        var reads = 0;
        var readsOnAnotherThread = 0;

        int Read()
        {
            if (Environment.CurrentManagedThreadId != testThread)
            {
                readsOnAnotherThread++;
            }

            return ++reads >= 3 ? 1 : 0;
        }

        await Assert.That(() => Read()).WaitsFor(value => value.IsEqualTo(1), Timeout, PollingInterval);

        await Assert.That(readsOnAnotherThread).IsEqualTo(0);
    }

    [Test]
    public async Task WaitsFor_Does_Not_Pass_While_The_Delegate_Throws()
    {
        var reads = 0;

        int Read() => ++reads < 3 ? throw new InvalidOperationException("not ready") : 0;

        await Assert.That(() => Read()).WaitsFor(value => value.IsEqualTo(0), Timeout, PollingInterval);

        // The first two reads throw, so the default 0 they leave must not pass the wait.
        await Assert.That(reads).IsEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_Names_The_Exception_When_The_Value_Never_Evaluates()
    {
        static int Read() => throw new InvalidOperationException("not ready");

        await Assert.That(async () => await Assert.That(() => Read())
                .WaitsFor(value => value.IsEqualTo(0), FailingTimeout, PollingInterval))
            .Throws<AssertionException>()
            .And.HasMessageContaining("Last error: the value could not be evaluated: InvalidOperationException: not ready");
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Names_The_Failed_Conversion_When_The_Value_Never_Converts()
    {
        var reads = 0;

        object Read() => ++reads == 1 ? 5 : "starting";

        await Assert.That(async () => await Assert.That(() => Read()).IsTypeOf<int>()
                .And.WaitsFor(value => value.IsEqualTo(0), FailingTimeout, PollingInterval))
            .Throws<AssertionException>()
            .And.HasMessageContaining("Last error: the value could not be converted: Value is of type String, not Int32");
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Stops_At_The_Timeout_When_A_Read_Never_Completes()
    {
        var reads = 0;
        var never = new TaskCompletionSource<object>();

        Task<object> Read() => ++reads == 1 ? Task.FromResult<object>(1) : never.Task;

        await Assert.That(async () => await Assert.That(() => Read()).IsTypeOf<int>()
                .And.WaitsFor(value => value.IsEqualTo(2), FailingTimeout, PollingInterval))
            .Throws<AssertionException>()
            .And.HasMessageContaining("the value was still being evaluated when the timeout ran out");
    }

    [Test]
    public async Task WaitsFor_Does_Not_Attach_An_Earlier_Error_When_The_Last_Read_Never_Completes()
    {
        var reads = 0;
        var never = new TaskCompletionSource<int>();

        // The first read happens before polling, the second fails the nested assertion, and the third never completes.
        // Not chained after And, which builds a new exception without the inner one.
        Task<int> Read() => ++reads <= 2 ? Task.FromResult(1) : never.Task;

        var exception = await Assert.That(async () => await Assert.That(() => Read())
                .WaitsFor(value => value.IsEqualTo(2), FailingTimeout, PollingInterval))
            .Throws<AssertionException>();

        await Assert.That(exception!.Message).Contains("the value was still being evaluated when the timeout ran out");
        await Assert.That(exception.InnerException).IsNull();
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Honors_Cancellation_When_A_Read_Never_Completes()
    {
        var reads = 0;
        var never = new TaskCompletionSource<object>();
        using var cancellation = new CancellationTokenSource();

        Task<object> Read()
        {
            if (++reads == 1)
            {
                return Task.FromResult<object>(1);
            }

            // Cancel as the read that never completes starts, so the test does not depend on timing.
            cancellation.Cancel();
            return never.Task;
        }

        await Assert.That(async () => await Assert.That(() => Read()).IsTypeOf<int>()
                .And.WaitsFor(value => value.IsEqualTo(2), Timeout, PollingInterval, cancellation.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task WaitsFor_After_Or_Returns_The_Value_That_Passed_When_An_Abandoned_Read_Completes_Later()
    {
        var reads = 0;
        var abandoned = new TaskCompletionSource<int>();

        // The first wait times out on its first read, which completes only after the second wait has read 3.
        Task<int> Read() => ++reads == 2 ? abandoned.Task : Task.FromResult(reads);

        var value = await Assert.That(() => Read())
            .WaitsFor(value => value.IsEqualTo(99), FailingTimeout, PollingInterval)
            .Or.WaitsFor(value =>
            {
                abandoned.TrySetResult(2);
                return value.IsEqualTo(3);
            }, Timeout, PollingInterval);

        await Assert.That(value).IsEqualTo(3);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_And_Or_Returns_The_Value_That_Passed_When_An_Abandoned_Read_Completes_Later()
    {
        var reads = 0;
        var abandoned = new TaskCompletionSource<object>();

        Task<object> Read() => ++reads == 2 ? abandoned.Task : Task.FromResult<object>(reads);

        var value = await Assert.That(() => Read()).IsTypeOf<int>()
            .And.Member(number => number, number => number
                .WaitsFor(value => value.IsEqualTo(99), FailingTimeout, PollingInterval)
                .Or.WaitsFor(value =>
                {
                    abandoned.TrySetResult(2);
                    return value.IsEqualTo(3);
                }, Timeout, PollingInterval));

        await Assert.That(value).IsEqualTo(3);
    }

    [Test]
    public async Task A_Read_Abandoned_At_The_Timeout_Does_Not_Change_The_Value_Or_Its_Source()
    {
        var reads = 0;
        var abandoned = new TaskCompletionSource<string>();

        Task<string> Read() => ++reads == 1 ? Task.FromResult("1") : abandoned.Task;

        var source = new EvaluationContext<string>(async () => (await Read(), null));
        var length = new AssertionContext<int>(source.Map(text => text!.Length), new StringBuilder());

        await Assert.That(async () => await new WaitsForAssertion<int>(
                length, value => value.IsEqualTo(2), FailingTimeout, PollingInterval))
            .Throws<AssertionException>();
        abandoned.SetResult("22");

        await Assert.That((await source.GetAsync()).Value).IsEqualTo("1");
        await Assert.That((await length.GetAsync()).Value).IsEqualTo(1);
    }

    [Test]
    public async Task A_Read_Abandoned_On_Cancellation_Does_Not_Change_The_Value_Or_Its_Source()
    {
        var reads = 0;
        var abandoned = new TaskCompletionSource<string>();
        using var cancellation = new CancellationTokenSource();

        Task<string> Read()
        {
            if (++reads == 1)
            {
                return Task.FromResult("1");
            }

            cancellation.Cancel();
            return abandoned.Task;
        }

        var source = new EvaluationContext<string>(async () => (await Read(), null));
        var length = new AssertionContext<int>(source.Map(text => text!.Length), new StringBuilder());

        await Assert.That(async () => await new WaitsForAssertion<int>(
                length, value => value.IsEqualTo(2), Timeout, PollingInterval, cancellation.Token))
            .Throws<OperationCanceledException>();
        abandoned.SetResult("22");

        await Assert.That((await source.GetAsync()).Value).IsEqualTo("1");
        await Assert.That((await length.GetAsync()).Value).IsEqualTo(1);
    }

    [Test]
    public async Task WaitsFor_After_IsTypeOf_Honors_Cancellation_When_The_Last_Read_Throws()
    {
        var reads = 0;
        using var cancellation = new CancellationTokenSource();

        object Read()
        {
            if (++reads == 1)
            {
                return 1;
            }

            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        }

        // The polling interval leaves no time for a second attempt, so the wait ends right after the first one.
        await Assert.That(async () => await Assert.That(() => Read()).IsTypeOf<int>()
                .And.WaitsFor(value => value.IsEqualTo(2), Timeout, Timeout, cancellation.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task WaitsFor_Honors_Cancellation_During_The_Last_Attempt_When_Its_Assertion_Fails()
    {
        var reads = 0;
        using var cancellation = new CancellationTokenSource();

        int Read()
        {
            if (++reads == 2)
            {
                cancellation.Cancel();
            }

            return 1;
        }

        await Assert.That(async () => await Assert.That(() => Read())
                .WaitsFor(value => value.IsEqualTo(2), Timeout, Timeout, cancellation.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task WaitsFor_Passes_When_The_Attempt_That_Was_Cancelled_Meanwhile_Passes()
    {
        var reads = 0;
        using var cancellation = new CancellationTokenSource();

        int Read()
        {
            if (++reads == 2)
            {
                cancellation.Cancel();
            }

            return reads;
        }

        var value = await Assert.That(() => Read())
            .WaitsFor(value => value.IsEqualTo(2), Timeout, Timeout, cancellation.Token);

        await Assert.That(value).IsEqualTo(2);
    }
}
