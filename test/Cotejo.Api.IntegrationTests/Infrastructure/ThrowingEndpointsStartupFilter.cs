using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Adds endpoints that throw, test project only. They are mapped AFTER the Api pipeline
/// (<c>next(app)</c> first), so they run inside the real <c>UseExceptionHandler</c> middleware; a
/// middleware added before <c>next</c> would run outside it and prove nothing.
/// </summary>
public sealed class ThrowingEndpointsStartupFilter : IStartupFilter
{
    public const string ThrowPath = "/__test/throw";
    public const string CancelledByClientPath = "/__test/cancelled-by-client";
    public const string CancelledWithoutAbortPath = "/__test/cancelled-without-abort";

    /// <summary>Message of the planted exception; it must never reach the client.</summary>
    public const string SecretMessage = "planted-secret-message-7f3a";

    public Action<HttpContext>? OnThrowing { get; set; }

    public Action<HttpContext>? OnRequest { get; set; }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(ThrowPath, (HttpContext context) =>
            {
                OnRequest?.Invoke(context);
                throw new InvalidOperationException(SecretMessage);
            });

            endpoints.MapGet(CancelledByClientPath, (HttpContext context) =>
            {
                // The client goes away: RequestAborted is cancelled, then the work is cancelled.
                context.Features.GetRequiredFeature<IHttpRequestLifetimeFeature>().Abort();
                throw new OperationCanceledException(SecretMessage);
            });

            endpoints.MapGet(CancelledWithoutAbortPath, (HttpContext context) =>
                throw new OperationCanceledException(SecretMessage));
        });
    };
}
