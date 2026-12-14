using Cotejo.Application.Audit;
using Cotejo.Data;
using Cotejo.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenAuditAccess.TenantFacing
{
    /// <summary>Stands in for a tenant-facing handler that reads the audit trail. The violation-proof test expects the rule to fail on it.</summary>
    internal sealed class TenantFacingHandlerReadingTheTrail(IAuditEntryRepository repository)
    {
        public Task<IReadOnlyList<AuditOperationView>> Run(Guid tenantId, CancellationToken cancellationToken) =>
            repository.ListOperationsAsync(tenantId, cancellationToken);
    }

    /// <summary>Depends on the entity only.</summary>
    internal sealed class TenantFacingContractExposingAnEntry
    {
        public AuditEntry? Entry { get; set; }
    }

}

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenAuditAccess.Deleting
{
    /// <summary>Stands in for code that deletes audit entries. The violation-proof test expects the rule to fail on it.</summary>
    internal sealed class DeletesAnEntryThroughTheContext(CotejoDbContext context)
    {
        public void Run(AuditEntry entry) => context.Remove(entry);
    }

    internal sealed class DeletesAnEntryThroughTheSet(CotejoDbContext context)
    {
        public void Run(AuditEntry entry) => context.Set<AuditEntry>().Remove(entry);
    }

    internal sealed class DeletesEntriesInBulk(CotejoDbContext context)
    {
        public Task<int> Run(CancellationToken cancellationToken) => context.Set<AuditEntry>().ExecuteDeleteAsync(cancellationToken);
    }

    internal sealed class OnlyAddsAnEntry(CotejoDbContext context)
    {
        public void Run(AuditEntry entry) => context.Set<AuditEntry>().Add(entry);
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenAuditAccess.Clean
{
    /// <summary>Depends on nothing audit related: allowed.</summary>
    internal sealed class TenantFacingHandlerWithoutAudit
    {
        public string Run() => "ok";
    }
}
