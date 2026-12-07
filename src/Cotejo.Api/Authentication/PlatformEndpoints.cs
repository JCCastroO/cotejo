namespace Cotejo.Api.Authentication;

/// <summary>
/// The one route group of platform endpoints (ADR-0014 section 1): <c>/api/v1/platform</c> with the
/// <see cref="CotejoPolicies.PlatformAdmin"/> policy. Platform endpoints are added to the returned group and nowhere else, so
/// a tenant token on them, and a platform token on any other route, is <c>auth.forbidden</c>. Handlers of these
/// endpoints depend on <c>ICurrentActor</c>, never on <c>ITenantContext</c>.
/// </summary>
internal static class PlatformEndpoints
{
    public const string Path = "/api/v1/platform";

    public static RouteGroupBuilder MapPlatformGroup(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.MapGroup(Path)
            .RequireAuthorization(CotejoPolicies.PlatformAdmin)
            .WithTags("Platform");
    }
}
