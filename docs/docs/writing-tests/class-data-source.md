# Injectable Class Data Source

The `ClassDataSource` attribute is used to instantiate and inject in new classes as parameters to your tests and/or test classes.

The attribute takes a generic type argument, which is the type of data you want to inject into your test.

The type created by `ClassDataSource<T>` must have a public parameterless constructor. Constructor injection is supported on the test class receiving the data source, but not on the data source type itself.

For nested dependencies, use property injection on the data source type:

```csharp
[ClassDataSource<ApplicationFixture>(Shared = SharedType.PerTestSession)]
public class ApplicationTests(ApplicationFixture fixture)
{
    [Test]
    public async Task Application_Is_Available()
    {
        await Assert.That(fixture.IsAvailable).IsTrue();
    }
}

public class ApplicationFixture : IAsyncInitializer
{
    [ClassDataSource<DatabaseFixture>(Shared = SharedType.PerTestSession)]
    public required DatabaseFixture Database { get; init; }

    public bool IsAvailable { get; private set; }

    public Task InitializeAsync()
    {
        // Database has already been initialized.
        IsAvailable = Database.IsAvailable;
        return Task.CompletedTask;
    }
}

public class DatabaseFixture : IAsyncInitializer
{
    public bool IsAvailable { get; private set; }

    public Task InitializeAsync()
    {
        IsAvailable = true;
        return Task.CompletedTask;
    }
}
```

