using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotejo.Data.MultiTenancy;

/// <summary>
/// The one explicit way to read tenant-owned rows without the tenant filter (ADR-0012 section 6). It is the only
/// code in <c>src/</c> allowed to call <c>IgnoreQueryFilters</c> (an architecture test checks it), and it drops
/// only the <see cref="TenantQueryFilter.Name"/> filter, so other filters (soft delete, for instance) still apply.
/// Each call writes one Information log with the caller's <c>reason</c> and never the tenant id (ADR-0010 section 10).
/// Only for background and maintenance work: the save-time guard still rejects saving rows of another tenant.
/// </summary>
public static partial class TenantFilterBypass
{
    /// <summary>
    /// A query over every tenant's rows of <typeparamref name="TEntity"/>.
    /// </summary>
    /// <param name="context">The context to query.</param>
    /// <param name="reason">A fixed, non-empty code naming why the filter is bypassed. Never a tenant id.</param>
    public static IQueryable<TEntity> AllTenants<TEntity>(this CotejoDbContext context, string reason)
        where TEntity : class, ITenantOwned
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var logger = context.GetService<ILoggerFactory>()?.CreateLogger(typeof(TenantFilterBypass).FullName!)
            ?? NullLogger.Instance;
        LogBypassed(logger, reason);

        return context.Set<TEntity>().IgnoreQueryFilters([TenantQueryFilter.Name]);
    }

    [LoggerMessage(
        EventId = DataLogEvents.TenantFilterBypassed,
        Level = LogLevel.Information,
        Message = "Tenant query filter bypassed. Reason: {Reason}")]
    private static partial void LogBypassed(ILogger logger, string reason);
}
