using Cotejo.Application.Audit;
using Cotejo.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.Audit;

/// <summary>
/// EF Core implementation of <see cref="IAuditEntryRepository"/>. Append-only: it exposes no update and no remove, and
/// the database trigger of the migration refuses them anyway. <see cref="AuditEntry"/> is not tenant-owned, so the
/// tenant query filter and the save guard do not apply (the trail is read across tenants by operators only).
/// </summary>
internal sealed class AuditEntryRepository(CotejoDbContext context) : IAuditEntryRepository
{
    public void Add(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        context.Set<AuditEntry>().Add(entry);
    }

    public async Task<IReadOnlyList<AuditOperationView>> ListOperationsAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        var entries = context.Set<AuditEntry>().AsNoTracking();

        var requests = entries.Where(entry => entry.Phase == AuditEntry.Requested);
        if (tenantId is { } id)
        {
            requests = requests.Where(entry => entry.TenantId == id);
        }

        var pairs = await (
                from request in requests
                join completion in entries.Where(entry => entry.Phase == AuditEntry.Completed)
                    on request.OperationId equals completion.OperationId into completions
                from completion in completions.DefaultIfEmpty()
                orderby request.OccurredAt descending, request.Id descending
                select new { Request = request, Completion = completion })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return pairs.Select(pair => AuditOperationView.From(pair.Request, pair.Completion)).ToList();
    }
}
