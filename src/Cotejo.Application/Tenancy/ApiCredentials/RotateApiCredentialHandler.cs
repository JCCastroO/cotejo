using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Rotates a credential's secret (ADR-0013): immediate, with no overlap window. A malformed client id is
/// <see cref="ErrorKind.NotFound"/> without any provider call; ownership is checked by the port. No database work, so no
/// transaction is open during the provider call. The audit events are a separate task.
/// </summary>
public sealed class RotateApiCredentialHandler(ITenantContext tenant, ITenantClientManager clients)
    : IRequestHandler<RotateApiCredentialCommand, Result<RotatedCredential>>
{
    public async ValueTask<Result<RotatedCredential>> Handle(
        RotateApiCredentialCommand request, CancellationToken cancellationToken)
    {
        if (!CredentialClientId.IsValid(request.ClientId))
        {
            return ApiCredentialErrors.NotFound;
        }

        return await clients.RotateAsync(tenant.TenantId, request.ClientId, cancellationToken).ConfigureAwait(false);
    }
}
