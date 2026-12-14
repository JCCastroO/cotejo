using Cotejo.Domain.Results;

namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>
/// The one tenant-resolution seam of a request (ADR-0012 section 1, ADR-0014 section 10). The Api edge calls it once,
/// after the token claims are valid and before the tenant context is set, and sets the context from the returned id.
/// Platform tokens never reach it. The dispatcher of integration events does not call it.
/// </summary>
public interface ITenantResolver
{
    /// <summary>Error code of a tenant that is unknown, <c>Pending</c> or <c>Suspended</c>: the edge answers 403.</summary>
    public const string TenantInactiveCode = "auth.tenant_inactive";

    /// <summary>Error code of a tenant registry that could not be read: the edge fails closed with 503.</summary>
    public const string TenantRegistryUnavailableCode = "auth.tenant_registry_unavailable";

    /// <summary>
    /// Returns the id to bind to the request, or a failure: <see cref="TenantInactiveCode"/> (kind
    /// <see cref="ErrorKind.NotFound"/>) or <see cref="TenantRegistryUnavailableCode"/> (kind
    /// <see cref="ErrorKind.Unavailable"/>). The tenant id never appears in an error message.
    /// </summary>
    ValueTask<Result<Guid>> ResolveAsync(Guid claimedTenantId, ActorKind kind, CancellationToken cancellationToken);
}
