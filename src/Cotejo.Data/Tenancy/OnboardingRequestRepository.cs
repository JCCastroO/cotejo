using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// EF Core implementation of <see cref="IOnboardingRequestRepository"/>. <see cref="OnboardingRequest"/> is not
/// tenant-owned, so the tenant query filter and the save guard do not apply.
/// </summary>
internal sealed class OnboardingRequestRepository(CotejoDbContext context) : IOnboardingRequestRepository
{
    public void Add(OnboardingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        context.Set<OnboardingRequest>().Add(request);
    }

    public Task<OnboardingRequest?> FindAsync(string callerClientId, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(callerClientId);
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);

        return context.Set<OnboardingRequest>().FirstOrDefaultAsync(
            request => request.CallerClientId == callerClientId && request.IdempotencyKey == idempotencyKey,
            cancellationToken);
    }

    public Task<OnboardingRequest?> FindByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken) =>
        context.Set<OnboardingRequest>()
            .Where(request => request.TenantId == tenantId)
            .OrderByDescending(request => request.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> TryTakeLeaseAsync(Guid id, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);

        var newLease = now + leaseDuration;
        var updated = await context.Set<OnboardingRequest>()
            .Where(request => request.Id == id
                && request.Status == OnboardingRequestStatus.Pending
                && request.LeaseUntil <= now)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(request => request.LeaseUntil, newLease),
                cancellationToken)
            .ConfigureAwait(false);

        return updated == 1;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
