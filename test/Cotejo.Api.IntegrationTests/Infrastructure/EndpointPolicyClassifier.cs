using Cotejo.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Which principal kinds an endpoint accepts (ADR-0014 section 1). It evaluates the endpoint's metadata the way the
/// authorization middleware does: the policies of its <see cref="IAuthorizeData"/> and
/// <see cref="AuthorizationPolicy"/> entries combined, or the fallback policy when it has none. An endpoint that opts out
/// with <see cref="IAllowAnonymous"/> is <see cref="EndpointKind.Anonymous"/>.
/// </summary>
internal static class EndpointPolicyClassifier
{
    public static async Task<IReadOnlySet<EndpointKind>> ClassifyAsync(Endpoint endpoint, IAuthorizationPolicyProvider provider)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(provider);

        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return new HashSet<EndpointKind> { EndpointKind.Anonymous };
        }

        var policy = await AuthorizationPolicy.CombineAsync(
                provider,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>())
            ?? await provider.GetFallbackPolicyAsync();

        var kinds = new HashSet<EndpointKind>();
        if (policy is not null)
        {
            if (policy.Requirements.OfType<TenantPrincipalRequirement>().Any())
            {
                kinds.Add(EndpointKind.TenantPrincipal);
            }

            if (policy.Requirements.OfType<PlatformPrincipalRequirement>().Any())
            {
                kinds.Add(EndpointKind.PlatformAdmin);
            }
        }

        return kinds;
    }

    public static string Describe(Endpoint endpoint) =>
        (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.DisplayName ?? "(unnamed endpoint)";
}

internal enum EndpointKind
{
    TenantPrincipal,
    PlatformAdmin,
    Anonymous,
}
