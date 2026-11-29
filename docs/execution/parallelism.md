# Controlling Parallelism

TUnit runs all tests in parallel by default. This page covers three attributes that give you fine-grained control when you need it.

Performance

Parallel execution is a major contributor to TUnit's speed advantage. See the [performance benchmarks](/docs/benchmarks/.md) for real-world data.

## Default Behavior[​](#default-behavior "Direct link to Default Behavior")

With no attributes, every test is eligible to run concurrently. At most 2 x the processor count run at once. Change this limit with `--maximum-parallel-tests`, the `TUNIT_MAX_PARALLEL_TESTS` environment variable or `context.Settings.Parallelism.MaximumParallelTests`. For most test suites the default is the fastest option and requires no configuration. If your tests share a resource with limited capacity, such as a database connection pool, lower the limit for those tests with `[ParallelLimiter<T>]`: extra concurrent tests add no throughput and only wait inside their test bodies, which counts toward `[Timeout]`.

Async tests and the thread pool

TUnit uses the standard .NET thread pool and, like most .NET applications, is susceptible to thread pool starvation. Blocking calls or heavy CPU-bound `Task.Run` work can delay async continuations in other tests and cause timed waits to expire.

By default, the pool adds threads beyond its minimum only about once or twice per second, so a burst of blocking tests can delay timers and `[Timeout]` handling in unrelated tests. To reduce this, TUnit watches the thread pool while tests run. If queued work waits for a thread while most CPUs are idle, TUnit raises the pool's minimum worker thread count to the maximum number of parallel tests plus one per processor. If the pool is still starved once it has grown that far (for example because keyed `[NotInParallel]` tests run alongside the parallel limit), TUnit doubles the minimum, up to 64 threads per processor. The raised minimum lasts for the rest of the run. Suites that do not block never trigger this, so they keep the default thread count. TUnit never lowers a minimum that you configured yourself. To turn this off, set `context.Settings.Execution.ThreadPoolTuningEnabled = false` in a `[Before(HookType.TestDiscovery)]` hook (see [Programmatic Configuration](/docs/reference/programmatic-configuration.md)), or set the `TUNIT_DISABLE_THREADPOOL_TUNING=1` environment variable.

When a test times out, the error message includes a thread pool snapshot. If the pool looked saturated, the message says the timeout may come from blocking calls in other tests.

Use proper async throughout your tests: `await` asynchronous APIs instead of blocking with `.Wait()`, `.Result`, or `.GetAwaiter().GetResult()`. Await asynchronous I/O directly rather than wrapping it in `Task.Run`; `Task.Run` still uses the same thread pool.

