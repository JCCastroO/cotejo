namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>
/// Write side of <see cref="ITenantContext"/>, for the Api edge and for tests only (ADR-0012 section 1).
/// </summary>
public interface ITenantContextSetter
{
    /// <summary>
    /// Sets the tenant of the scope, once. Throws <see cref="ArgumentException"/> for <see cref="Guid.Empty"/> and
    /// <see cref="InvalidOperationException"/> when a tenant was already set (with any value).
    /// </summary>
    void Set(Guid tenantId);
}
