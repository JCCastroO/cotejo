using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;

namespace Cotejo.Data.IntegrationTests.Tenancy;

/// <summary>
/// Issue #139, ADR-0014 section 4: the first Tenancy migration, applied through
/// <c>MigrateCotejoDatabaseAsync</c> (the <see cref="MigratedDatabase"/> fixture), creates <c>tenancy.tenants</c> with
/// primary key <c>id</c>, the unique index <c>ux_tenants_cnpj</c> over every status and no unique index on the name.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class TenantsMigrationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "tenants_migration");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Migrate_creates_tenants_with_the_expected_columns()
    {
        var columns = await _database.QueryAsync(
            """
            SELECT column_name, data_type, is_nullable, character_maximum_length
            FROM information_schema.columns
            WHERE table_schema = 'tenancy' AND table_name = 'tenants'
            """,
            reader => (
                Name: reader.GetString(0),
                Type: reader.GetString(1),
                Nullable: reader.GetString(2) == "YES",
                MaxLength: reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3)));

        columns.Should().BeEquivalentTo(
        [
            (Name: "id", Type: "uuid", Nullable: false, MaxLength: (int?)null),
            (Name: "legal_name", Type: "character varying", Nullable: false, MaxLength: 200),
            (Name: "cnpj", Type: "character varying", Nullable: false, MaxLength: 14),
            (Name: "status", Type: "character varying", Nullable: false, MaxLength: 16),
            (Name: "created_at", Type: "timestamp with time zone", Nullable: false, MaxLength: (int?)null),
            (Name: "activated_at", Type: "timestamp with time zone", Nullable: true, MaxLength: (int?)null),
        ]);
    }

    [Fact]
    public async Task Id_is_the_primary_key()
    {
        var keyColumns = await _database.QueryAsync(
            """
            SELECT tc.constraint_name, kcu.column_name
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON kcu.constraint_schema = tc.constraint_schema AND kcu.constraint_name = tc.constraint_name
            WHERE tc.table_schema = 'tenancy' AND tc.table_name = 'tenants' AND tc.constraint_type = 'PRIMARY KEY'
            """,
            reader => (Name: reader.GetString(0), Column: reader.GetString(1)));

        keyColumns.Should().Equal(("pk_tenants", "id"));
    }

    [Fact]
    public async Task The_only_unique_index_besides_the_key_is_ux_tenants_cnpj_and_it_is_not_partial()
    {
        var indexes = await _database.QueryAsync(
            """
            SELECT indexname, indexdef FROM pg_indexes
            WHERE schemaname = 'tenancy' AND tablename = 'tenants' AND indexname <> 'pk_tenants'
            """,
            reader => (Name: reader.GetString(0), Definition: reader.GetString(1)));

        var index = indexes.Should().ContainSingle().Subject;
        index.Name.Should().Be("ux_tenants_cnpj");
        index.Definition.Should().Contain("UNIQUE").And.Contain("(cnpj)").And.NotContain("WHERE");
    }

    [Fact]
    public async Task A_second_tenant_with_the_same_cnpj_is_rejected_in_any_status_but_the_same_name_is_allowed()
    {
        await _database.ExecuteAsync(
            "INSERT INTO tenancy.tenants (id, legal_name, cnpj, status, created_at) VALUES ('00000000-0000-7000-8000-000000000001', 'Same', '11222333000181', 'Pending', now())");
        await _database.ExecuteAsync(
            "INSERT INTO tenancy.tenants (id, legal_name, cnpj, status, created_at) VALUES ('00000000-0000-7000-8000-000000000002', 'Same', '11444777000161', 'Suspended', now())");

        var act = () => _database.ExecuteAsync(
            "INSERT INTO tenancy.tenants (id, legal_name, cnpj, status, created_at) VALUES ('00000000-0000-7000-8000-000000000003', 'Other', '11444777000161', 'Active', now())");

        var thrown = await act.Should().ThrowAsync<Npgsql.PostgresException>();
        thrown.Which.SqlState.Should().Be("23505");
        thrown.Which.ConstraintName.Should().Be("ux_tenants_cnpj");
    }
}
