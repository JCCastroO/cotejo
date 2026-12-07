using Microsoft.Net.Http.Headers;

namespace Cotejo.Api.Http;

/// <summary>
/// 201 Created whose body carries a secret shown once: <c>Cache-Control: no-store</c> and <c>Pragma: no-cache</c>
/// keep it out of every cache (ADR-0013 section 8).
/// </summary>
internal sealed class SecretCreatedHttpResult<T>(T body) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.Headers[HeaderNames.CacheControl] = "no-store";
        httpContext.Response.Headers[HeaderNames.Pragma] = "no-cache";
        return TypedResults.Json(body, statusCode: StatusCodes.Status201Created).ExecuteAsync(httpContext);
    }
}
