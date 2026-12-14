using System.ComponentModel;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy.Platform;

namespace Cotejo.Api.Platform;

/// <summary>One tenant of <c>GET /api/v1/platform/tenants</c>. The legal name and the CNPJ are Personal data (ADR-0010): returned to the platform caller only, never logged.</summary>
public sealed record TenantListItemResponse(
    [property: Description("The tenant id; the tenant_id claim of its users.")]
    Guid Id,
    [property: Personal, Description("The company legal name.")]
    string LegalName,
    [property: Personal, Description("The normalized CNPJ: 14 uppercase characters, no mask.")]
    string Cnpj,
    [property: Description("The status: 'pending', 'active' or 'suspended'.")]
    string Status,
    [property: Description("When the tenant row was created.")]
    DateTimeOffset CreatedAt,
    [property: Description("When the tenant first became active; null while pending.")]
    DateTimeOffset? ActivatedAt)
{
    /// <summary>Projects the Application item; the status is lower-case.</summary>
    public static TenantListItemResponse From(TenantListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new TenantListItemResponse(
            item.Id, item.LegalName, item.Cnpj, item.Status.ToString().ToLowerInvariant(), item.CreatedAt, item.ActivatedAt);
    }
}

/// <summary>The body of <c>GET /api/v1/platform/tenants</c>.</summary>
public sealed record TenantPageResponse(
    [property: Description("The tenants of this page, oldest first.")]
    IReadOnlyList<TenantListItemResponse> Items,
    [property: Description("The 1-based page.")]
    int Page,
    [property: Description("The page size.")]
    int PageSize,
    [property: Description("How many tenants exist in total.")]
    int TotalCount);
