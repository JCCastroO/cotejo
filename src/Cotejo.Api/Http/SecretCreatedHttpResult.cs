using Microsoft.Net.Http.Headers;

namespace Cotejo.Api.Http;

/// <summary>
/// A response (201 Created by default, 200 OK for a rotation) whose body carries a secret shown once:
/// <c>Cache-Control: no-store</c> and <c>Pragma: no-cache</c>
/// keep it out of every cache (ADR-0013 section 8).
/// </summary>
internal sealed class SecretCreatedHttpResult<T>(T body, int statusCode = StatusCodes.Status201Created) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.Headers[HeaderNames.CacheControl] = "no-store";
        httpContext.Response.Headers[HeaderNames.Pragma] = "no-cache";
        return TypedResults.Json(body, statusCode: statusCode).ExecuteAsync(httpContext);
    }
}
