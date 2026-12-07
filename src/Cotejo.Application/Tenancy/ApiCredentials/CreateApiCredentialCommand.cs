using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Creates an API credential for the caller's tenant (ADR-0013). The tenant is never part of the command: the handler
/// reads it from <c>ITenantContext</c> (ADR-0012).
/// </summary>
/// <param name="Label">The tenant's label for the credential. Personal data.</param>
public sealed record CreateApiCredentialCommand([property: Personal] string? Label) : IRequest<Result<IssuedCredential>>;
