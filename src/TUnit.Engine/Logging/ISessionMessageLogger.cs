using TUnit.Core.Logging;

namespace TUnit.Engine.Logging;

/// <summary>
/// A logger that can write a line which stays in the output of the whole test run.
/// </summary>
/// <remarks>
/// When <c>dotnet test</c> runs several test projects, it shows one result line for each and
/// drops what a test process writes as plain text. A session message is passed on, so a
/// line written this way is still there for the reader (#7915).
/// </remarks>
internal interface ISessionMessageLogger
{
    /// <summary>
    /// Writes <paramref name="message"/> at <see cref="LogLevel.Information"/> as a message
    /// that belongs to the test session.
    /// </summary>
    void LogSessionMessage(string message);
}

internal static class SessionMessageLoggerExtensions
{
    /// <summary>
    /// Writes a line that ends the run: as a session message where the logger has them, and
    /// as an ordinary <see cref="LogLevel.Information"/> line otherwise.
    /// </summary>
    public static void LogSessionMessage(this ILogger logger, string message)
    {
        if (logger is ISessionMessageLogger sessionMessageLogger)
        {
            sessionMessageLogger.LogSessionMessage(message);
        }
        else
        {
            logger.LogInformation(message);
        }
    }
}
