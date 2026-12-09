using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.Logging;
using Microsoft.Testing.Platform.OutputDevice;
using TUnit.Engine.Services;
using LogLevel = TUnit.Core.Logging.LogLevel;

namespace TUnit.Engine.Logging;

public class TUnitFrameworkLogger(IExtension extension, IOutputDevice outputDevice, ILogger logger, LogLevelProvider logLevelProvider)
    : IOutputDeviceDataProducer, Core.Logging.ILogger, ISessionMessageLogger
{
    private readonly LogLevel _minimumLogLevel = logLevelProvider.LogLevel;

    private readonly MTPLoggerAdapter _adapter = new(logger);

    public Task<bool> IsEnabledAsync()
    {
        return Task.FromResult(true);
    }

    public string Uid => extension.Uid;
    public string Version => extension.Version;
    public string DisplayName => extension.DisplayName;
    public string Description => extension.Description;

    public async ValueTask LogAsync<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var text = formatter(state, exception);

        await outputDevice.DisplayAsync(this, new FormattedTextOutputDeviceData(text)
        {
            ForegroundColor = new SystemConsoleColor
            {
                ConsoleColor = GetConsoleColor(logLevel)
            }
        }, CancellationToken.None);

        await _adapter.LogAsync(logLevel, state, exception, formatter);
    }

    public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var text = formatter(state, exception);

        outputDevice.DisplayAsync(this, new FormattedTextOutputDeviceData(text)
        {
            ForegroundColor = new SystemConsoleColor
            {
                ConsoleColor = GetConsoleColor(logLevel)
            }
        }, CancellationToken.None);

        _adapter.Log(logLevel, state, exception, formatter);
    }

    /// <inheritdoc />
    void ISessionMessageLogger.LogSessionMessage(string message)
    {
        if (!IsEnabled(LogLevel.Information))
        {
            return;
        }

        outputDevice.DisplayAsync(this, new SessionMessageOutputDeviceData(message), CancellationToken.None);

        _adapter.Log(LogLevel.Information, message, null, static (text, _) => text);
    }

    private static ConsoleColor GetConsoleColor(LogLevel logLevel)
    {
        if (logLevel == LogLevel.Warning)
        {
            return ConsoleColor.DarkYellow;
        }

        if (logLevel >= LogLevel.Error)
        {
            return ConsoleColor.DarkRed;
        }

        // Console.ForegroundColor is not supported on browser platforms
#if NET5_0_OR_GREATER
        if (!OperatingSystem.IsBrowser())
        {
            return Console.ForegroundColor;
        }
        return ConsoleColor.Gray; // Default color for browser platforms
#else
        return Console.ForegroundColor;
#endif
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return logLevel >= _minimumLogLevel;
    }

    public bool IsDebugEnabled => _minimumLogLevel <= LogLevel.Debug;

    public bool IsTraceEnabled => _minimumLogLevel <= LogLevel.Trace;

    public async Task LogErrorAsync(string message)
    {
        await LogAsync(LogLevel.Error, message, null, (s, _) => s);
    }

    public async Task LogErrorAsync(Exception exception)
    {
        await LogAsync(LogLevel.Error, exception.Message, exception, (s, e) => e?.ToString() ?? s);
    }
}
