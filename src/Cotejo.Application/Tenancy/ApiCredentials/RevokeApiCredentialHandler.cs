using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Revokes a credential by deleting its client (ADR-0013). A malformed client id is <see cref="ErrorKind.NotFound"/>
/// without any provider call; ownership is checked by the port. No database work, so no transaction is open during the
/// provider call. The audit events are a separate task.
/// </summary>
public sealed class RevokeApiCredentialHandler(ITenantContext tenant, ITenantClientManager clients)
    : IRequestHandler<RevokeApiCredentialCommand, Result>
{
    public async ValueTask<Result> Handle(RevokeApiCredentialCommand request, CancellationToken cancellationToken)
    {
        if (!CredentialClientId.IsValid(request.ClientId))
        {
            return ApiCredentialErrors.NotFound;
        }

        return await clients.RevokeAsync(tenant.TenantId, request.ClientId, cancellationToken).ConfigureAwait(false);
    }
}
