
<!-- doc-test-shared -->

# Property Injection

TUnit's AOT-compatible property injection system makes it easy to initialize properties on your test class with compile-time safety and excellent performance.

Your properties must be marked with the `required` keyword and then simply place a data attribute on it.
The required keyword keeps your code clean and correct. If a property isn't passed in, you'll get a compiler warning, so you know something has gone wrong. It also gets rid of any pesky nullability warnings.

## AOT-Compatible Property Attributes

Supported attributes for properties in AOT mode:
- **MethodDataSource** - Data sources via calling a method
- **`ClassDataSource<T>`** - A data source that injects in T
- **DataSourceGeneratorAttribute** - Source-generated data (first item only)

For dependency injection with service providers, inherit from `DependencyInjectionDataSourceAttribute<TScope>` to create custom attributes. See [Dependency Injection](./dependency-injection.md) documentation for details.

For instance properties with nullable value types, `Create(scope, type)` receives the declared property type in both modes. For example, an `int?` property requests `typeof(int?)`. If your container registers only the underlying value type, resolve `Nullable.GetUnderlyingType(type) ?? type` in your custom source. Pass `type` through unchanged if the container has distinct registrations for both types.

The generator emits direct property access where possible. Virtual `init` setters use reflection so injection reaches the override even when it has its own backing field.

If a derived class hides a readable, annotated base property with an unannotated `new` property, TUnit still calls the base setter. Reflection mode previously skipped the base property when the new property was writable. The base data source can now run and fail setup if it throws.

When a fixture type has no generated registration, TUnit needs reflection metadata to recognize overrides of inherited getters and setters. Trimming that metadata can cause an inherited delegate to call an override marked `[Obsolete("Retired", true)]`, even on a public fixture. Preserve the fixture's public properties, for example with `[DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(MyFixture))]` on a reachable factory method.

For a nested object, `[MethodDataSource(nameof(Rows))]` looks for `Rows` on the object receiving the property in both modes. Generated tests previously could use the enclosing test instance. To use a static provider on the test class, specify `[MethodDataSource(typeof(MyTests), nameof(MyTests.Rows))]`.

When an inherited property uses `[MethodDataSource(nameof(Rows))]`, a matching static `Rows` on the derived fixture can supply its value during registration. If that provider throws, registration fails. Use `[MethodDataSource(typeof(Base), nameof(Base.Rows))]` to select the base provider explicitly.

For tuple arguments, the generator follows up to 50 `System.Tuple` subclass links across a tuple and its `TRest` chain. If the chain exceeds this limit, the generator skips provider discovery for the entire tuple, including its first seven elements. In trimmed builds, preserve the affected providers explicitly with `DynamicDependency`.

## Async Property Initialization

When a fixture inherits an initializer property, the generator can include getters accessible from generated code. A protected getter on a plain base class can be missed when the derived fixture has its own generated list, even if reflection discovers the getter. Expose a public getter for consistent discovery in both modes.

TUnit can read inherited initializer properties synchronously before setup finishes, even during cleanup after a failed registration. Getters must return promptly and should avoid throwing. Put setup that can fail or needs to wait in `InitializeAsync`.

Properties can implement `IAsyncInitializer` for complex setup scenarios with automatic lifecycle management:

:::warning Discovery Phase vs Execution Phase
`IAsyncInitializer` runs during **test execution**, not during **test discovery**.

Test discovery happens when:
- Your IDE loads/reloads the project
- You run `dotnet run --list-tests`
- CI/CD systems enumerate tests before running them

During discovery, `IAsyncInitializer` has **not yet run**, so properties will be uninitialized. If you use `InstanceMethodDataSource` or similar features that access instance properties during discovery, you may get empty data or no tests generated.

