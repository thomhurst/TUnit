# Logging

`TUnit.Mocks.Logging` provides `MockLogger` — a simple `ILogger` implementation that captures log entries for inspection and verification.

```
dotnet add package TUnit.Mocks.Logging
```

No Source Generation Needed

Unlike `TUnit.Mocks`, the logging helpers are plain classes — no source generation required. Create loggers with `Mock.Logger()` and pass them to your code.

## Getting Started[​](#getting-started "Direct link to Getting Started")

```
using TUnit.Mocks;

using Microsoft.Extensions.Logging;



[Test]

public async Task Service_Logs_On_Startup()

{

    // Arrange

    var logger = Mock.Logger();

    var service = new MyService(logger);



    // Act

    service.Start();



    // Assert

    logger.VerifyLog(Microsoft.Extensions.Logging.LogLevel.Information, "started", Times.Once);

}
```

## Creating a Logger[​](#creating-a-logger "Direct link to Creating a Logger")

```
// Untyped logger

var untypedLogger = Mock.Logger();

Microsoft.Extensions.Logging.ILogger untypedILogger = untypedLogger;



// With category name

var categoryLogger = Mock.Logger("MyApp.Services");



// Generic typed logger (implements ILogger<T>)

var typedLogger = Mock.Logger<MyService>();

Microsoft.Extensions.Logging.ILogger<MyService> typedILogger = typedLogger;
```

## Inspecting Entries[​](#inspecting-entries "Direct link to Inspecting Entries")

```
logger.LogInformation("User {UserId} logged in", 42);

logger.LogWarning("Disk space low");



// All entries

await Assert.That(logger.Entries).Count().IsEqualTo(2);

await Assert.That(logger.Entries[0].LogLevel).IsEqualTo(Microsoft.Extensions.Logging.LogLevel.Information);

await Assert.That(logger.Entries[0].Message).Contains("42");



// Most recent entry

var latest = logger.LatestEntry;

await Assert.That(latest!.Message).IsEqualTo("Disk space low");
```

Each `LogEntry` provides:

| Property       | Description                                                                 |
| -------------- | --------------------------------------------------------------------------- |
| `LogLevel`     | The log level (Trace, Debug, Information, etc.)                             |
| `EventId`      | The event ID                                                                |
| `Message`      | The formatted log message                                                   |
| `Exception`    | The associated exception (or null)                                          |
| `Timestamp`    | When the entry was recorded                                                 |
| `CategoryName` | The logger's category name                                                  |
| `Properties`   | Named values from the log state, including `{OriginalFormat}` when supplied |
| `Scope`        | Named values from scopes active when the entry was logged                   |

### Structured properties and scopes[​](#structured-properties-and-scopes "Direct link to Structured properties and scopes")

Use property filters to verify values independently of message wording.

```
var scopedLogger = Mock.Logger();

using (scopedLogger.BeginScope("Tenant {Tenant}", "uk"))

{

    scopedLogger.LogWarning("Mismatch {Field} expected {Expected}", "Bids[0].Amount", 42);

}



scopedLogger.VerifyLog()

    .WithProperty("Field", "Bids[0].Amount")

    .WithProperty("Expected", 42)

    .WithScopeProperty("Tenant", "uk")

    .WasCalled(Times.Once);
```

Scopes flow across `await`. When nested scopes share a key, the innermost scope supplies its value. Disposing that scope restores the enclosing value for subsequent entries. `logger.Scopes` lists raw scope states in opening order, including plain strings and scopes that have already ended.

## Verification[​](#verification "Direct link to Verification")

### Fluent API[​](#fluent-api "Direct link to Fluent API")

Build verification queries with filters:

```
// By level

logger.VerifyLog().AtLevel(Microsoft.Extensions.Logging.LogLevel.Error).WasCalled(Times.Once);



// By message content (contains)

logger.VerifyLog().ContainingMessage("failed").WasCalled(Times.Once);



// By exact message

logger.VerifyLog().WithMessage("Operation completed").WasCalled(Times.Once);



// By exception type

logger.VerifyLog().WithException<InvalidOperationException>().WasCalled(Times.Once);



// Combined filters

logger.VerifyLog()

    .AtLevel(Microsoft.Extensions.Logging.LogLevel.Error)

    .WithException<InvalidOperationException>()

    .ContainingMessage("database")

    .WasCalled(Times.Once);
```

### Shorthand Methods[​](#shorthand-methods "Direct link to Shorthand Methods")

```
// Verify message at level (at least once)

logger.VerifyLog(Microsoft.Extensions.Logging.LogLevel.Error, "connection failed");



// Verify message at level with count

logger.VerifyLog(Microsoft.Extensions.Logging.LogLevel.Warning, "retry", Times.Exactly(3));



// Verify nothing logged at a level

logger.VerifyNoLog(Microsoft.Extensions.Logging.LogLevel.Error);



// Verify nothing logged at all

logger.VerifyNoLogs();
```

### Never Called[​](#never-called "Direct link to Never Called")

```
logger.VerifyLog().AtLevel(Microsoft.Extensions.Logging.LogLevel.Error).WasNeverCalled();
```

## Filtering Entries[​](#filtering-entries "Direct link to Filtering Entries")

Retrieve entries matching specific criteria:

```
// By level

var errors = logger.GetLogs(Microsoft.Extensions.Logging.LogLevel.Error);



// By message content

var retryLogs = logger.GetLogs("retry");



// Using the fluent API

var matching = logger.VerifyLog()

    .AtLevel(Microsoft.Extensions.Logging.LogLevel.Warning)

    .ContainingMessage("timeout")

    .GetMatchingEntries();
```

## Reset[​](#reset "Direct link to Reset")

```
logger.Clear(); // clears entries and scope history; active scopes still apply
```

## Dependency Injection[​](#dependency-injection "Direct link to Dependency Injection")

Pass `Mock.Logger<T>()` anywhere `ILogger<T>` is expected:

```
[Test]

public async Task OrderService_Logs_Errors()

{

    var logger = Mock.Logger<OrderService>();

    var service = new OrderService(logger);



    service.ProcessOrder(invalidOrder);



    logger.VerifyLog()

        .AtLevel(Microsoft.Extensions.Logging.LogLevel.Error)

        .ContainingMessage("validation failed")

        .WasCalled(Times.Once);

}
```