For heavy CPU-bound tests, use a shared [`ParallelLimiter<T>`](#parallellimitert--limiting-concurrent-test-count) to reduce concurrency for those tests. The limiter caps concurrent tests that share it, not the number of tasks each test creates.

## `[NotInParallel]` — Disabling Parallelism[​](#notinparallel--disabling-parallelism "Direct link to notinparallel--disabling-parallelism")

Add `[NotInParallel]` to prevent a test from running at the same time as other constrained tests.

It accepts an optional array of **constraint keys**. Tests that share any key will never overlap. Tests with no common key may still run concurrently.

If no keys are supplied, the test runs completely alone — no other test executes at the same time.

```
using TUnit.Core;



namespace MyTestProject;



public class MyTestClass

{

    private const string DatabaseTest = "DatabaseTest";

    private const string RegistrationTest = "RegistrationTest";

    private const string ParallelTest = "ParallelTest";



    [Test]

    [NotInParallel(DatabaseTest)]

    public async Task MyTest()

    {

        var count = await Database.GetUserCountAsync();

        await Assert.That(count).IsGreaterThanOrEqualTo(0);

    }



    [Test]

    [NotInParallel(new[] { DatabaseTest, RegistrationTest })]

    public async Task MyTest2()

    {

        var user = await Database.CreateUserAsync("alice");

        await Assert.That(user.Name).IsEqualTo("alice");

    }



    [Test]

    [NotInParallel(ParallelTest)]

    public async Task MyTest3()

    {

        var result = await Api.PingAsync();

        await Assert.That(result.IsSuccess).IsTrue();

    }

}
```

`MyTest` and `MyTest2` share the `DatabaseTest` key, so they never overlap. `MyTest3` has a different key and may run alongside either of them.

### Global `[NotInParallel]`[​](#global-notinparallel "Direct link to global-notinparallel")

Disable parallelism for every test in an assembly (run all tests sequentially):

```
[assembly: NotInParallel]
```

## `[ParallelGroup]` — Grouping Tests into Phases[​](#parallelgroup--grouping-tests-into-phases "Direct link to parallelgroup--grouping-tests-into-phases")

`[ParallelGroup("key")]` batches classes into groups. Tests within the same group run in parallel with each other, but no tests from other groups run at the same time. The engine finishes one group entirely before starting the next.

```
using TUnit.Core;



namespace MyTestProject;



[ParallelGroup("Database")]

public class UserRepositoryTests

{

    [Test]

    public async Task Create_User()

    {

        var user = await UserRepository.CreateAsync("alice");

        await Assert.That(user.Name).IsEqualTo("alice");

    }



    [Test]

    public async Task Delete_User()

    {

        await UserRepository.DeleteAsync("bob");

        var exists = await UserRepository.ExistsAsync("bob");

        await Assert.That(exists).IsFalse();

    }

}



[ParallelGroup("Database")]

public class OrderRepositoryTests

{

    [Test]

    public async Task Create_Order()

    {

        var order = await OrderRepository.CreateAsync("item-1");

        await Assert.That(order.Id).IsNotEmptyGuid();

    }

}



[ParallelGroup("ExternalApi")]

public class PaymentApiTests

{

    [Test]

    public async Task Charge_Succeeds()

    {

        var result = await PaymentApi.ChargeAsync(100);

        await Assert.That(result.Success).IsTrue();

    }

}
```

`UserRepositoryTests` and `OrderRepositoryTests` share the `"Database"` group, so all their tests run together. `PaymentApiTests` is in `"ExternalApi"` and runs in a separate phase.

Tests not assigned to any group run separately under normal parallel execution rules.

## `[ParallelLimiter<T>]` — Limiting Concurrent Test Count[​](#parallellimitert--limiting-concurrent-test-count "Direct link to parallellimitert--limiting-concurrent-test-count")

`[ParallelLimiter<T>]` caps how many tests sharing the same limiter type can run concurrently. The generic type argument must implement `IParallelLimit` with a public parameterless constructor.

Tests waiting for their limiter do not hold back other tests: while two tests run under a limit of 2, the rest of the `--maximum-parallel-tests` budget goes to tests that can run. The same holds for a test waiting for a `[DependsOn]` dependency that is already running.

The limit is shared across **all** tests referencing the same `IParallelLimit` type. Tests with a different limiter type or no limiter are unaffected.

An explicit `[ParallelLimiter<T>]` always takes precedence over a limiter set programmatically through `TestRegisteredContext.SetParallelLimiter`, including one supplied by an executor. This precedence does not depend on registration callback order. Without an explicit attribute, the last programmatic limiter applies.

```
using TUnit.Core;



namespace MyTestProject;



[ParallelLimiter<MyParallelLimit>]

public class MyTestClass

{

    [Test, Repeat(10)]

    public async Task MyTest()

    {

        await Assert.That(true).IsTrue();

    }



    [Test, Repeat(10)]

    public async Task MyTest2()

    {

        await Assert.That(1 + 1).IsEqualTo(2);

    }

}



public record MyParallelLimit : IParallelLimit

{

    public int Limit => 2;

}
```

With a limit of `2`, at most two of these 20 test invocations execute at the same time.

### Assembly-Level Limiter[​](#assembly-level-limiter "Direct link to Assembly-Level Limiter")

```
[assembly: ParallelLimiter<MyAssemblyParallelLimit>]



public record MyAssemblyParallelLimit : IParallelLimit

{

    public int Limit => 2;

}
```

More specific attributes override less specific ones. Precedence: Method > Class > Assembly.

### Adaptive Limiter[​](#adaptive-limiter "Direct link to Adaptive Limiter")

Experimental

Adaptive limiters are experimental. Their behavior may change, or they may be removed, in a future release. Implementing `IAdaptiveParallelLimit` reports diagnostic `TUNITEXP001`; suppress it to opt in, for example with `#pragma warning disable TUNITEXP001`.

A limiter's limit is often a guess. It usually protects something TUnit cannot observe, such as a database server's connections: too low and tests queue for no reason, too high and they time out. To let TUnit find the limit during the run, implement `IAdaptiveParallelLimit` in place of `IParallelLimit`. It adds two properties:

| Property       | Meaning                                                                         |
| -------------- | ------------------------------------------------------------------------------- |
| `Limit`        | The limit the run starts at.                                                    |
| `MinimumLimit` | The lowest limit TUnit goes to. Never less than 1, and never more than `Limit`. |
| `MaximumLimit` | The highest limit TUnit goes to. Never less than `Limit`.                       |

Use the type with `[ParallelLimiter<T>]` as you would any other limiter. No command-line flag is needed, and adaptive parallelism does not have to be on.

TUnit measures how many of the tests behind the limiter finish per second, and only while the limiter is full, so that the limit is what holds tests back:

* **Raising.** Once two measurements in a row agree, TUnit raises the limit by half and measures again. It keeps the raise only if throughput rose by a fair share of it: 15% more for a 50% raise. Otherwise it puts the limit back.
* **Lowering.** After a raise was put back, TUnit tries a quarter fewer from the same limit, and keeps the lower limit if throughput held: the tests are waiting on something other than the limiter, and fewer of them at once each spend less time waiting inside their bodies. A limit that has never had a raise rejected is not lowered.
* **Failing tests.** When tests behind the limiter fail during a raise that is being measured, and none failed in the measurements before it, TUnit puts the limit back at once and does not raise it past that point again in the run. Those tests still fail: set `MaximumLimit` to a value the protected resource can take. Tests that were already failing before the raise do not count against it, and then only throughput decides.
* **Waiting.** After a change that was put back, TUnit waits 10 seconds before trying the same direction again, doubling up to 2 minutes.

Only one limit is tried at a time. While a limiter is being measured, no other limiter is, and adaptive parallelism does not start a trial of the session-wide limit, because each change would alter the throughput the other is judged by. When the number of tests the session runs at once changes anyway (memory pressure, or another process joining a [shared budget](#sharing-the-limit-between-test-processes)), the measurement in progress is dropped, the limit goes back, and the trial starts again later.

Each adaptive limiter gets a line at the end of the run, and `--log-level Debug` shows every change with its reason:

```
Adaptive [ParallelLimiter] PostgresHosts: the limit ranged from 4 to 9 over 3 changes (1 put back because it did not help) and ended at 6
```

Adaptive limiters require .NET 8 or later and run on Windows, Linux and macOS. Elsewhere the limit stays at `Limit`.

## Setting Maximum Parallel Tests[​](#setting-maximum-parallel-tests "Direct link to Setting Maximum Parallel Tests")

You can cap the total number of concurrent tests globally using the command line or an environment variable:

```
# Command-line flag

dotnet run --project MyTests -- --maximum-parallel-tests 4



# Environment variable

TUNIT_MAX_PARALLEL_TESTS=4 dotnet run --project MyTests
```

You can also set this programmatically via `context.Settings.Parallelism.MaximumParallelTests` in a `[Before(HookType.TestDiscovery)]` hook. See the [Programmatic Configuration](/docs/reference/programmatic-configuration.md) reference for details.

## Adaptive Parallelism[​](#adaptive-parallelism "Direct link to Adaptive Parallelism")

Experimental

Adaptive parallelism is experimental. Its behavior may change, or it may be removed, in a future release. Using `context.Settings.Parallelism.Adaptive` in code reports diagnostic `TUNITEXP001`; suppress it to opt in, for example with `#pragma warning disable TUNITEXP001`.

A fixed limit suits some suites better than others. Tests that mostly await I/O leave the machine idle at 2 x the processor count, while tests that use a lot of memory can exhaust it at the same number. With adaptive parallelism, TUnit changes the limit while the run is in progress. It is off by default.

```
# Command-line flag

dotnet run --project MyTests -- --adaptive-parallelism



# Environment variable

TUNIT_ADAPTIVE_PARALLELISM=1 dotnet run --project MyTests
```

You can also set `context.Settings.Parallelism.Adaptive = true` in a `[Before(HookType.TestDiscovery)]` hook.

The run starts at the limit a run without adaptive parallelism uses: `--maximum-parallel-tests` when you set it, or 2 x the processor count. A move away from that limit has to pay for itself in completed tests per second. TUnit measures throughput, changes the limit, measures again, and puts the limit back if the change did not help. It starts only once two measurements in a row agree, so a suite whose throughput is still changing (a shared fixture starting, for example) is left alone until it settles. After a change that did not help, it waits before trying another. For a raise the wait is 5 seconds at first, doubling up to 30 seconds. For a lowering it is 15 seconds at first, doubling up to 2 minutes.

* **Raising.** When every slot is in use, CPU use is below 80%, memory use is below about 80%, and nothing is waiting for a CPU, TUnit raises the limit by half. It keeps the raise only if throughput rose by a fair share of it: 15% more for a 50% raise. A raise above the starting limit that leaves the CPUs 90% busy or more is put back within about half a second, without waiting for the measurement.
* **Lowering for CPU.** When the CPUs are saturated, work is waiting for one, and the test process together with the processes it started uses at least half of the machine's CPU capacity, TUnit lowers the limit by a quarter. It keeps the lower limit only if throughput held in two measurements in a row: one or more steps down may cost at most 7.5% in total. CPU-bound tests lose nothing with fewer running at once, so the lower limit stays. Tests that mostly wait on I/O do lose, so the limit goes back. Above the starting limit, saturated CPUs are enough to try a lower limit, whether or not work is waiting and whichever process uses them. TUnit never lowers the limit below the processor count for this reason.
* **Holding under other processes' load.** At the starting limit or below it, when the CPUs are saturated but the test process and the processes it started use less than half of the machine's CPU capacity, the limit stays where it is. Running fewer tests could not relieve the CPUs, and throughput measured while other processes move the load says little. This is the usual case on a CI runner that runs several test processes at once. Browsers and other programs the tests start count as the test process's own load, and so does whatever those start. Containers do not, because they are children of the container runtime, and neither does a process whose parent has exited. Suites that spend most of their CPU time in containers are therefore not lowered for CPU. When a container CPU quota is what throttles the test process, the share is measured against the quota instead of the machine, so a process at its quota always counts as the cause.
* **Lowering for memory.** When the machine or container is nearly out of memory, TUnit halves the limit at once, without a trial, because swapping or an out-of-memory kill costs more than a slower run.
* **Returning.** After memory pressure, TUnit steps back up as soon as the machine has headroom. After a lowering for CPU that was kept, it steps back up once the CPUs have gone 15 seconds without being saturated, and otherwise tries the step up like any other raise after the same wait. The wait doubles, up to 2 minutes, each time the way back fails: the limit came back and was lowered again, or the trial was put back. Tests that alternate between CPU-bound work and waiting therefore settle at the lower limit and do not move back and forth.

Running tests are never interrupted; a lower limit takes effect as they finish.

### Bounds[​](#bounds "Direct link to Bounds")

|             | Default                                                                       | Change it with                                                                                                                      |
| ----------- | ----------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------- |
| **Start**   | `--maximum-parallel-tests` when you set it, otherwise 2 x the processor count | `--maximum-parallel-tests`                                                                                                          |
| **Highest** | `--maximum-parallel-tests` when you set it, otherwise 8 x the processor count | `--adaptive-max-parallel-tests`, `TUNIT_ADAPTIVE_MAX_PARALLEL_TESTS` or `context.Settings.Parallelism.AdaptiveMaximumParallelTests` |
| **Lowest**  | A quarter of the start (at most a quarter of 2 x the processor count)         | `--adaptive-min-parallel-tests`, `TUNIT_ADAPTIVE_MIN_PARALLEL_TESTS` or `context.Settings.Parallelism.AdaptiveMinimumParallelTests` |

```
# Start at 8, let the run go as high as 64

dotnet run --project MyTests -- --adaptive-parallelism --maximum-parallel-tests 8 --adaptive-max-parallel-tests 64



# Tests that each use a lot of memory: let memory pressure take the limit down to 1

dotnet run --project MyTests -- --adaptive-parallelism --adaptive-min-parallel-tests 1
```

The highest bound wins when the two cross, and the start moves inside them. The lowest bound is how far memory pressure can take the limit. Lowering for CPU still stops at the processor count, or at the lowest bound when that is higher. The bounds have no effect without adaptive parallelism.

Adaptive parallelism reacts to memory pressure after it appears, so tests that each start a large process (a browser, for example) can still exhaust memory before the limit comes down. For those, also start low with `--maximum-parallel-tests`, or cap them with `[ParallelLimiter<T>]`.

### What TUnit measures[​](#what-tunit-measures "Direct link to What TUnit measures")

The readings cover the whole machine, not only the test process, because other test processes, child processes and containers share it.

|             | CPU                                                                                                                                                                                                           | Memory                                                                                                                                                                                            |
| ----------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Linux**   | Busy time from `/proc/stat`. Work is waiting for a CPU when the kernel's pressure stall information reports tasks stalled, or a container's CPU quota throttled the process, for a tenth of the time or more. | Available memory from `/proc/meminfo`, or the container's limit and usage under cgroup v2. Nearly out of memory means 95% in use, or tasks repeatedly stalled waiting for memory to be reclaimed. |
| **Windows** | Busy time across all processor groups.                                                                                                                                                                        | Physical memory in use; 95% counts as nearly out.                                                                                                                                                 |
| **macOS**   | Busy time across all processors.                                                                                                                                                                              | The kernel's own memory pressure level: a warning stops the limit being raised, and critical counts as nearly out.                                                                                |

On every system, thread pool work that waits 100 ms or more for a thread while the CPUs are at least 95% busy also counts as work waiting for a CPU. A container's CPU quota and memory limit are read under cgroup v2 only.

Machine load alone does not move the limit. Tests that wait on a shared resource, such as a database connection pool, leave the CPU idle, but running more of them only makes each one wait longer. Tests on a machine that other processes keep busy see saturated CPUs, but running fewer of them only gives throughput away, so TUnit holds the limit there. Because TUnit keeps a change only when the measurement supports it, such suites stay at the starting limit. `[ParallelLimiter<T>]` is still the right tool when you know a group of tests shares limited capacity.

The summary at the end of the run reports the range the limit moved in, how many changes were put back, and how long the run spent at each limit. It then gives the average CPU use of the machine and of the test process, how long saturated CPUs were left alone because other processes caused the load, and the reason that most often kept the limit from being raised:

```
Adaptive parallelism: the parallel test limit ranged from 16 to 36 over 3 changes (1 put back because it did not help) and ended at 24. Time at each limit: 16 for 12s, 24 for 1m 40s, 36 for 4s. The machine's CPUs were 71% busy on average, and this process alone used 58% of them. Most common reason for not raising the limit: the CPUs have no headroom
```

On a machine that other test processes share, it reads like this:

```
Adaptive parallelism: the parallel test limit stayed at 8. The machine's CPUs were 98% busy on average, and this process alone used 12% of them. For 3m 20s the CPUs were saturated while this process and its child processes used less than half of them, so the limit was not lowered for CPU saturation. Most common reason for not raising the limit: the CPUs have no headroom
```

The test process's figure does not include the processes the tests start, such as browsers. TUnit reads those only while the figure can change a decision: while the CPUs are nearly saturated and the test process alone uses less than half of them. When it has read them, the summary adds their share over that time:

```
The machine's CPUs were 97% busy on average, and this process alone used 4% of them. Its child processes used 61% in the 2m 10s they were measured, which is while the CPUs were nearly saturated
```

Containers are never included in either figure. A database or another service that the tests start in a container runs under the container runtime, not under the test process, so a suite whose CPU time goes to containers reads as a small share of a busy machine, and its limit is held, not lowered.

Run with `--log-level Debug`, or set `TUNIT_LOG_LEVEL=Debug` when you cannot change the arguments, to see each change and its reason, with the CPU use of the whole machine and of the test process. A busy machine with an idle test process means the load comes from elsewhere, such as other test processes on the same machine. The same log says why the limit is not being raised whenever that reason changes, for example `not raising the limit of 36: the CPUs have no headroom`, so a limit that never moved is explained too. If a test fails only under adaptive parallelism, rerun with `--maximum-parallel-tests` set to the highest limit reported to reproduce that level of concurrency with a fixed limit.

Adaptive parallelism requires .NET 8 or later and runs on Windows, Linux and macOS. Elsewhere the limit stays fixed.

## Sharing the Limit Between Test Processes[​](#sharing-the-limit-between-test-processes "Direct link to Sharing the Limit Between Test Processes")

Experimental

Sharing the limit between test processes is experimental. Its behavior may change, or it may be removed, in a future release.

Each test process sizes its limit as if it had the whole machine. A CI job that runs several test projects at once therefore starts far more tests than the machine has processors: three projects on a 4-processor runner start 3 x 8 = 24 tests between them.

Set `TUNIT_SHARED_PARALLEL_BUDGET` to the same name in every one of those processes, and they split one limit between them:

```
export TUNIT_SHARED_PARALLEL_BUDGET=ci-tests

dotnet run --project Api.Tests &

dotnet run --project Services.Tests &

dotnet run --project Web.Tests &

wait
```

* The budget is the limit a process would have alone without adaptive parallelism: `--maximum-parallel-tests` when you set it, or 2 x the processor count. Give every process the same value.
* Each process that is running tests takes an equal part: 3, 3 and 2 of a budget of 8. A process always runs at least one test at a time, so more processes than the budget has slots still all make progress.
* When a process finishes, the others take over its part within about half a second. The same holds for a process that crashes or is killed, except in the first five seconds after it joined, when the others can take up to five seconds to notice. A process joins only once it starts running tests, so time spent building or discovering tests takes no part.
* Running tests are never interrupted. A smaller part takes effect as they finish.

The parts are equal whatever each process has left to run: a process whose remaining tests are few, or held by a `[NotInParallel]` constraint, keeps its part until it finishes.

With [adaptive parallelism](#adaptive-parallelism), a process's part is the most it runs, and the adaptive limit moves below it.

The processes find each other through files in the temporary directory that each holds open, so they must run on the same machine, as the same user, and see the same temporary directory. Processes in separate containers do not share a budget. When the temporary directory cannot be written, or is on a file system that does not lock open files, the process logs a warning and uses its whole limit. The summary at the end of the run says how the budget was split:

```
Shared parallel budget 'ci-tests': up to 3 test processes shared a budget of 8, and this one ran at most 2 to 8 tests in parallel
```

## When to Use Which[​](#when-to-use-which "Direct link to When to Use Which")

| Scenario                                                                               | Attribute                                                                   |
| -------------------------------------------------------------------------------------- | --------------------------------------------------------------------------- |
| Tests must never overlap (e.g., shared database state)                                 | `[NotInParallel("key")]`                                                    |
| Groups of tests can overlap internally but must be isolated from other groups          | `[ParallelGroup("key")]`                                                    |
| Tests can overlap but you need to cap concurrency (e.g., limited external connections) | `[ParallelLimiter<T>]`                                                      |
| Same, but the right cap is a guess                                                     | `[ParallelLimiter<T>]` with an [adaptive limiter](#adaptive-limiter)        |
| Several test processes run at once on one machine                                      | [`TUNIT_SHARED_PARALLEL_BUDGET`](#sharing-the-limit-between-test-processes) |
| Disable all parallelism for an assembly                                                | `[assembly: NotInParallel]`                                                 |

## Caveats[​](#caveats "Direct link to Caveats")

* If a test uses `[DependsOn(nameof(OtherTest))]` and the dependency has a different parallel limiter or group, ordering is not guaranteed.
* `[NotInParallel]` without keys is the most restrictive — the test runs completely alone. Use constraint keys when possible to allow unrelated tests to proceed.
