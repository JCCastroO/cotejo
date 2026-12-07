using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// Port to the identity provider that manages the confidential clients (API credentials) of tenants
/// (ADR-0013 section 2). Implemented by <c>Cotejo.Identity</c>. Rotate and revoke are added by their own
/// tasks; no identity-provider type may cross this port, and no failure escapes as an exception: every
/// outcome is a <see cref="Result{T}"/>.
/// </summary>
public interface ITenantClientManager
{
    /// <summary>
    /// Creates the credential <paramref name="clientId"/> (from <see cref="CredentialClientId.Generate"/>) for the
    /// tenant and returns its secret, which is available only now. Failures: <see cref="ErrorKind.Conflict"/> when
    /// the client id already exists, <see cref="ErrorKind.Unavailable"/> when the identity provider cannot be
    /// reached or the outcome stays unknown, <see cref="ErrorKind.Unexpected"/> otherwise.
    /// </summary>
    Task<Result<IssuedCredential>> CreateAsync(
        Guid tenantId,
        string clientId,
        string label,
        CancellationToken cancellationToken);

    /// <summary>
    /// Lists the credentials that belong to the tenant (ADR-0011 A7), never a secret. Failures:
    /// <see cref="ErrorKind.Unavailable"/> or <see cref="ErrorKind.Unexpected"/>.
    /// </summary>
    Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}
