namespace Cotejo.Domain.Abstractions;

/// <summary>
/// Marker for aggregates and entities whose rows belong to exactly one tenant (ADR-0012 section 3).
/// Domain stays free of EF Core and of the current tenant: the entity receives its <see cref="TenantId"/>
/// in its constructor or factory and exposes no public setter for it. Infrastructure applies a query filter
/// and a save-time guard to every implementer. Not implemented by the outbox tables, by <c>Tenant</c> or by
/// any onboarding record.
/// </summary>
public interface ITenantOwned
{
    /// <summary>The tenant that owns the row. Never changes after the entity is created.</summary>
    Guid TenantId { get; }
}
