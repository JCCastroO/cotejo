using Cotejo.Application.Abstractions.Telemetry;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Abstractions.Behaviors;

/// <summary>Log messages of <see cref="LoggingTracingBehavior{TMessage, TResponse}"/> (ADR-0010).</summary>
internal static partial class RequestLog
{
    private static readonly Func<ILogger, string, string, IDisposable?> RequestScope =
        LoggerMessage.DefineScope<string, string>("RequestName={RequestName} Module={Module}");

    public static IDisposable? BeginRequestScope(ILogger logger, string requestName, string module) =>
        RequestScope(logger, requestName, module);

    [LoggerMessage(EventId = ApplicationLogEvents.RequestStarted, Level = LogLevel.Debug,
        Message = "Request {RequestName} in {Module} started")]
    public static partial void Started(ILogger logger, string requestName, string module);

    [LoggerMessage(EventId = ApplicationLogEvents.RequestSucceeded, Level = LogLevel.Information,
        Message = "Request {RequestName} in {Module} completed: {Outcome} in {ElapsedMilliseconds} ms")]
    public static partial void Succeeded(
        ILogger logger, string requestName, string module, string outcome, double elapsedMilliseconds);

    [LoggerMessage(EventId = ApplicationLogEvents.RequestFailed, Level = LogLevel.Information,
        Message = "Request {RequestName} in {Module} completed: {Outcome} in {ElapsedMilliseconds} ms ({ErrorCode}, {ErrorKind})")]
    public static partial void Failed(
        ILogger logger, string requestName, string module, string outcome, double elapsedMilliseconds,
        string errorCode, string errorKind);

    // The exception object is deliberately not a parameter: the boundary logs it once, at Error (ADR-0010 section 5).
    [LoggerMessage(EventId = ApplicationLogEvents.RequestThrew, Level = LogLevel.Information,
        Message = "Request {RequestName} in {Module} completed: {Outcome} in {ElapsedMilliseconds} ms")]
    public static partial void Threw(
        ILogger logger, string requestName, string module, string outcome, double elapsedMilliseconds);

    // A caller abort is not an error (ADR-0010 section 5): Debug, no exception object.
    [LoggerMessage(EventId = ApplicationLogEvents.RequestCancelled, Level = LogLevel.Debug,
        Message = "Request {RequestName} in {Module} completed: {Outcome} in {ElapsedMilliseconds} ms")]
    public static partial void Cancelled(
        ILogger logger, string requestName, string module, string outcome, double elapsedMilliseconds);
}
