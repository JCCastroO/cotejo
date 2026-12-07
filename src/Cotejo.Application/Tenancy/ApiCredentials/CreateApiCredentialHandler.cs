using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Creates an API credential (ADR-0013 section 5): validates the label, reads the tenant from
/// <see cref="ITenantContext"/>, checks the tenant's limit at the identity provider, then creates the credential.
/// It does no database work, so no transaction is open during the provider calls. The audit events are a separate task.
/// </summary>
public sealed class CreateApiCredentialHandler(
    ITenantContext tenant,
    ITenantClientManager clients,
    ApiCredentialLimit limit)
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

        return await clients.CreateAsync(tenantId, CredentialClientId.Generate(), label.Value, cancellationToken)
            .ConfigureAwait(false);
    }
}
