using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Adds two protected endpoints for the authentication tests: one that needs only the fallback policy and one
/// that also needs the role <see cref="RequiredRole"/>. Mapped after the Api pipeline, like the other filters.
/// </summary>
public sealed class AuthEndpointsStartupFilter : IStartupFilter
{
    public const string ProtectedPath = "/__test/auth/protected";
    public const string RolePath = "/__test/auth/role";
    public const string RequiredRole = "tenant-admin";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(ProtectedPath, () => Results.Ok("protected"));
            endpoints.MapGet(RolePath, () => Results.Ok("role"))
                .RequireAuthorization(policy => policy.RequireRole(RequiredRole));
        });
    };
}
