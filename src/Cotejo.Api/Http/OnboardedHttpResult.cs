using Microsoft.Net.Http.Headers;

namespace Cotejo.Api.Http;

/// <summary>
/// 201 Created of an onboarding: <c>Cache-Control: no-store</c> (the body holds the tenant id) and, for a replay of the
/// same <c>Idempotency-Key</c>, <c>Idempotent-Replayed: true</c> (ADR-0014 sections 5 and 7).
/// </summary>
internal sealed class OnboardedHttpResult<T>(T body, bool replayed) : IResult
{
    public const string ReplayedHeader = "Idempotent-Replayed";

    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.Headers[HeaderNames.CacheControl] = "no-store";
        if (replayed)
        {
            httpContext.Response.Headers[ReplayedHeader] = "true";
        }

        return TypedResults.Json(body, statusCode: StatusCodes.Status201Created).ExecuteAsync(httpContext);
    }
}