**When you need discovery-time initialization**, use `IAsyncDiscoveryInitializer` instead (see [Discovery Phase Initialization](#discovery-phase-initialization) below).
:::

```csharp
using TUnit.Core;

namespace MyTestProject;

public class AsyncPropertyExample : IAsyncInitializer, IAsyncDisposable
{
    public bool IsInitialized { get; private set; }
    public string? ConnectionString { get; private set; }

    public async Task InitializeAsync()
    {
        await Task.Delay(10); // Simulate async setup
        ConnectionString = "Server=localhost;Database=test";
        IsInitialized = true;
    }

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(1); // Cleanup
        IsInitialized = false;
        ConnectionString = null;
    }
}
```

## Discovery Phase Initialization

### When Discovery Initialization is Needed

Most tests don't need discovery-time initialization. Discovery-time initialization is only required when:

1. You use `InstanceMethodDataSource` and the data source method returns **dynamically loaded data** (not predefined values)
2. The test case enumeration depends on async-loaded data (e.g., querying a database for test cases)

**Performance Note:** Discovery happens frequently (IDE reloads, project switches, `--list-tests`), so discovery-time initialization runs more often than test execution. Avoid expensive operations in `IAsyncDiscoveryInitializer` when possible.

### IAsyncInitializer vs IAsyncDiscoveryInitializer

| Interface | Runs During | Use Case |
|-----------|------------|----------|
| `IAsyncInitializer` | Test execution (after `[Before(Class)]`) | Starting containers, DB connections, expensive resources |
| `IAsyncDiscoveryInitializer` | Test discovery (before test enumeration) | Loading data needed to generate test cases |

Discovery happens frequently (IDE reloads, `--list-tests`, CI enumeration), so **prefer `IAsyncInitializer`** unless your test case generation depends on async-loaded data.

See [Test Lifecycle — Initialization Interfaces](lifecycle.md#initialization-interfaces) for the full timing diagram.

### Example: Discovery-Time Initialization

When `InstanceMethodDataSource` returns dynamically loaded data, use `IAsyncDiscoveryInitializer` so the data is available during test enumeration:

```csharp
public class TestDataFixture : IAsyncDiscoveryInitializer, IAsyncDisposable
{
    private List<string> _testCases = [];

    public async Task InitializeAsync()
    {
        // Runs during DISCOVERY, before test enumeration
        _testCases = [.. await LoadTestCasesFromDatabaseAsync()];
    }

    public IEnumerable<string> GetTestCases() => _testCases;

    public async ValueTask DisposeAsync()
    {
        _testCases.Clear();
    }
}

public class MyTests
{
    [ClassDataSource<TestDataFixture>(Shared = SharedType.PerClass)]
    public required TestDataFixture Fixture { get; init; }

    public IEnumerable<string> TestCases => Fixture.GetTestCases();

    [Test]
    [InstanceMethodDataSource(nameof(TestCases))]
    public async Task MyTest(string testCase)
    {
        await Assert.That(testCase).IsNotNullOrEmpty();
    }
}
```

:::tip
If your test case IDs are predefined (not loaded at runtime), use `IAsyncInitializer` instead — it avoids running expensive initialization during every discovery pass.
:::

For more troubleshooting, see [Tests Not Discovered](../troubleshooting.md#tests-not-discovered).

## Basic Property Injection Examples

```csharp
using TUnit.Core;

namespace MyTestProject;

public class PropertySetterTests
{
    // Static method data source injection
    [MethodDataSource(nameof(GetMethodData))]
    public required string Property2 { get; init; }

    // Class-based data source injection
    [ClassDataSource<InnerModel>]
    public required InnerModel Property3 { get; init; }

    // Globally shared data source
    [ClassDataSource<InnerModel>(Shared = SharedType.PerTestSession)]
    public required InnerModel Property4 { get; init; }

    // Class-scoped shared data source
    [ClassDataSource<InnerModel>(Shared = SharedType.PerClass)]
    public required InnerModel Property5 { get; init; }

    // Keyed shared data source
    [ClassDataSource<InnerModel>(Shared = SharedType.Keyed, Key = "Key")]
    public required InnerModel Property6 { get; init; }

    // Source-generated data injection
    [Arguments("generated_value")]
    public required string Property7 { get; init; }

    // Async initialization example (IAsyncInitializer)
    [ClassDataSource<AsyncPropertyExample>]
    public required AsyncPropertyExample AsyncService { get; init; }

    [Test]
    public async Task Test()
    {
        // All properties are automatically initialized before this test runs
        await Assert.That(Property2).IsNotNull();
        await Assert.That(Property3).IsNotNull();
        await Assert.That(AsyncService.IsInitialized).IsTrue();

        Console.WriteLine($"Property7: {Property7}");
    }

    // Static data source method for Property2 - returns a single value for property injection
    public static string GetMethodData() => "method_data_value";
}

// Example model for ClassDataSource
public class InnerModel
{
    public string Name { get; set; } = "";
    public int Value { get; set; }
}
```

## Nested Property Injection

Use a readable property for dependencies that TUnit must initialize or dispose. A write-only setter can accept a scalar such as an `int`, `string`, enum or nullable number. For other declared types, including `object`, nested injection requires a getter before it acquires the value.

If a fixture is shared across rows, its setters must not retain values they reject. TUnit can dispose a row's dependencies when that row ends, so later rows must not use those values.

One of TUnit's most powerful features is nested property injection with automatic initialization. This allows you to inject objects into other objects created via data sources, enabling advanced test orchestration with relatively simple code. TUnit handles all the complex aspects like initialization order and object lifetimes.

### How It Works

When you use property injection with data source attributes, those injected objects can themselves have injected properties. TUnit will:
1. Resolve the entire dependency graph
2. Create objects in the correct order
3. Initialize them (if they implement `IAsyncInitializer`)
4. Inject them into parent objects
5. Dispose of them when appropriate (if they implement `IAsyncDisposable`)

### Example: Complex Test Infrastructure

Here's a comprehensive example showing how to orchestrate multiple test containers and a web application:

```csharp
// In-memory SQL container that auto-starts and stops
public class InMemorySql : IAsyncInitializer, IAsyncDisposable
{
    private IContainer? _container;

    public IContainer Container => _container
        ?? throw new InvalidOperationException("Container not initialized");

    public async Task InitializeAsync()
    {
        _container = new ContainerBuilder("postgres:18")
            .WithEnvironment("POSTGRES_PASSWORD", "password")
            .Build();

        await _container.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container != null)
        {
            await _container.DisposeAsync();
        }
    }
}

// Apply the same pattern for other services (Redis, message buses, etc.)

// Web application factory that depends on infrastructure services
public class InMemoryWebApplicationFactory : WebApplicationFactory<Program>, IAsyncInitializer
{
    // Inject required infrastructure - shared per test session
    [ClassDataSource<InMemorySql>(Shared = SharedType.PerTestSession)]
    public required InMemorySql Sql { get; init; }

    public Task InitializeAsync()
    {
        // Force server creation to validate configuration
        _ = Server;
        return Task.CompletedTask;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((context, configBuilder) =>
        {
            // Injected properties are already initialized!
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "PostgreSql:ConnectionString", Sql.Container.GetConnectionString() }
            });
        });
    }
}

// Your test class - clean and simple!
public class IntegrationTests
{
    // Just inject what you need - TUnit handles the entire dependency graph
    [ClassDataSource<InMemoryWebApplicationFactory>]
    public required InMemoryWebApplicationFactory WebApplicationFactory { get; init; }

    [Test]
    public async Task Full_Integration_Test()
    {
        // Everything is initialized in the correct order!
        var client = WebApplicationFactory.CreateClient();

        var response = await client.GetAsync("/api/products");
        await Assert.That(response.IsSuccessStatusCode).IsTrue();
    }
}
```

### Benefits of Nested Property Injection

1. **Simplified Test Setup**: You only need to declare what you need; TUnit handles the complex orchestration
2. **Automatic Lifecycle Management**: Objects are initialized in dependency order and disposed in reverse order
3. **Shared Resources**: Use `SharedType` to control object lifetime and reuse expensive resources
4. **Type Safety**: Everything is strongly typed with compile-time checking
5. **Clean Test Code**: Your tests focus on testing, not on infrastructure setup

### Sharing Strategies

When using nested property injection, the `Shared` parameter controls object lifetime and reuse. Use `SharedType.PerTestSession` for expensive resources like containers. See [ClassDataSource](class-data-source.md) for all options.

### Best Practices

1. **Use Appropriate Sharing**: Share expensive resources like test containers using `PerTestSession`
2. **Implement IAsyncInitializer**: For complex setup that requires async operations
3. **Implement IAsyncDisposable**: Ensure proper cleanup of resources
4. **Order Independence**: Don't rely on initialization order between sibling properties
5. **Error Handling**: Initialization failures will fail the test with clear error messages
6. **Keep getters nonblocking**. While discovering a static fixture, TUnit can delay another session's final release of a shared dependency until it knows which scope owns it. A getter that waits for that release can deadlock. After a setter or a sibling fails, cleanup may still read the property if another getter exposes a value the setter could have retained. If the getter waits for that failed setup to finish, cleanup can hang before TUnit reports the original error. Return the stored value immediately and put asynchronous coordination in `IAsyncInitializer.InitializeAsync` after discovery.
7. **Return a stable dependency**. Give injected dependencies on static and nested fixtures a getter. Keep the same instance across reads so discovery, initialization and cleanup can refer to it. With source generation disabled, the reflection injector also accepts write-only setters for scalars such as numbers, strings and enums. Use a readable property in generated fixtures.
8. **Store disposable structs unchanged**. For a static fixture, TUnit can track both a value acquired during discovery and a different value returned by the getter. A replacement must own its resources independently. Changing even a tag while keeping the same disposable handle can cause two disposals. Keep the tag on the fixture or use a reference type for the resource. Each injected value must own a separate resource, even when two properties use the same factory. To share a handle, return the same reference-type owner from both calls.
9. **Give shared dependencies one owner**. If a static fixture needs a disposable child that a DI scope already owns, have the owning DI data source return that instance directly from `Create`. Returning the same child from a separate method data source can cause both TUnit and the scope to dispose it, even when setup fails. Keep getters free of side effects. Replacing a scoped service's child from another getter can hide the new owner from TUnit.
10. **Use fresh resources after cancellation**. A new session can start while a cancelled static fixture finishes initialization and cleanup. Dispose resources through the fixture's own fields or a captured reference. Reading the static property during cleanup can return the next session's fixture. A factory that caches a fixture or child past the start of its disposal can hand the next session a closing resource and cause a second disposal. An async data source can complete before TUnit resumes to claim its result. If the previous session is the child’s only owner, return a fresh child. Otherwise keep its owner alive until the replacement receives it. A reference alone cannot prevent disposal. Once both fixtures have claimed a live child, the old scope stays open until the replacement releases that child. Waiting for the old scope to close in the replacement's `InitializeAsync` creates a circular wait. Use a fresh child or coordinate through a signal independent of disposal. Cancelling the runner's wait does not stop a running initializer. Factories, property injection and nested discovery initializers must return on their own, even after cancellation. The session can close before cleanup finishes. If the host process exits, any unfinished cleanup stops and TUnit does not resume it on restart.
11. **Share the resource object**. When injected as nested dependencies, strings, `typeof(T)` values and primitive values do not keep another static fixture's scope alive. For example, if a data source deletes a temporary file during cleanup, share an object that owns the file and exposes its path.

### Advanced Scenarios

#### Conditional Initialization

```csharp
public class ConditionalService : IAsyncInitializer
{
    [ClassDataSource<DatabaseService>(Shared = SharedType.PerTestSession)]
    public required DatabaseService Database { get; init; }

    public async Task InitializeAsync()
    {
        if (await Database.RequiresMigration())
        {
            await Database.MigrateAsync();
        }
    }
}

public class DatabaseService
{
    public Task<bool> RequiresMigration() => Task.FromResult(false);
    public Task MigrateAsync() => Task.CompletedTask;
}
```

#### Circular Dependencies

TUnit will detect and report circular dependencies:

```csharp
public class ServiceA : IAsyncInitializer
{
    [ClassDataSource<ServiceB>]
    public required ServiceB B { get; init; } // This will fail!

    public Task InitializeAsync() => Task.CompletedTask;
}

public class ServiceB : IAsyncInitializer
{
    [ClassDataSource<ServiceA>]
    public required ServiceA A { get; init; } // Circular dependency!

    public Task InitializeAsync() => Task.CompletedTask;
}
```


