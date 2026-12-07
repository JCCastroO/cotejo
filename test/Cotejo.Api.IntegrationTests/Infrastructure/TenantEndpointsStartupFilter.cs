using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Endpoints for the tenant resolution tests (issue #123). <see cref="TenantProbeHandler"/> stands in for a
/// mediator handler: a scoped service that depends on <see cref="ITenantContext"/> only, never on ASP.NET Core.
/// <see cref="HandlerCalls"/> counts its executions, to prove that no handler runs when the edge fails closed.
/// </summary>
public sealed class TenantEndpointsStartupFilter : IStartupFilter
{
    public const string HandlerPath = "/__test/tenant/handler";
    public const string AnonymousPath = "/__test/tenant/anonymous";
    public const string RoutePath = "/__test/tenant/route";
    public const string ViewerPath = "/__test/tenant/viewer";
    public const string IntegrationPath = "/__test/tenant/integration";

    /// <summary>Number of handler executions in this process; tests read the delta.</summary>
    public static int HandlerCalls => Volatile.Read(ref _handlerCalls);

    private static int _handlerCalls;

    public static void AddServices(IServiceCollection services)
    {
        services.AddScoped<TenantProbeHandler>();
        services.AddSingleton<IStartupFilter, TenantEndpointsStartupFilter>();
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(HandlerPath, (TenantProbeHandler handler) => Results.Text(handler.Handle()));
            endpoints.MapGet(RoutePath + "/{tenantId}", (TenantProbeHandler handler) => Results.Text(handler.Handle()));
            endpoints.MapGet(ViewerPath, (TenantProbeHandler handler) => Results.Text(handler.Handle()))
                .RequireAuthorization("viewer");
            endpoints.MapGet(IntegrationPath, (TenantProbeHandler handler) => Results.Text(handler.Handle()))
                .RequireAuthorization("integration");

            // Anonymous: no tenant is ever resolved, so reading it must throw (500), not return a default.
            endpoints.MapGet(AnonymousPath, (TenantProbeHandler handler) => Results.Text(handler.Handle()))
                .AllowAnonymous();
        });
    };

    public sealed class TenantProbeHandler(ITenantContext tenant)
    {
        public string Handle()
        {
            Interlocked.Increment(ref _handlerCalls);
            return tenant.TenantId.ToString("D");
        }
    }
}
