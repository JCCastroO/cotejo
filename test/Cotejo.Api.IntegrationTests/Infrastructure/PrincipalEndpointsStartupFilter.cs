using Cotejo.Api.Authentication;
using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Probe endpoints for the principal tests (issue #140, ADR-0014): the platform ones are mapped into the real
/// <c>/api/v1/platform</c> route group (<see cref="PlatformEndpoints.MapPlatformGroup"/>), the tenant ones use the fallback policy
/// or a role policy exactly as an application endpoint would. Handlers depend on <see cref="ICurrentActor"/> and
/// <see cref="ITenantContext"/> only.
/// </summary>
public sealed class PrincipalEndpointsStartupFilter : IStartupFilter
{
    public const string PlatformActorPath = "/api/v1/platform/__test/actor";
    public const string PlatformTenantPath = "/api/v1/platform/__test/tenant";
    public const string TenantActorPath = "/__test/principal/actor";
    public const string TenantViewerPath = "/__test/principal/viewer";

    public static void AddServices(IServiceCollection services) =>
        services.AddSingleton<IStartupFilter, PrincipalEndpointsStartupFilter>();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);

        app.UseEndpoints(endpoints =>
        {
            var platform = endpoints.MapPlatformGroup();
            platform.MapGet("/__test/actor", (ICurrentActor actor) => Results.Json(Describe(actor)));
            platform.MapGet("/__test/tenant", (ITenantContext tenant) => Results.Text(tenant.TenantId.ToString("D")));

            endpoints.MapGet(TenantActorPath, (ICurrentActor actor, ITenantContext tenant) =>
                Results.Json(Describe(actor, tenant.TenantId)));
            endpoints.MapGet(TenantViewerPath, (ICurrentActor actor, ITenantContext tenant) =>
                Results.Json(Describe(actor, tenant.TenantId))).RequireAuthorization("viewer");
        });
    };

    private static object Describe(ICurrentActor actor, Guid? tenantId = null) =>
        new { kind = actor.Kind.ToString(), sub = actor.Subject, azp = actor.ClientId, tenant = tenantId };
}
