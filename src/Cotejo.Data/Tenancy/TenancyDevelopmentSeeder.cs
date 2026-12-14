using Cotejo.Data.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// Development seed for <c>tenancy.tenants</c> (ADR-0014 section 9, task #139): tenants A and B as <c>Active</c>, with
/// the ids the realm file and <c>MessagingDevelopmentSeeder</c> use, so seeded users and clients keep working once the
/// active-tenant check exists. Their CNPJs are the well-known valid example values (clearly fake). Inserts use
/// <c>ON CONFLICT DO NOTHING</c>, so a re-run or a concurrent instance changes nothing, and a row someone edited stays.
/// </summary>
/// <remarks>The log line carries only the seeder name and the row count: never the CNPJ or the legal name.</remarks>
internal sealed partial class TenancyDevelopmentSeeder(ILogger<TenancyDevelopmentSeeder> logger) : IDevelopmentSeeder
{
    public const string SeederName = "tenancy";

    public static readonly Guid TenantAId = new("00000000-5eed-0000-0000-000000000001");
    public static readonly Guid TenantBId = new("00000000-5eed-0000-0000-000000000002");

    public const string TenantALegalName = "Dev Seed Tenant A Ltda";
    public const string TenantBLegalName = "Dev Seed Tenant B Ltda";

    /// <summary>The documentation example 11.222.333/0001-81.</summary>
    public const string TenantACnpj = "11222333000181";

    /// <summary>The documentation example 11.444.777/0001-61.</summary>
    public const string TenantBCnpj = "11444777000161";

    public static readonly DateTimeOffset CreatedAt = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public string Name => SeederName;

    public async Task SeedAsync(CotejoDbContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var inserted = 0;
        inserted += await InsertAsync(context, TenantAId, TenantALegalName, TenantACnpj, cancellationToken).ConfigureAwait(false);
        inserted += await InsertAsync(context, TenantBId, TenantBLegalName, TenantBCnpj, cancellationToken).ConfigureAwait(false);

        LogSeeded(logger, Name, inserted);
    }

    // ON CONFLICT without a target also skips a row whose CNPJ is already taken by another id.
    private static Task<int> InsertAsync(
        CotejoDbContext context,
        Guid id,
        string legalName,
        string cnpj,
        CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO tenancy.tenants (id, legal_name, cnpj, status, created_at, activated_at)
            VALUES ({id}, {legalName}, {cnpj}, 'Active', {CreatedAt}, {CreatedAt})
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);

    [LoggerMessage(
        EventId = DataLogEvents.DevelopmentSeeded,
        Level = LogLevel.Information,
        Message = "Development seeder {Seeder} inserted {RowsInserted} rows")]
    private static partial void LogSeeded(ILogger logger, string seeder, int rowsInserted);
}
