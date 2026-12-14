using Cotejo.Domain.Tenancy;

namespace Cotejo.Application.Tenancy.Onboarding;

/// <summary>
/// Store of the <see cref="OnboardingRequest"/> idempotency records (ADR-0014 section 5). Platform-level, like the
/// tenant registry: no tenant context is needed and the tenant query filter does not apply.
/// </summary>
public interface IOnboardingRequestRepository
{
    /// <summary>Stages a new request; <see cref="SaveChangesAsync"/> writes it, with any rows staged in the same scope.</summary>
    void Add(OnboardingRequest request);

    /// <summary>Finds the request of a caller and key, or <see langword="null"/>.</summary>
    Task<OnboardingRequest?> FindAsync(string callerClientId, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>
    /// Finds the newest request that created the tenant with this id, or <see langword="null"/>. Used by the platform
    /// lifecycle operations (abandon, resend invite).
    /// </summary>
    Task<OnboardingRequest?> FindByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the lease of a Pending request whose lease has expired, with one conditional <c>UPDATE</c>
    /// (<c>status = 'Pending' AND lease_until &lt;= now</c>), so two concurrent resumes never both win. Returns
    /// <see langword="true"/> when this call took it; the lease then runs until <paramref name="now"/> plus
    /// <paramref name="leaseDuration"/>. Writes immediately: it does not go through <see cref="SaveChangesAsync"/>.
    /// </summary>
    Task<bool> TryTakeLeaseAsync(Guid id, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);

    /// <summary>Writes the staged changes in one transaction.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
