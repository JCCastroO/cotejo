using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;

namespace Cotejo.Data.IntegrationTests.Tenancy;

/// <summary>
/// Issue #143, ADR-0014 section 5: the migration creates <c>tenancy.onboarding_requests</c> with the unique index on
/// (caller_client_id, idempotency_key), only the request hash as request data, and the retention note as table comment.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OnboardingRequestsMigrationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() =>
        _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "onboarding_requests_migration");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    private const string Insert =
        "INSERT INTO tenancy.onboarding_requests (id, caller_client_id, idempotency_key, request_hash, tenant_id, status, created_at) "
        + "VALUES ('{0}', '{1}', '{2}', '{3}', '00000000-0000-7000-8000-0000000000ff', 'Pending', now())";

    private static readonly string Hash = new('a', 64);

    [Fact]
    public async Task Migrate_creates_the_table_with_the_expected_columns_and_no_personal_data_column()
    {
        var columns = await _database.QueryAsync(
            """
            SELECT column_name, data_type, is_nullable, character_maximum_length
            FROM information_schema.columns
            WHERE table_schema = 'tenancy' AND table_name = 'onboarding_requests'
            """,
            reader => (
                Name: reader.GetString(0),
                Type: reader.GetString(1),
                Nullable: reader.GetString(2) == "YES",
                MaxLength: reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3)));

        columns.Should().BeEquivalentTo(
        [
            (Name: "id", Type: "uuid", Nullable: false, MaxLength: (int?)null),
            (Name: "caller_client_id", Type: "character varying", Nullable: false, MaxLength: 255),
            (Name: "idempotency_key", Type: "character varying", Nullable: false, MaxLength: 64),
            (Name: "request_hash", Type: "character varying", Nullable: false, MaxLength: 64),
            (Name: "tenant_id", Type: "uuid", Nullable: false, MaxLength: (int?)null),
            (Name: "status", Type: "character varying", Nullable: false, MaxLength: 16),
            (Name: "keycloak_user_id", Type: "character varying", Nullable: true, MaxLength: 64),
            (Name: "invite_sent_at", Type: "timestamp with time zone", Nullable: true, MaxLength: (int?)null),
            (Name: "lease_until", Type: "timestamp with time zone", Nullable: true, MaxLength: (int?)null),
            (Name: "created_at", Type: "timestamp with time zone", Nullable: false, MaxLength: (int?)null),
            (Name: "completed_at", Type: "timestamp with time zone", Nullable: true, MaxLength: (int?)null),
            (Name: "last_error_code", Type: "character varying", Nullable: true, MaxLength: 100),
        ]);
    }

    [Fact]
    public async Task The_unique_index_is_on_caller_client_id_and_idempotency_key()
    {
        var indexes = await _database.QueryAsync(
            """
            SELECT indexname, indexdef FROM pg_indexes
            WHERE schemaname = 'tenancy' AND tablename = 'onboarding_requests' AND indexname <> 'pk_onboarding_requests'
            """,
            reader => (Name: reader.GetString(0), Definition: reader.GetString(1)));

        var index = indexes.Should().ContainSingle().Subject;
        index.Name.Should().Be("ux_onboarding_requests_caller_key");
        index.Definition.Should().Contain("UNIQUE").And.Contain("(caller_client_id, idempotency_key)").And.NotContain("WHERE");
    }

    [Fact]
    public async Task The_same_key_is_allowed_for_another_caller_but_not_twice_for_the_same_caller()
    {
        await _database.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Insert, "00000000-0000-7000-8000-000000000001", "ops", "k1", Hash));
        await _database.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Insert, "00000000-0000-7000-8000-000000000002", "billing", "k1", Hash));
        await _database.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Insert, "00000000-0000-7000-8000-000000000003", "ops", "k2", Hash));

        var act = () => _database.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, Insert, "00000000-0000-7000-8000-000000000004", "ops", "k1", Hash));

        var thrown = await act.Should().ThrowAsync<Npgsql.PostgresException>();
        thrown.Which.SqlState.Should().Be("23505");
        thrown.Which.ConstraintName.Should().Be("ux_onboarding_requests_caller_key");
    }

    [Fact]
    public async Task The_table_comment_documents_the_one_year_retention()
    {
        var comments = await _database.QueryAsync(
            "SELECT obj_description('tenancy.onboarding_requests'::regclass, 'pg_class')",
            reader => reader.GetString(0));

        comments.Should().ContainSingle().Which.Should().Contain("at least 1 year").And.Contain("SHA-256");
    }
}
