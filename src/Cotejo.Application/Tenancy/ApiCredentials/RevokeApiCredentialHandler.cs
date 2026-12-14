using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Revokes a credential by deleting its client (ADR-0013). A malformed client id is <see cref="ErrorKind.NotFound"/>
/// without any provider call or audit event; ownership is checked by the port. The requested audit event is committed
/// before the provider call and the completed one after it (ADR-0013 section 7, <see cref="ApiCredentialAudit"/>), each
/// in its own transaction, so none is open during the call.
/// </summary>
public sealed class RevokeApiCredentialHandler(ITenantContext tenant, ITenantClientManager clients, ApiCredentialAudit audit)
    : IRequestHandler<RevokeApiCredentialCommand, Result>
{
    public async ValueTask<Result> Handle(RevokeApiCredentialCommand request, CancellationToken cancellationToken)
    {
        if (!CredentialClientId.IsValid(request.ClientId))
        {
            return ApiCredentialErrors.NotFound;
        }

        var operation = await audit.RequestAsync(ApiCredentialAuditValues.Revoke, request.ClientId, cancellationToken)
            .ConfigureAwait(false);
        if (operation.IsFailure)
        {
            return operation.Error;
        }

        var revoked = await clients.RevokeAsync(tenant.TenantId, request.ClientId, cancellationToken).ConfigureAwait(false);
        await audit.CompleteAsync(operation.Value, revoked).ConfigureAwait(false);
        return revoked;
    }
}
