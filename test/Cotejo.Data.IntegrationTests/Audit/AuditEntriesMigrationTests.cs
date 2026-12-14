using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Audit;

/// <summary>
/// Issue #134, ADR-0013 resolved questions: the <c>audit</c> schema and <c>audit.audit_entries</c> exist after migrating,
/// and no path deletes (or changes) an entry younger than one year.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class AuditEntriesMigrationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "audit_entries_migration");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    private const string InsertSql =
        "INSERT INTO audit.audit_entries (id, tenant_id, operation_id, category, phase, action, actor_principal_type, actor_subject, occurred_at, recorded_at) "
        + "VALUES ('{0}', '{0}', '{0}', 'api-credential', 'requested', 'create', 'user', 'sub', now(), now() - interval '{1}')";

    private Task InsertAsync(Guid id, string age) =>
        _database.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, InsertSql, id, age));

    private Task<List<Guid>> IdsAsync() => _database.QueryAsync("SELECT id FROM audit.audit_entries", r => r.GetGuid(0));

    [Fact]
    public async Task Migrate_creates_the_audit_schema_and_the_table_with_the_expected_columns()
    {
        (await _database.QueryAsync("SELECT schema_name FROM information_schema.schemata WHERE schema_name = 'audit'", r => r.GetString(0)))
            .Should().Equal("audit");

        var columns = await _database.QueryAsync(
            """
            SELECT column_name, data_type, is_nullable FROM information_schema.columns
            WHERE table_schema = 'audit' AND table_name = 'audit_entries'
            """,
            r => (Name: r.GetString(0), Type: r.GetString(1), Nullable: r.GetString(2) == "YES"));

        columns.Should().BeEquivalentTo(
        [
            (Name: "id", Type: "uuid", Nullable: false),
            (Name: "tenant_id", Type: "uuid", Nullable: false),
            (Name: "operation_id", Type: "uuid", Nullable: false),
            (Name: "category", Type: "character varying", Nullable: false),
            (Name: "phase", Type: "character varying", Nullable: false),
            (Name: "action", Type: "character varying", Nullable: false),
            (Name: "client_id", Type: "character varying", Nullable: true),
            (Name: "actor_principal_type", Type: "character varying", Nullable: false),
            (Name: "actor_subject", Type: "character varying", Nullable: false),
            (Name: "actor_client_id", Type: "character varying", Nullable: true),
            (Name: "outcome", Type: "character varying", Nullable: true),
            (Name: "error_code", Type: "character varying", Nullable: true),
            (Name: "occurred_at", Type: "timestamp with time zone", Nullable: false),
            (Name: "trace_id", Type: "character varying", Nullable: true),
            (Name: "recorded_at", Type: "timestamp with time zone", Nullable: false),
        ]);
        (await _database.QueryAsync(
                "SELECT col_description('audit.audit_entries'::regclass, ordinal_position) FROM information_schema.columns WHERE table_schema = 'audit' AND table_name = 'audit_entries' AND column_name = 'actor_subject'",
                r => r.GetString(0)))
            .Should().ContainSingle().Which.Should().Contain("Personal");
    }

    [Fact]
    public async Task An_entry_younger_than_one_year_cannot_be_deleted_by_sql()
    {
        var id = EntityId.New();
        await InsertAsync(id, "364 days");

        var act = () => _database.ExecuteAsync($"DELETE FROM audit.audit_entries WHERE id = '{id}'");

        (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23001");
        (await IdsAsync()).Should().Equal(id);
    }

    [Fact]
    public async Task An_entry_older_than_one_year_may_be_deleted_so_a_retention_job_can_exist_later()
    {
        var old = EntityId.New();
        var young = EntityId.New();
        await InsertAsync(old, "367 days");
        await InsertAsync(young, "1 day");

        await _database.ExecuteAsync("DELETE FROM audit.audit_entries WHERE recorded_at < now() - interval '1 year'");

        (await IdsAsync()).Should().Equal(young);
    }

    [Fact]
    public async Task An_entry_cannot_be_updated_whatever_its_age_and_the_table_cannot_be_truncated()
    {
        var young = EntityId.New();
        var old = EntityId.New();
        await InsertAsync(young, "1 day");
        await InsertAsync(old, "400 days");

        var updateYoung = () => _database.ExecuteAsync($"UPDATE audit.audit_entries SET outcome = 'succeeded' WHERE id = '{young}'");
        var updateOld = () => _database.ExecuteAsync($"UPDATE audit.audit_entries SET actor_subject = 'x' WHERE id = '{old}'");
        var truncate = () => _database.ExecuteAsync("TRUNCATE audit.audit_entries");

        (await updateYoung.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23001");
        (await updateOld.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23001");
        (await truncate.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23001");
        (await IdsAsync()).Should().BeEquivalentTo([young, old]);
    }

    [Fact]
    public async Task Removing_a_young_entry_through_the_DbContext_fails_and_keeps_the_row()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        // Recorded now, by the real clock: the relay tests use a clock frozen in the year 2000.
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var created = AuditEntry.Create(
            EntityId.New(), EntityId.New(), EntityId.New(), AuditEntry.ApiCredentialCategory, AuditEntry.Requested, "create", null,
            "user", "sub", null, null, null, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow).Value;
        context.Add(created);
        await context.SaveChangesAsync();
        var entry = await context.Set<AuditEntry>().SingleAsync();
        context.Remove(entry);

        var act = () => context.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
        (await IdsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Down_removes_the_table_the_function_and_the_triggers_cleanly()
    {
        await using var context = new CotejoDbContext(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_database.ConnectionString, CotejoDbContextOptions.ConfigureNpgsql).Options);
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(context);
        var previous = context.Database.GetMigrations().Reverse().Skip(1).First();

        await migrator.MigrateAsync(previous);

        (await _database.QueryAsync("SELECT to_regclass('audit.audit_entries')::text", r => r.IsDBNull(0)))
            .Should().Equal(true);
        (await _database.QueryAsync("SELECT count(*) FROM pg_proc WHERE proname = 'audit_entries_guard'", r => r.GetInt64(0)))
            .Should().Equal(0L);
    }
}
