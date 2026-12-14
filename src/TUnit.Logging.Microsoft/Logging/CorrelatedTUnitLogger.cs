using Microsoft.Extensions.Logging;
using TUnit.Core;

namespace TUnit.Logging.Microsoft;

/// <summary>
/// A logger that resolves the current test context per log call, supporting shared service scenarios.
/// Writes via <see cref="Console"/> synchronously on the calling thread so TUnit's console interceptor
/// can route the output to the correct test via <see cref="TestContext.Current"/>.
/// </summary>
/// <remarks>
/// This logger is necessary because ASP.NET Core's built-in <c>ConsoleLogger</c> (and similar background
/// queue loggers) write from a thread that does not inherit the <c>AsyncLocal</c> set by
/// <see cref="TestContext.MakeCurrent"/>. By writing synchronously on the calling thread, the output
/// is attributed to the correct test — either via <c>AsyncLocal</c> or via
/// <see cref="System.Diagnostics.Activity"/> baggage fallback.
/// </remarks>
public sealed class CorrelatedTUnitLogger : ILogger
{
    private readonly string _categoryName;
    private readonly LogLevel _minLogLevel;

    internal CorrelatedTUnitLogger(string categoryName, LogLevel minLogLevel)
    {
        _categoryName = categoryName;
        _minLogLevel = minLogLevel;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        return TUnitLoggerScope.Push(state);
    }

    public bool IsEnabled(LogLevel logLevel) => logLevel >= _minLogLevel;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var testContext = TestContext.CurrentOrDefault;

        if (testContext is null)
        {
            return;
        }

        // Skip if a per-test logger is active for this test context
        // (avoids duplicate output when isolated factories inherit correlated logging)
        if (TUnitLoggingRegistry.PerTestLoggingActive.ContainsKey(testContext.Id))
        {
            return;
        }

        var message = formatter(state, exception);

        if (exception is not null)
        {
            message = $"{message}{Environment.NewLine}{exception}";
        }

        var formattedMessage = $"[{logLevel}] {_categoryName}: {message}";

        if (logLevel >= LogLevel.Error)
        {
            Console.Error.WriteLine(formattedMessage);
        }
        else
        {
            Console.WriteLine(formattedMessage);
        }
    }
}
