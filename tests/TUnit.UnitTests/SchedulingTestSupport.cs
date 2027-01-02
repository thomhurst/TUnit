using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.OutputDevice;
using TUnit.Core;
using TUnit.Core.Interfaces;
using TUnit.Core.Tracking;
using TUnit.Engine.CommandLineProviders;
using TUnit.Engine.Interfaces;
using TUnit.Engine.Logging;
using TUnit.Engine.Scheduling;
using TUnit.Engine.Services;
using TUnit.Engine.Services.TestExecution;

using MtpLogLevel = Microsoft.Testing.Platform.Logging.LogLevel;

namespace TUnit.UnitTests;

/// <summary>
/// Builds stub tests and a scheduler around a fake coordinator, for tests of the scheduler.
/// </summary>
internal static class SchedulingTestSupport
{
    internal static TUnitFrameworkLogger CreateQuietLogger()
        => new(null!, null!, null!, new LogLevelProvider(new CommandLineOptions(logLevel: null)));

    internal static TUnitFrameworkLogger CreateRecordingLogger(Func<string, Task> onMessage)
        => new(null!, new TraceOutputDevice(onMessage), new NoOpLogger(), new LogLevelProvider(new CommandLineOptions(logLevel: "Trace")));

    internal static TestRunner CreateRunner(out FakeTestCoordinator coordinator, MaxParallelismLimiter? limiter = null, ObjectTracker? objectTracker = null, CancellationTokenSource? failFast = null)
    {
        coordinator = new FakeTestCoordinator();

        return new TestRunner(
            coordinator,
            isFailFastEnabled: failFast is not null,
            failFast ?? new CancellationTokenSource(),
            CreateQuietLogger(),
            objectTracker ?? new ObjectTracker(new(), GlobalContext.Current.Disposer),
            limiter ?? new MaxParallelismLimiter(() => 64));
    }

    internal static AbstractExecutableTest CreateTest(
        string testId,
        AbstractExecutableTest[]? dependencies = null,
        TestDependency[]? dependencyMetadata = null,
        IServiceProvider? services = null,
        AbstractExecutableTest? addedBy = null,
        params IParallelConstraint[] constraints)
    {
        var metadata = CreateMetadata(testId, dependencyMetadata);
        var beforeDiscoveryContext = new BeforeTestDiscoveryContext { TestFilter = null };
        var discoveryContext = new TestDiscoveryContext(beforeDiscoveryContext) { TestFilter = null };
        var sessionContext = new TestSessionContext(discoveryContext)
        {
            Id = Guid.NewGuid().ToString(),
            TestFilter = null
        };
        var assemblyContext = new AssemblyHookContext(sessionContext)
        {
            Assembly = typeof(SchedulingTestSupport).Assembly
        };
        var classContext = new ClassHookContext(assemblyContext)
        {
            ClassType = typeof(SchedulingTestSupport)
        };
        var builderContext = new TestBuilderContext
        {
            TestMetadata = metadata.MethodMetadata
        };
        var context = new TestContext(testId, services ?? new FakeServiceProvider(), classContext, builderContext, CancellationToken.None);

        var test = new StubExecutableTest
        {
            TestId = testId,
            Metadata = metadata,
            Arguments = [],
            Context = context,
            AddedBy = addedBy,
            Dependencies = dependencies?.Select(static dependency => CreateResolvedDependency(dependency)).ToArray() ?? []
        };

        foreach (var constraint in constraints)
        {
            ((ITestParallelization) test.Context).AddConstraint(constraint);
        }

        return test;
    }

    internal static ResolvedDependency CreateResolvedDependency(AbstractExecutableTest dependency, bool proceedOnFailure = false) => new()
    {
        Test = dependency,
        Metadata = TestDependency.FromMethodName(dependency.Metadata.TestMethodName, proceedOnFailure)
    };

