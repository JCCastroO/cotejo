using Cotejo.Domain.Audit;

namespace Cotejo.Application.Audit;

/// <summary>
/// The Audit module's repository for <see cref="AuditEntry"/> (ADR-0006). The trail is append-only: the port has
/// no update and no remove, so no code path can delete an entry younger than one year (ADR-0013 resolved
/// questions). It is for the Audit consumers and, later, Cotejo operators; no tenant-facing endpoint may use it.
/// </summary>
public interface IAuditEntryRepository
{
    /// <summary>Adds an entry; it is written when the unit of work (the consumer's transaction) saves.</summary>
    void Add(AuditEntry entry);

    /// <summary>
    /// Every audited operation, newest request first, with the outcome of its completion or
    /// <see cref="AuditEntry.UnknownOutcome"/> when it has none. Reads across tenants; when
    /// <paramref name="tenantId"/> is given, only that tenant's operations.
    /// </summary>
    Task<IReadOnlyList<AuditOperationView>> ListOperationsAsync(Guid? tenantId, CancellationToken cancellationToken);
}
