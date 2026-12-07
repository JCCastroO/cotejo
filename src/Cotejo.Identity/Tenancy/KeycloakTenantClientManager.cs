using Cotejo.Application.Tenancy;

namespace Cotejo.Identity.Tenancy;

/// <summary>
/// Keycloak Admin REST API implementation of <see cref="ITenantClientManager"/> (ADR-0013 section 4), over a
/// typed <see cref="HttpClient"/> whose pipeline adds the provisioner token and the resilience rules. The
/// create, list, rotate and revoke operations arrive with the tasks that define them.
/// </summary>
internal sealed class KeycloakTenantClientManager(HttpClient httpClient) : ITenantClientManager
{
    /// <summary>The configured Admin API client, for the operations added later.</summary>
    internal HttpClient HttpClient { get; } = httpClient;
}