    private static TestMetadata<SchedulingTestClass> CreateMetadata(string testId, TestDependency[]? dependencies)
    {
        var classMetadata = new ClassMetadata
        {
            Type = typeof(SchedulingTestClass),
            TypeInfo = new ConcreteType(typeof(SchedulingTestClass)),
            Name = nameof(SchedulingTestClass),
            Namespace = typeof(SchedulingTestClass).Namespace ?? string.Empty,
            Assembly = new AssemblyMetadata
            {
                Name = typeof(SchedulingTestClass).Assembly.GetName().Name ?? string.Empty
            },
            Parent = null,
            Parameters = [],
            Properties = []
        };

        return new TestMetadata<SchedulingTestClass>
        {
            TestClassType = typeof(SchedulingTestClass),
            TestMethodName = testId,
            TestName = testId,
            Dependencies = dependencies ?? [],
            FilePath = "Unknown",
            LineNumber = 0,
            AttributeFactory = () => [],
            MethodMetadata = new MethodMetadata
            {
                Type = typeof(SchedulingTestClass),
                TypeInfo = new ConcreteType(typeof(SchedulingTestClass)),
                Name = testId,
                GenericTypeCount = 0,
                ReturnType = typeof(void),
                ReturnTypeInfo = new ConcreteType(typeof(void)),
                Parameters = [],
                Class = classMetadata
            },
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

    internal sealed class SchedulingTestClass;

    private sealed class StubExecutableTest : AbstractExecutableTest
    {
        public override Task<object> CreateInstanceAsync() => Task.FromResult<object>(new object());

        public override Task InvokeTestAsync(object instance, CancellationToken cancellationToken)
        {
            _ = instance;
            _ = cancellationToken;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Stands in for the coordinator: passes each test (or skips it when it has a skip reason),
    /// optionally only once a task set for it completes, and records when each test ran.
    /// </summary>
    internal sealed class FakeTestCoordinator : ITestCoordinator
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, int> _callCounts = [];
        private readonly Dictionary<string, Task> _executionTasks = [];
        private readonly Dictionary<string, Exception> _failures = [];
        private readonly Dictionary<string, TaskCompletionSource> _started = [];
        private readonly List<string> _startOrder = [];
        private readonly Dictionary<string, (int Start, int End)> _intervals = [];
        private int _clock;
        private int _running;

        public int MaxRunning { get; private set; }

        public Action<AbstractExecutableTest>? OnStart { get; set; }

        public IReadOnlyList<string> StartOrder
        {
            get
            {
                lock (_lock)
                {
                    return _startOrder.ToArray();
                }
            }
        }

        public int GetCallCount(AbstractExecutableTest test)
        {
            lock (_lock)
            {
                return _callCounts.GetValueOrDefault(test.TestId);
            }
        }

        public void SetExecutionTask(AbstractExecutableTest test, Task executionTask)
        {
            lock (_lock)
            {
                _executionTasks[test.TestId] = executionTask;
            }
        }

        public void Fail(AbstractExecutableTest test)
        {
            lock (_lock)
            {
                _failures[test.TestId] = new InvalidOperationException($"{test.TestId} failed");
            }
        }

        /// <summary>Completes once <paramref name="test"/> has started.</summary>
        public Task Started(AbstractExecutableTest test)
        {
            lock (_lock)
            {
                if (!_started.TryGetValue(test.TestId, out var started))
                {
                    _started.Add(test.TestId, started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                }

                return started.Task;
            }
        }

        /// <summary>Whether the two tests ran at the same time at any point.</summary>
        public bool Overlapped(AbstractExecutableTest first, AbstractExecutableTest second)
        {
            lock (_lock)
            {
                var a = _intervals[first.TestId];
                var b = _intervals[second.TestId];
                return a.Start < b.End && b.Start < a.End;
            }
        }

        public async ValueTask ExecuteTestAsync(AbstractExecutableTest test, CancellationToken cancellationToken)
        {
            _ = cancellationToken;

            Task? executionTask;
            TaskCompletionSource? started;
            lock (_lock)
            {
                _callCounts[test.TestId] = _callCounts.GetValueOrDefault(test.TestId) + 1;
                _executionTasks.TryGetValue(test.TestId, out executionTask);
                _startOrder.Add(test.TestId);
                _intervals[test.TestId] = (++_clock, int.MaxValue);
                MaxRunning = Math.Max(MaxRunning, ++_running);
                if (!_started.TryGetValue(test.TestId, out started))
                {
                    _started.Add(test.TestId, started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                }
            }

            // OnStart may set the test's execution task, so it is read after.
            OnStart?.Invoke(test);
            lock (_lock)
            {
                _executionTasks.TryGetValue(test.TestId, out executionTask);
            }

            started.TrySetResult();

            try
            {
                if (executionTask is not null)
                {
                    await executionTask.ConfigureAwait(false);
                }
                else
                {
                    await Task.Yield();
                }
            }
            finally
            {
                Exception? failure;
                lock (_lock)
                {
                    _running--;
                    _intervals[test.TestId] = (_intervals[test.TestId].Start, ++_clock);
                    _failures.TryGetValue(test.TestId, out failure);
                }

                if (!string.IsNullOrEmpty(test.Context.SkipReason))
                {
                    test.SetResult(TestState.Skipped);
                }
                else
                {
                    test.SetResult(failure is null ? TestState.Passed : TestState.Failed, failure);
                }
            }
        }
    }

    internal sealed class FakeMessageBus : ITUnitMessageBus
    {
        public ValueTask Discovered(TestContext testContext) => default;

        public ValueTask InProgress(TestContext testContext) => default;

        public ValueTask Passed(TestContext testContext, DateTimeOffset start) => default;

        public ValueTask Failed(TestContext testContext, Exception exception, DateTimeOffset start) => default;

        public ValueTask Skipped(TestContext testContext, string reason) => default;

        public ValueTask Cancelled(TestContext testContext, DateTimeOffset start, IReadOnlyList<Artifact>? artifacts = null) => default;

        public ValueTask SessionArtifact(Artifact artifact) => default;
    }

    private sealed class FakeServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    /// <summary>
    /// A <see cref="TestDispatcher"/> over a fake coordinator, with the real planner.
    /// </summary>
    internal sealed class DispatcherHarness
    {
        public DispatcherHarness(int maxParallelTests = 64, CancellationTokenSource? failFast = null)
            : this(new MaxParallelismLimiter(() => maxParallelTests), failFast)
        {
        }

        public DispatcherHarness(MaxParallelismLimiter budget, CancellationTokenSource? failFast = null)
        {
            Budget = budget;
            Runner = CreateRunner(out var coordinator, Budget, failFast: failFast);
            Coordinator = coordinator;
            Queue = new DynamicTestQueue(new FakeMessageBus());
            Planner = new TestGraphPlanner(Locks, Budget, CreateQuietLogger());
        }

        public MaxParallelismLimiter Budget { get; }

        public ParallelLimitLockProvider Locks { get; } = new();

        public TestRunner Runner { get; }

        public FakeTestCoordinator Coordinator { get; }

        public DynamicTestQueue Queue { get; }

        public TestGraphPlanner Planner { get; }

        public List<AbstractExecutableTest> Unschedulable { get; } = [];

        /// <summary>Completes once the dispatcher has reported tests it cannot schedule.</summary>
        public Task UnschedulableReported => _unschedulableReported.Task;

        private readonly TaskCompletionSource _unschedulableReported = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Where the dispatcher learns whether a scope is being opened; fixtures only by default.</summary>
        public IScopeOpenings? Scopes { get; set; }

        /// <summary>Thrown when a batch of dynamic tests is planned, to fail that planning.</summary>
        public Exception? DynamicPlanningFailure { get; set; }

        /// <summary>The dispatcher's logger; a quiet one by default.</summary>
        public TUnitFrameworkLogger? Logger { get; set; }

        /// <summary>Thrown when the dispatcher reports tests it cannot schedule.</summary>
        public Exception? ReportFailure { get; set; }

        public async Task RunAsync(IEnumerable<AbstractExecutableTest> tests, CancellationToken cancellationToken = default)
        {
            var nodes = await Planner.PlanAsync(tests.ToList(), isDynamic: false);
            var dispatcher = new TestDispatcher(
                Runner,
                Budget,
                Queue,
                dynamicTests => DynamicPlanningFailure is { } failure
                    ? throw failure
                    : Planner.PlanAsync(dynamicTests, isDynamic: true),
                (stuck, _) =>
                {
                    Unschedulable.AddRange(stuck);
                    _unschedulableReported.TrySetResult();
                    return ReportFailure is { } failure ? throw failure : default;
                },
                Logger ?? CreateQuietLogger(),
                Scopes);

            await dispatcher.RunAsync(nodes, cancellationToken).WaitAsync(TimeSpan.FromMinutes(2));
        }
    }

    // Receives the scheduler's trace messages, letting a test act at a known point in the
    // scheduling loop (for example, between queueing a waiter and awaiting its signal).
    private sealed class TraceOutputDevice(Func<string, Task> onMessage) : IOutputDevice
    {
        private readonly Lock _lock = new();
        private readonly List<string> _messages = [];

        public bool Contains(string prefix)
        {
            lock (_lock)
            {
                return _messages.Exists(message => message.StartsWith(prefix, StringComparison.Ordinal));
            }
        }

        public Task DisplayAsync(IOutputDeviceDataProducer producer, IOutputDeviceData data, CancellationToken cancellationToken)
        {
            if (data is not FormattedTextOutputDeviceData textData)
            {
                return Task.CompletedTask;
            }

            lock (_lock)
            {
                _messages.Add(textData.Text);
            }

            return onMessage(textData.Text);
        }
    }

    private sealed class NoOpLogger : Microsoft.Testing.Platform.Logging.ILogger
    {
        public Task LogAsync<TState>(MtpLogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Task.CompletedTask;

        public void Log<TState>(MtpLogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }

        public bool IsEnabled(MtpLogLevel logLevel) => false;
    }

    private sealed class CommandLineOptions(string? logLevel) : ICommandLineOptions
    {
        public bool IsOptionSet(string optionName)
            => logLevel is not null && optionName == LogLevelCommandProvider.LogLevelOption;

        public bool TryGetOptionArgumentList(string optionName, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string[]? arguments)
        {
            if (IsOptionSet(optionName))
            {
                arguments = [logLevel!];
                return true;
            }

            arguments = null;
            return false;
        }
    }
}
