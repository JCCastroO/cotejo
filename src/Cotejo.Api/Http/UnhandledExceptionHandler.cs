using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Cotejo.Api.Http;

/// <summary>
/// Global handler for every exception that leaves an HTTP request. It owns the Error log (ADR-0010
/// section 5) and answers with an RFC 9457 ProblemDetails that carries no exception detail and no trace
/// id (ADR-0010 section 9), in every environment.
/// </summary>
internal sealed partial class UnhandledExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    /// <summary><c>code</c> extension of the ProblemDetails of an unhandled exception.</summary>
    public const string UnexpectedCode = "unexpected";

    /// <summary>Route used in the log when no endpoint was matched.</summary>
    private const string UnmatchedRoute = "unmatched";

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // A client-aborted OperationCanceledException never gets here: ExceptionHandlerMiddleware logs it
        // at Debug ("The request was aborted by the client.") and does not call the handlers (no 500).
        // Any other exception, including an OperationCanceledException without abort, is unexpected.
        var route = GetRoute(httpContext);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        // The exception object goes to the log only. TraceId/SpanId come from Activity.Current.
        LogUnhandledException(
            exception, route, StatusCodes.Status500InternalServerError, UnexpectedCode);

        var problemDetails = new ProblemDetails { Status = StatusCodes.Status500InternalServerError };
        problemDetails.Extensions["code"] = UnexpectedCode;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails,
        });
    }

    // The middleware clears the endpoint before calling handlers; the original is on the feature.
    private static string GetRoute(HttpContext httpContext)
    {
        var endpoint = httpContext.Features.Get<IExceptionHandlerPathFeature>()?.Endpoint
            ?? httpContext.GetEndpoint();
        return (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? UnmatchedRoute;
    }

    [LoggerMessage(
        EventId = ApiLogEvents.UnhandledException,
        Level = LogLevel.Error,
        Message = "Unhandled exception on route {Route}: status {Status}, code {Code}")]
    private partial void LogUnhandledException(Exception exception, string route, int status, string code);
}
