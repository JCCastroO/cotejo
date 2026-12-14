using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy;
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
/// Issue #139: the Tenant repository on PostgreSQL. Tenant is the registry, so it is read and written with no tenant
/// bound to the context and with another tenant bound, and the CNPJ unique index backs the aggregate.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class TenantRepositoryTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private MigratedDatabase _database = null!;
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "tenant_repository");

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

    private static Tenant NewTenant(string name, string cnpj) =>
        Tenant.Create(EntityId.New(), name, Cnpj.Create(cnpj).Value, Now).Value;

    private AsyncServiceScope Scope(Guid? tenantId = null)
    {
        var scope = _provider.CreateAsyncScope();
        if (tenantId is { } id)
        {
            scope.ServiceProvider.GetRequiredService<SettableTenantContext>().Set(id);
        }

        return scope;
    }

    [Fact]
    public async Task A_saved_tenant_round_trips_with_no_tenant_bound()
    {
        var tenant = NewTenant("Acme Ltda", "12.ABC.345/01DE-35");
        tenant.Activate(Now.AddMinutes(1));

        await using (var write = Scope())
        {
            var repository = write.ServiceProvider.GetRequiredService<ITenantRepository>();
            repository.Add(tenant);
            await repository.SaveChangesAsync(CancellationToken.None);
        }

        await using var read = Scope();
        var loaded = await read.ServiceProvider.GetRequiredService<ITenantRepository>()
            .GetByIdAsync(tenant.Id, CancellationToken.None);

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(tenant.Id);
        loaded.LegalName.Should().Be("Acme Ltda");
        loaded.Cnpj.Value.Should().Be("12ABC34501DE35");
        loaded.Status.Should().Be(TenantStatus.Active);
        loaded.CreatedAt.Should().Be(Now);
        loaded.ActivatedAt.Should().Be(Now.AddMinutes(1));
    }

    [Fact]
    public async Task A_tenant_principal_reads_its_own_row_by_id_even_though_the_row_has_no_tenant_id_column()
    {
        var own = NewTenant("Own", "11222333000181");
        var other = NewTenant("Other", "11444777000161");
        await SaveAsync(own, other);

        await using var scope = Scope(own.Id);
        var repository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();

        (await repository.GetByIdAsync(own.Id, CancellationToken.None)).Should().NotBeNull();
        (await repository.GetByIdAsync(Guid.NewGuid(), CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Status_changes_are_saved()
    {
        var tenant = NewTenant("Acme", "11222333000181");
        await SaveAsync(tenant);

        await using (var scope = Scope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();
            var loaded = (await repository.GetByIdAsync(tenant.Id, CancellationToken.None))!;
            loaded.Activate(Now.AddHours(1)).IsSuccess.Should().BeTrue();
            loaded.Suspend().IsSuccess.Should().BeTrue();
            await repository.SaveChangesAsync(CancellationToken.None);
        }

        (await _database.QueryAsync("SELECT status FROM tenancy.tenants", r => r.GetString(0))).Should().Equal("Suspended");
    }

    [Fact]
    public async Task FindByCnpj_and_List_see_every_status()
    {
        var pending = NewTenant("A", "11222333000181");
        var suspended = NewTenant("B", "11444777000161");
        suspended.Activate(Now);
        suspended.Suspend();
        await SaveAsync(pending, suspended);

        await using var scope = Scope();
        var repository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();

        (await repository.FindByCnpjAsync(pending.Cnpj, CancellationToken.None))!.Id.Should().Be(pending.Id);
        (await repository.FindByCnpjAsync(suspended.Cnpj, CancellationToken.None))!.Id.Should().Be(suspended.Id);
        (await repository.FindByCnpjAsync(Cnpj.Create("12ABC34501DE35").Value, CancellationToken.None)).Should().BeNull();
        (await repository.ListAsync(0, 10, CancellationToken.None)).Select(t => t.Id)
            .Should().BeEquivalentTo([pending.Id, suspended.Id]);
        (await repository.ListAsync(1, 10, CancellationToken.None)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_second_tenant_with_the_same_cnpj_fails_on_the_unique_index()
    {
        await SaveAsync(NewTenant("First", "11222333000181"));

        var act = () => SaveAsync(NewTenant("Second", "11.222.333/0001-81"));

        var thrown = await act.Should().ThrowAsync<DbUpdateException>();
        var inner = thrown.Which.InnerException.Should().BeOfType<PostgresException>().Subject;
        inner.SqlState.Should().Be("23505");
        inner.ConstraintName.Should().Be("ux_tenants_cnpj");
    }

    private async Task SaveAsync(params Tenant[] tenants)
    {
        await using var scope = Scope();
        var repository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();
        foreach (var tenant in tenants)
        {
            repository.Add(tenant);
        }

        await repository.SaveChangesAsync(CancellationToken.None);
    }
}
