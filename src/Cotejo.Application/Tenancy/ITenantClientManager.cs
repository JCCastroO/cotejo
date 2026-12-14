using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// Port to the identity provider that manages the confidential clients (API credentials) of tenants
/// (ADR-0013 section 2). Implemented by <c>Cotejo.Identity</c>. No identity-provider type may cross this port, and no failure escapes as an exception: every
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

    /// <summary>
    /// Regenerates the secret of a credential the tenant owns; the old secret stops working at once (no overlap
    /// window) and the new one is returned only now. Ownership is checked first: anything not owned (another
    /// tenant's client, a platform client, an unknown id) is <see cref="ErrorKind.NotFound"/>. Other failures:
    /// <see cref="ErrorKind.Unavailable"/> or <see cref="ErrorKind.Unexpected"/>.
    /// </summary>
    Task<Result<RotatedCredential>> RotateAsync(Guid tenantId, string clientId, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes a credential the tenant owns by deleting its client. Ownership is checked first, with the same
    /// <see cref="ErrorKind.NotFound"/> rule as <see cref="RotateAsync"/>.
    /// </summary>
    Task<Result> RevokeAsync(Guid tenantId, string clientId, CancellationToken cancellationToken);
}
