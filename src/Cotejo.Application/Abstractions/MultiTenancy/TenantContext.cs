namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>
/// Scoped holder behind <see cref="ITenantContext"/> and <see cref="ITenantContextSetter"/> (ADR-0012 section 1).
/// Set once, no clear, no change. Exception messages and <see cref="ToString"/> never carry the tenant id.
/// </summary>
internal sealed class TenantContext : ITenantContext, ITenantContextSetter
{
    private Guid? _tenantId;

    public Guid TenantId =>
        _tenantId ?? throw new InvalidOperationException("No tenant was resolved for this scope.");

    public bool TryGetTenantId(out Guid tenantId)
    {
        tenantId = _tenantId.GetValueOrDefault();
        return _tenantId.HasValue;
    }

    public void Set(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("The tenant id cannot be empty.", nameof(tenantId));
        }

        if (_tenantId.HasValue)
        {
            throw new InvalidOperationException("The tenant of this scope was already set.");
        }

        _tenantId = tenantId;
    }

    public override string ToString() => nameof(TenantContext);
}
