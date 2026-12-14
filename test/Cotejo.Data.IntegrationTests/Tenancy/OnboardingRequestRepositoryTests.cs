using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.IntegrationTests.MultiTenancy;
using Cotejo.Data.MultiTenancy;
using Cotejo.Data.Tenancy;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Tenancy;

/// <summary>
/// Issue #143, ADR-0014 section 5: the onboarding request store on PostgreSQL, with no tenant bound: round trip,
/// the (caller, key) lookup and unique key, and the lease taken with a conditional UPDATE.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OnboardingRequestRepositoryTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    private static readonly Cnpj ValidCnpj = Cnpj.Create("11222333000181").Value;
    private static readonly OnboardingRequestHash Hash = OnboardingRequestHash.Compute("Acme", ValidCnpj, "a@b.test", "Ana", "Silva");

    private MigratedDatabase _database = null!;
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "onboarding_request_repository");

        var services = new ServiceCollection();
        services.AddScoped<SettableTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<SettableTenantContext>());
        services.AddDbContextPool<CotejoDbContext>(
            options => options.UseNpgsql(_database.ConnectionString, CotejoDbContextOptions.ConfigureNpgsql));
        services.AddTenantBoundDbContext<CotejoDbContext>();
        services.AddTenancyData();
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _database.DisposeAsync();
    }

    private static OnboardingRequest NewRequest(string caller = "ops", string key = "key-1") =>
        OnboardingRequest.Start(EntityId.New(), caller, key, Hash, EntityId.New(), Now, Lease).Value;

    private async Task SaveAsync(OnboardingRequest request)
    {
        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOnboardingRequestRepository>();
        repository.Add(request);
        await repository.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<bool> TakeAsync(Guid id, DateTimeOffset now)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOnboardingRequestRepository>()
            .TryTakeLeaseAsync(id, now, Lease, CancellationToken.None);
    }

    private async Task<DateTimeOffset?> LeaseOfAsync(Guid id)
    {
        await using var scope = _provider.CreateAsyncScope();
        var request = await scope.ServiceProvider.GetRequiredService<IOnboardingRequestRepository>()
            .FindAsync("ops", "key-1", CancellationToken.None);
        request!.Id.Should().Be(id);
        return request.LeaseUntil;
    }

    [Fact]
    public async Task A_saved_request_round_trips_by_caller_and_key()
    {
        var request = NewRequest();
        request.RecordKeycloakUser("kc-1");
        request.MarkInviteSent(Now.AddSeconds(5));
        await SaveAsync(request);

        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOnboardingRequestRepository>();
        var loaded = await repository.FindAsync("ops", "key-1", CancellationToken.None);

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(request.Id);
        loaded.TenantId.Should().Be(request.TenantId);
        loaded.RequestHash.Should().Be(Hash);
        loaded.Status.Should().Be(OnboardingRequestStatus.Pending);
        loaded.KeycloakUserId.Should().Be("kc-1");
        loaded.InviteSentAt.Should().Be(Now.AddSeconds(5));
        loaded.LeaseUntil.Should().Be(Now + Lease);
        loaded.CreatedAt.Should().Be(Now);
        (await repository.FindAsync("other", "key-1", CancellationToken.None)).Should().BeNull();
        (await repository.FindAsync("ops", "key-2", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Only_the_hash_is_stored_never_the_request_data()
    {
        await SaveAsync(NewRequest());

        var rows = await _database.QueryAsync(
            "SELECT row_to_json(r)::text FROM tenancy.onboarding_requests r", reader => reader.GetString(0));

        rows.Should().ContainSingle().Which.Should().Contain(Hash.Value)
            .And.NotContain(ValidCnpj.Value).And.NotContain("a@b.test").And.NotContain("Acme");
    }

    [Fact]
    public async Task A_second_request_with_the_same_caller_and_key_fails_on_the_unique_index()
    {
        await SaveAsync(NewRequest());

        var act = () => SaveAsync(NewRequest());

        var thrown = await act.Should().ThrowAsync<DbUpdateException>();
        var inner = thrown.Which.InnerException.Should().BeOfType<PostgresException>().Subject;
        inner.SqlState.Should().Be("23505");
        inner.ConstraintName.Should().Be("ux_onboarding_requests_caller_key");
    }

    [Fact]
    public async Task The_same_key_is_allowed_for_a_different_caller()
    {
        await SaveAsync(NewRequest("ops"));

        var act = () => SaveAsync(NewRequest("billing"));

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task A_live_lease_is_not_taken()
    {
        var request = NewRequest();
        await SaveAsync(request);

        (await TakeAsync(request.Id, Now.AddSeconds(30))).Should().BeFalse();
        (await LeaseOfAsync(request.Id)).Should().Be(Now + Lease);
    }

    [Fact]
    public async Task An_expired_lease_is_taken_and_extended_and_then_it_is_live_again()
    {
        var request = NewRequest();
        await SaveAsync(request);
        var later = Now + Lease + TimeSpan.FromSeconds(5);

        (await TakeAsync(request.Id, later)).Should().BeTrue();

        (await LeaseOfAsync(request.Id)).Should().Be(later + Lease);
        (await TakeAsync(request.Id, later.AddSeconds(1))).Should().BeFalse();
    }

    [Fact]
    public async Task A_lease_expiring_exactly_now_is_taken()
    {
        var request = NewRequest();
        await SaveAsync(request);

        (await TakeAsync(request.Id, Now + Lease)).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_finished_request_has_no_lease_to_take(bool completed)
    {
        var request = NewRequest();
        _ = completed
            ? request.Complete(Now.AddSeconds(1))
            : request.Reject("onboarding.cnpj_taken", Now.AddSeconds(1));
        await SaveAsync(request);

        (await TakeAsync(request.Id, Now.AddDays(1))).Should().BeFalse();
    }

    [Fact]
    public async Task An_unknown_request_has_no_lease_to_take()
    {
        (await TakeAsync(Guid.NewGuid(), Now.AddDays(1))).Should().BeFalse();
    }

    [Fact]
    public async Task Of_many_concurrent_attempts_on_an_expired_lease_exactly_one_wins()
    {
        var request = NewRequest();
        await SaveAsync(request);
        var later = Now + Lease + TimeSpan.FromSeconds(1);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => TakeAsync(request.Id, later))));

        results.Count(won => won).Should().Be(1);
    }
}
