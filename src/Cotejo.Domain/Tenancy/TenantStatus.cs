namespace Cotejo.Domain.Tenancy;

/// <summary>Lifecycle of a <see cref="Tenant"/> (ADR-0014 section 4). <c>Pending</c> is never shown to tenants.</summary>
public enum TenantStatus
{
    /// <summary>Created by onboarding, not yet completed.</summary>
    Pending,

    /// <summary>Onboarded and allowed to use Cotejo.</summary>
    Active,

    /// <summary>Stopped by the platform; can be reactivated.</summary>
    Suspended,
}
