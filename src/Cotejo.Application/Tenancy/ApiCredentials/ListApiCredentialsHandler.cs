using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

public sealed class ListApiCredentialsHandler(ITenantContext tenant, ITenantClientManager clients)
    : IRequestHandler<ListApiCredentialsQuery, Result<IReadOnlyList<CredentialSummary>>>
{
    public async ValueTask<Result<IReadOnlyList<CredentialSummary>>> Handle(
        ListApiCredentialsQuery request, CancellationToken cancellationToken) =>
        await clients.ListAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false);
}
