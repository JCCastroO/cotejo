using System.Diagnostics;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Mvc;

namespace Cotejo.Api.Http;

/// <summary>
/// Writes an <see cref="Error"/> as RFC 9457 ProblemDetails through <see cref="IProblemDetailsService"/>, so
/// the shared customization (no trace id) applies. Owns the single Error log of an Unexpected result
/// (ADR-0010 section 5).
/// </summary>
internal sealed partial class ErrorHttpResult(Error error) : IResult
{
    /// <summary>Generic <c>detail</c> of an Unexpected error; <c>Error.Message</c> goes to logs only.</summary>
    public const string UnexpectedDetail = "An unexpected error occurred.";

    /// <summary>Seconds of the <c>Retry-After</c> header of a 503 (ADR-0013 section 3).</summary>
    public const int RetryAfterSeconds = 30;

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var status = StatusFor(error.Kind);
        var isUnexpected = status == StatusCodes.Status500InternalServerError;

        if (isUnexpected)
        {
            var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(ErrorHttpResult).FullName!);
            LogUnexpectedResult(logger, error.Code, error.Message, Activity.Current?.TraceId.ToHexString());
        }

        // No field details exist on Error yet (ADR-0002), so Validation carries an empty errors map.
        ProblemDetails problemDetails = error.Kind == ErrorKind.Validation
            ? new HttpValidationProblemDetails()
            : new ProblemDetails();
        problemDetails.Status = status;
        problemDetails.Detail = isUnexpected ? UnexpectedDetail : error.Message;
        problemDetails.Extensions["code"] = error.Code;

        httpContext.Response.StatusCode = status;
        if (error.Kind == ErrorKind.Unavailable)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var written = await httpContext.RequestServices.GetRequiredService<IProblemDetailsService>()
            .TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problemDetails });

        if (!written)
        {
            await TypedResults.Problem(problemDetails).ExecuteAsync(httpContext);
        }
    }

    private static int StatusFor(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => StatusCodes.Status400BadRequest,
        ErrorKind.NotFound => StatusCodes.Status404NotFound,
        ErrorKind.Conflict => StatusCodes.Status409Conflict,
        ErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };

    [LoggerMessage(
        EventId = ApiLogEvents.UnexpectedResult,
        Level = LogLevel.Error,
        Message = "Unexpected result: code {ErrorCode}, message {ErrorMessage}, trace {TraceId}")]
    private static partial void LogUnexpectedResult(ILogger logger, string errorCode, string errorMessage, string? traceId);
}
