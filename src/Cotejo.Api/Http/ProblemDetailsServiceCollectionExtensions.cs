namespace Cotejo.Api.Http;

internal static class ProblemDetailsServiceCollectionExtensions
{
    /// <summary>
    /// RFC 9457 at the Api edge (ADR-0010 section 9): ProblemDetails for unhandled exceptions and for
    /// empty 4xx/5xx responses. No trace id reaches the client.
    /// </summary>
    public static IServiceCollection AddCotejoProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context =>
            {
                // The framework adds a traceId extension by default; trace ids stay in logs and spans (O1).
                context.ProblemDetails.Extensions.Remove("traceId");
                context.ProblemDetails.Instance ??= context.HttpContext.Request.Path;
            });

        services.AddExceptionHandler<UnhandledExceptionHandler>();
        return services;
    }
}
