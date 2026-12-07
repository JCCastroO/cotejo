using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>Lists the API credentials of the caller's tenant, never a secret. The tenant comes from <c>ITenantContext</c>.</summary>
public sealed record ListApiCredentialsQuery : IRequest<Result<IReadOnlyList<CredentialSummary>>>;
