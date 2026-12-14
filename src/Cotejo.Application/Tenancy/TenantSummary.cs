using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// A tenant as a handler may log or return it. <see cref="LegalName"/> and <see cref="Cnpj"/> are Personal data
/// (ADR-0010 section 10): they reach a log parameter only with <c>[Personal]</c>, and never an event, a span tag or
/// a ProblemDetails.
/// </summary>
/// <param name="Id">The tenant id. Financial data in logs.</param>
/// <param name="LegalName">The legal name. Personal.</param>
/// <param name="Cnpj">The normalized CNPJ. Personal.</param>
/// <param name="Status">The status.</param>
public sealed record TenantSummary(
    [property: Financial] Guid Id,
    [property: Personal] string LegalName,
    [property: Personal] string Cnpj,
    TenantStatus Status)
{
    /// <summary>Projects a <see cref="Tenant"/>.</summary>
    public static TenantSummary From(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return new TenantSummary(tenant.Id, tenant.LegalName, tenant.Cnpj.Value, tenant.Status);
    }
}