See [Nested Property Injection](property-injection.md#nested-property-injection) for dependency chains and lifecycle details.

It also takes an optional `Shared` argument, controlling whether you want to share the instance among other tests. This is useful when it is expensive to create an object and you want to reuse the same instance across many tests.

Avoid mutating the state of shared objects within tests. Because tests run concurrently, the execution order is unpredictable, and shared mutable state leads to flaky tests.

The `SharedType` parameter controls how instances are shared across tests:

- **`SharedType.None`** (default) — new instance for each injection point
- **`SharedType.PerClass`** — one instance per test class
- **`SharedType.PerAssembly`** — one instance shared across all tests in the same assembly
- **`SharedType.PerTestSession`** — single instance for the entire test run, shared across assemblies (best for expensive resources like containers)
- **`SharedType.Keyed`** — share instances based on a key value (use the `Key` parameter)

### Configuring Instances by Key

With `SharedType.Keyed`, each distinct key gets its own instance, and tests that use the same key share it. Implement `IKeyedDataSource` to let one fixture type behave differently for each key. TUnit sets `Key` after the constructor runs and before `InitializeAsync` is called, so initialization can read it:

```csharp
public class DatabaseFixture : IKeyedDataSource, IAsyncInitializer
{
    public string Key { get; set; } = "";

    public bool SeedData { get; private set; }

    public Task InitializeAsync()
    {
        SeedData = Key == "seeded";
        return Task.CompletedTask;
    }
}

[ClassDataSource<DatabaseFixture>(Shared = SharedType.Keyed, Key = "seeded")]
public class ReportTests(DatabaseFixture database)
{
    [Test]
    public async Task Uses_Seeded_Database()
    {
        await Assert.That(database.SeedData).IsTrue();
    }
}
```

Every key creates a separate instance, so each variant pays its own setup cost.

## Initialization and TearDown
If you need to do some initialization or teardown for when this object is created/disposed, simply implement the `IAsyncInitializer` and/or `IAsyncDisposable` interfaces

# Example

```csharp
public class MyTestClass
{
    [Test]
    [ClassDataSource<WebApplicationFactory>(Shared = SharedType.PerTestSession)]
    public void MyTest(WebApplicationFactory webApplicationFactory)
    {
    }

    public record WebApplicationFactory : IAsyncInitializer, IAsyncDisposable
    {
        // Some properties/methods/whatever!

        public Task InitializeAsync() => Task.CompletedTask; // start server

        public ValueTask DisposeAsync() => ValueTask.CompletedTask; // stop server
    }
}
```

## When Instances Are Created

TUnit constructs `ClassDataSource<T>` instances while it builds tests, before any test runs. This happens for every `SharedType`. Attributes that affect scheduling, such as `[NotInParallel]`, do not change it. With `SharedType.None`, the constructor can also run more than once for each data row.

`IAsyncInitializer.InitializeAsync` runs later, during execution. It runs right before the first test that receives the instance, after the `[Before(Class)]` hooks, and within that test's `[NotInParallel]` constraint.

Keep constructors free of side effects on shared state, such as caches, static fields, or files. Put that work in `InitializeAsync` so it happens in execution order:

```csharp
public static class ProductCache
{
    private static readonly Dictionary<string, Product> Items = new();

    public static void Register(Product product) => Items[product.Name] = product;

    public static bool Contains(string name) => Items.ContainsKey(name);

    public static void Clear() => Items.Clear();
}

public class Product : IAsyncInitializer
{
    public string Name { get; } = "Widget";

    public Task InitializeAsync()
    {
        // Runs during execution, so a [NotInParallel] test that clears
        // the cache cannot run between this registration and the test.
        ProductCache.Register(this);
        return Task.CompletedTask;
    }
}

public class ProductTests
{
    [Test]
    [NotInParallel]
    public void Clears_Cache()
    {
        ProductCache.Clear();
    }

    [Test]
    [NotInParallel]
    [ClassDataSource<Product>]
    public async Task Product_Is_Cached(Product product)
    {
        await Assert.That(ProductCache.Contains(product.Name)).IsTrue();
    }
}
```

Use `IAsyncInitializer`, not `IAsyncDiscoveryInitializer`, for this work. `IAsyncDiscoveryInitializer` runs while tests are built. See the [test lifecycle](lifecycle.md) for the full order.

## Slow Shared Instances

A shared instance is initialized once, and the tests that use it wait for that. If its `InitializeAsync` is slow, these options reduce the wait and show where the time goes.

### Start Before the First Test

By default, initialization starts when the first test needs the instance. Set `Eager = true` to start it in the background as soon as TUnit knows which tests will run. It then overlaps with the rest of the run's setup and with tests that do not use the instance, and several slow instances start side by side:

<!-- doc-test-declaration -->
```csharp
public class SearchIndex : IAsyncInitializer
{
    public bool IsLoaded { get; private set; }

    public async Task InitializeAsync()
    {
        await Task.Yield(); // Something slow
        IsLoaded = true;
    }
}

[ClassDataSource<SearchIndex>(Shared = SharedType.PerTestSession, Eager = true)]
public class SearchTests(SearchIndex index)
{
    [Test]
    public async Task Index_Is_Loaded()
    {
        await Assert.That(index.IsLoaded).IsTrue();
    }
}
```

- Tests still wait until the instance is ready. If initialization fails, the tests that use the instance fail with that exception; other tests are not affected.
- The instance is not initialized when the test filter excludes, or `[Skip]` skips, every test that uses it.
- Instances that it receives through [nested properties](nested-data-sources.md) are initialized first, as usual.
- One eager data source is enough when several share the same instance.
- `Eager` has no effect with `SharedType.None`, or when the type argument is a struct, because every test gets a copy. The analyzer reports `TUnit0079`.
- `Eager` has no effect on an instance that is, or receives through nested properties, a Playwright `ContextFixture` or `PageFixture`. Their resources belong to a test attempt, so they are initialized when a test needs them.
- Only the tests found by discovery start eager instances. An instance that only [dynamic tests](../extending/dynamic-tests.md) use, added while the run is in progress, is initialized when the first of them needs it.

Eager initialization does not wait for `[Before(TestSession)]`, `[Before(Assembly)]` or `[Before(Class)]` hooks, ignores `[NotInParallel]`, and has no `TestContext.Current`. All eager instances start at once, whatever `--maximum-parallel-tests` is. Do not use it for an initializer that relies on any of these.

### Stop When the Run Is Cancelled

Implement `ICancellableAsyncInitializer` instead of `IAsyncInitializer` to receive a token that is cancelled when the run is aborted or stopped by `--fail-fast`:

<!-- doc-test-declaration -->
```csharp
public class RemoteCatalog : ICancellableAsyncInitializer
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
    }
}
```

The token is not tied to the test that needs the instance first, because other tests can share it. After cancellation, TUnit waits for `InitializeAsync` to return before it disposes the instance, so pass the token on to everything that can take long. TUnit never calls the `InitializeAsync()` overload without parameters on such a type.

The example compiles for .NET. A project that targets .NET Framework or .NET Standard, which have no default interface methods, must implement that overload too:

<!-- doc-test-declaration -->
```csharp
public class PortableRemoteCatalog : ICancellableAsyncInitializer
{
    public Task InitializeAsync() => InitializeAsync(CancellationToken.None);

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
    }
}
```

### See How Long It Took

A test's duration does not include the initialization of the shared instances it waits for. TUnit logs that time for each of them, for example `Fixture SearchIndex (PerTestSession) initialized in 1532 ms`. The same data is available from `TestSessionContext.FixtureInitializations`:

<!-- doc-test-declaration -->
```csharp
public static class FixtureReport
{
    [After(TestSession)]
    public static void Report(TestSessionContext context)
    {
        foreach (var fixture in context.FixtureInitializations.OrderByDescending(x => x.Duration))
        {
            Console.WriteLine($"{fixture.FixtureType.Name}: {fixture.Duration}");
        }
    }
}
```

Each duration covers the instance's own initializer, not those of the instances it depends on.

## When Shared Instances Are Disposed

TUnit counts the tests that hold a shared instance. When the last of them ends, TUnit disposes the instance. A test that asks for the same instance after that, such as a dynamic test added later in the run, gets a new instance.

A test can also fetch a shared instance itself with `SharedDataSources.GetOrCreate`. It gets the same instance that `ClassDataSource` injects with the same `SharedType` (and key or class). While the test runs, it holds the instance, so TUnit does not dispose it before the test ends. This covers the test class constructor, the test method, and `[Before(Test)]` and `[After(Test)]` hooks: an instance fetched in any of them is held by that test, and is disposed after the test ends if no other test holds it:

<!-- doc-test-declaration -->
```csharp
public class Database : IAsyncDisposable
{
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public class ReportTests
{
    [Test]
    public async Task Reads_From_Shared_Database()
    {
        var database = SharedDataSources.GetOrCreate<Database>(SharedType.PerTestSession);

        await Assert.That(database).IsNotNull();
    }
}
```

`GetOrCreate` does not call `IAsyncInitializer.InitializeAsync`. Only instances that TUnit injects are initialized.

Outside a running test, nothing holds a fetched instance. This includes `[Before(Class)]`, `[After(Class)]`, `[Before(Assembly)]`, `[After(Assembly)]`, `[Before(TestSession)]` and `[After(TestSession)]` hooks, and background code. TUnit disposes it when the last test that holds it ends, which can be while you still use it. If no test holds it, TUnit does not dispose it. To keep a shared instance for the whole session, inject it into a static property with `ClassDataSource` instead.

# Class Data Source Overloads

If you are using an overload that supports injecting multiple classes at once (e.g. `ClassDataSource<T1, T2, T3>`) then you should specify multiple SharedTypes in an array and keys where applicable.

**Important:** The `Keys` array is **positional** - each index corresponds to the type at that position in the generic parameters. Only types with `SharedType.Keyed` need keys; other positions can be empty strings or omitted.

E.g.

```csharp
public sealed record Value1;
public sealed record Value2;
public sealed record Value3;
public sealed record Value4;
public sealed record Value5;

public class MyType
{
    [Test]
    [ClassDataSource<Value1, Value2, Value3, Value4, Value5>
        (
        Shared = [SharedType.PerTestSession, SharedType.Keyed, SharedType.PerClass, SharedType.Keyed, SharedType.None],
        Keys = ["", "Value2Key", "", "Value4Key", ""]
        // Index 0: Value1 (PerTestSession) - empty string (no key needed)
        // Index 1: Value2 (Keyed) - "Value2Key"
        // Index 2: Value3 (PerClass) - empty string (no key needed)
        // Index 3: Value4 (Keyed) - "Value4Key"
        // Index 4: Value5 (None) - empty string (no key needed)
        )]
    public void Test(Value1 value1, Value2 value2, Value3 value3, Value4 value4, Value5 value5)
    {
        Console.WriteLine($"{value1}, {value2}, {value3}, {value4}, {value5}");
    }
}
```
