using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Mediator;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>Lists tenants of every status, oldest first, one page at a time (ADR-0014 section 10). Platform only.</summary>
/// <param name="Page">The 1-based page; 1 when <see langword="null"/>.</param>
/// <param name="PageSize">1 to <see cref="TenantErrors.MaxPageSize"/>; <see cref="TenantErrors.DefaultPageSize"/> when <see langword="null"/>.</param>
public sealed record ListTenantsQuery(int? Page, int? PageSize) : IRequest<Result<TenantPage>>;

/// <summary>One tenant of the platform list. The legal name and the CNPJ are Personal data (ADR-0010): never logged.</summary>
/// <param name="Id">The tenant id. Financial data in logs.</param>
/// <param name="LegalName">The legal name. Personal.</param>
/// <param name="Cnpj">The normalized CNPJ. Personal.</param>
/// <param name="Status">The status.</param>
/// <param name="CreatedAt">When the tenant row was created.</param>
/// <param name="ActivatedAt">When the tenant first became Active, or <see langword="null"/>.</param>
public sealed record TenantListItem(
    [property: Financial] Guid Id,
    [property: Personal] string LegalName,
    [property: Personal] string Cnpj,
    TenantStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt)
{
    /// <summary>Projects a <see cref="Tenant"/>.</summary>
    public static TenantListItem From(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return new TenantListItem(tenant.Id, tenant.LegalName, tenant.Cnpj.Value, tenant.Status, tenant.CreatedAt, tenant.ActivatedAt);
    }

    /// <inheritdoc />
    public override string ToString() => nameof(TenantListItem);
}

/// <summary>A page of the tenant list.</summary>
/// <param name="Items">The tenants of the page.</param>
/// <param name="Page">The 1-based page.</param>
/// <param name="PageSize">The page size.</param>
/// <param name="TotalCount">How many tenants exist.</param>
public sealed record TenantPage(IReadOnlyList<TenantListItem> Items, int Page, int PageSize, int TotalCount);

/// <summary>Handles <see cref="ListTenantsQuery"/>.</summary>
public sealed class ListTenantsHandler(ITenantRepository tenants) : IRequestHandler<ListTenantsQuery, Result<TenantPage>>
{
    public async ValueTask<Result<TenantPage>> Handle(ListTenantsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var page = request.Page ?? 1;
        var size = request.PageSize ?? TenantErrors.DefaultPageSize;
        if (page < 1 || size < 1 || size > TenantErrors.MaxPageSize || (long)(page - 1) * size > int.MaxValue)
        {
            return Error.Validation(
                TenantErrors.PageInvalidCode,
                $"The page must be 1 or more and the page size 1 to {TenantErrors.MaxPageSize}.");
        }

        var total = await tenants.CountAsync(cancellationToken).ConfigureAwait(false);
        var rows = await tenants.ListAsync((page - 1) * size, size, cancellationToken).ConfigureAwait(false);
        return new TenantPage([.. rows.Select(TenantListItem.From)], page, size, total);
    }
}
