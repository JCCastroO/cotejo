namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>
/// The tenant of the current DI scope (ADR-0012 section 1). Filled once per scope by the Api edge, from the
/// validated <c>tenant_id</c> claim. Handlers depend on this and never on ASP.NET Core.
/// The tenant id is Financial data (ADR-0010 section 10): never put it in a log, log scope or span tag.
/// </summary>
public interface ITenantContext
{
    /// <summary>
    /// The scope's tenant. Throws <see cref="InvalidOperationException"/> when none was resolved: there is no
    /// default value, so a scope without a tenant fails closed.
    /// </summary>
    Guid TenantId { get; }

    /// <summary>Non-throwing probe: <see langword="false"/> when the scope has no tenant.</summary>
    bool TryGetTenantId(out Guid tenantId);
}
