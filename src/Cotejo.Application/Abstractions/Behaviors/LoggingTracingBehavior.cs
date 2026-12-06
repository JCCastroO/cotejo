using System.Diagnostics;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Results;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Abstractions.Behaviors;

/// <summary>
/// Outermost mediator behaviour (ADR-0001, ADR-0010 section 7): logs and traces every request so handlers need
/// no manual logging. Starts an <see cref="ActivityKind.Internal"/> activity named after the request type,
/// opens a log scope, and records the outcome. Span status follows ADR-0010 O3: Error only for an exception or
/// an <see cref="ErrorKind.Unexpected"/> result. An <see cref="OperationCanceledException"/> while the request token is
/// cancelled is a caller abort, not an error: outcome <c>cancelled</c>, span status Unset, logged at Debug, rethrown. It never logs at Error and rethrows exceptions, so the
/// boundary logs them exactly once. It also records the <c>cotejo.application.request.duration</c> histogram
/// (ADR-0010 section 8) with the same closed-set request name, module, outcome and error kind values. It never logs or tags the request, the response or <c>Error.Message</c>.
/// </summary>
/// <typeparam name="TMessage">The request type.</typeparam>
/// <typeparam name="TResponse">The response type, usually <see cref="Result"/> or <c>Result&lt;T&gt;</c>.</typeparam>
public sealed class LoggingTracingBehavior<TMessage, TResponse> : IPipelineBehavior<TMessage, TResponse>
    where TMessage : IMessage
{
    private const string Success = "success";
    private const string Failure = "failure";
    private const string ExceptionOutcome = "exception";
    private const string CancelledOutcome = "cancelled";

    private static readonly string RequestName = typeof(TMessage).Name;
    private static readonly string Module = ResolveModule(typeof(TMessage));

    private readonly ILogger<LoggingTracingBehavior<TMessage, TResponse>> _logger;
    private readonly ApplicationMetrics _metrics;

    public LoggingTracingBehavior(
        ILogger<LoggingTracingBehavior<TMessage, TResponse>> logger,
        ApplicationMetrics metrics)
    {
        _logger = logger;
        _metrics = metrics;
    }

    public async ValueTask<TResponse> Handle(
        TMessage message,
        MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken)
    {
        using var activity = ApplicationTelemetry.ActivitySource.StartActivity(RequestName, ActivityKind.Internal);
        activity?.SetTag("cotejo.request.name", RequestName);
        activity?.SetTag("cotejo.module", Module);

        using var scope = RequestLog.BeginRequestScope(_logger, RequestName, Module);
        RequestLog.Started(_logger, RequestName, Module);
        var start = Stopwatch.GetTimestamp();

        TResponse response;
        try
        {
            response = await next(message, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _metrics.RecordRequestDuration(elapsed / 1000d, RequestName, Module, CancelledOutcome, errorKind: null);
            activity?.SetTag("cotejo.request.outcome", CancelledOutcome);
            RequestLog.Cancelled(_logger, RequestName, Module, CancelledOutcome, elapsed);
            throw;
        }
        catch (Exception exception)
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _metrics.RecordRequestDuration(elapsed / 1000d, RequestName, Module, ExceptionOutcome, errorKind: null);
            activity?.SetTag("cotejo.request.outcome", ExceptionOutcome);
            activity?.SetTag("error.type", exception.GetType().FullName);
            activity?.AddException(exception);
            activity?.SetStatus(ActivityStatusCode.Error);
            RequestLog.Threw(_logger, RequestName, Module, ExceptionOutcome, elapsed);
            throw;
        }

        var elapsedMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (response is Result { IsFailure: true } result)
        {
            var error = result.Error;
            var kind = error.Kind.ToString();
            activity?.SetTag("cotejo.request.outcome", Failure);
            activity?.SetTag("cotejo.error.code", error.Code);
            activity?.SetTag("cotejo.error.kind", kind);
            activity?.SetTag("error.type", error.Code);
            if (error.Kind == ErrorKind.Unexpected)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }

            _metrics.RecordRequestDuration(elapsedMilliseconds / 1000d, RequestName, Module, Failure, kind);
            RequestLog.Failed(_logger, RequestName, Module, Failure, elapsedMilliseconds, error.Code, kind);
        }
        else
        {
            activity?.SetTag("cotejo.request.outcome", Success);
            _metrics.RecordRequestDuration(elapsedMilliseconds / 1000d, RequestName, Module, Success, errorKind: null);
            RequestLog.Succeeded(_logger, RequestName, Module, Success, elapsedMilliseconds);
        }

        return response;
    }

    /// <summary>The module is the segment after <c>Cotejo.Application.</c> in the namespace (ADR-0006), lower-case.</summary>
    private static string ResolveModule(Type type)
    {
        const string prefix = "Cotejo.Application.";
        var ns = type.Namespace ?? string.Empty;
        if (!ns.StartsWith(prefix, StringComparison.Ordinal))
        {
            return "shared";
        }

        var segment = ns[prefix.Length..].Split('.')[0];
        return segment.Equals("Abstractions", StringComparison.Ordinal) ? "shared" : segment.ToLowerInvariant();
    }
}
