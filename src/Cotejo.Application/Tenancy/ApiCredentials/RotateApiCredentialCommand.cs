using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Rotates the secret of an API credential of the caller's tenant (ADR-0013). The tenant is never part of the command:
/// the handler reads it from <c>ITenantContext</c> (ADR-0012).
/// </summary>
/// <param name="ClientId">The client id of the credential.</param>
public sealed record RotateApiCredentialCommand(string ClientId) : IRequest<Result<RotatedCredential>>;
