using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Creates an API credential (ADR-0013 section 5): validates the label, reads the tenant from
/// <see cref="ITenantContext"/>, checks the tenant's limit at the identity provider, then creates the credential.
/// Once the request is accepted (label valid, limit not reached) it commits the requested audit event before the create
/// and the completed event after it (ADR-0013 section 7, <see cref="ApiCredentialAudit"/>). It opens no transaction of
/// its own, so none is open during the provider calls. A rejected request (invalid label, limit) calls no mutation and
/// writes no event.
/// </summary>
public sealed class CreateApiCredentialHandler(
    ITenantContext tenant,
    ITenantClientManager clients,
    ApiCredentialLimit limit,
    ApiCredentialAudit audit)
    : IRequestHandler<CreateApiCredentialCommand, Result<IssuedCredential>>
{
    public const string LimitReachedCode = "api_credentials.limit_reached";

    public async ValueTask<Result<IssuedCredential>> Handle(
        CreateApiCredentialCommand request, CancellationToken cancellationToken)
    {
        var label = ApiCredentialLabel.Validate(request.Label);
        if (label.IsFailure)
        {
            return label.Error;
        }

        var tenantId = tenant.TenantId;
        var existing = await clients.ListAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (existing.IsFailure)
        {
            return existing.Error;
        }

        if (existing.Value.Count >= limit.MaxPerTenant)
        {
            return Error.Conflict(LimitReachedCode, "The tenant reached its API credential limit.");
        }

        var clientId = CredentialClientId.Generate();
        var operation = await audit.RequestAsync(ApiCredentialAuditValues.Create, clientId, cancellationToken)
            .ConfigureAwait(false);
        if (operation.IsFailure)
        {
            return operation.Error;
        }

        var created = await clients.CreateAsync(tenantId, clientId, label.Value, cancellationToken).ConfigureAwait(false);
        await audit.CompleteAsync(operation.Value, created).ConfigureAwait(false);
        return created;
    }
}
