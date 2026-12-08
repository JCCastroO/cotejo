using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.Messaging;
using Cotejo.Data.MultiTenancy;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.IntegrationTests.MultiTenancy;

/// <summary>
/// Issue #125, ADR-0012 sections 5 to 7: the tenant filter, the lease binding on a pooled context, the save guard
/// and the bypass, with a test-only context subclass, a test entity and two tenants on PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class TenantIsolationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid TenantB = Guid.CreateVersion7();

    private TenantTestHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await TenantTestHost.CreateAsync(postgres.ConnectionString);
        await SeedAsync(TenantA, "a-1", "a-2");
        await SeedAsync(TenantB, "b-1");
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_query_returns_only_the_bound_tenants_rows()
    {
        await using var scopeA = _host.CreateScope(TenantA);
        var names = await scopeA.ServiceProvider.GetRequiredService<TestTenantDbContext>()
            .Items.Select(i => i.Name).OrderBy(n => n).ToListAsync();

        names.Should().Equal("a-1", "a-2");

        await using var scopeB = _host.CreateScope(TenantB);
        var other = await scopeB.ServiceProvider.GetRequiredService<TestTenantDbContext>().Items.ToListAsync();
        other.Should().ContainSingle().Which.Name.Should().Be("b-1");
    }

    [Fact]
    public async Task Another_tenants_row_is_not_found_by_id_count_or_any()
    {
        var foreignId = (await _host.QueryAsync(
            $"SELECT id FROM tenant_tests.items WHERE tenant_id = '{TenantB}'", r => r.GetGuid(0))).Single();

        await using var scope = _host.CreateScope(TenantA);
        var items = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>().Items;

        (await items.FirstOrDefaultAsync(i => i.Id == foreignId)).Should().BeNull();
        (await items.FindAsync(foreignId)).Should().BeNull("Find reads through the identity map, not the database, and the row was never loaded");
        (await items.CountAsync()).Should().Be(2);
        (await items.AnyAsync(i => i.Id == foreignId)).Should().BeFalse();
    }

    [Fact]
    public async Task Two_consecutive_leases_of_one_pooled_instance_with_different_tenants_do_not_leak()
    {
        TestTenantDbContext first;
        await using (var scopeA = _host.CreateScope(TenantA))
        {
            first = scopeA.ServiceProvider.GetRequiredService<TestTenantDbContext>();
            (await first.Items.CountAsync()).Should().Be(2);
        }

        await using var scopeB = _host.CreateScope(TenantB);
        var second = scopeB.ServiceProvider.GetRequiredService<TestTenantDbContext>();

        second.Should().BeSameAs(first, "the pool holds one instance, so the second scope reuses it");
        (await second.Items.Select(i => i.Name).ToListAsync()).Should().Equal("b-1");
    }

    [Fact]
    public async Task A_pooled_context_leased_by_a_scope_with_no_tenant_fails_closed_on_queries_and_after_a_bound_lease()
    {
        await using (var scopeA = _host.CreateScope(TenantA))
        {
            await scopeA.ServiceProvider.GetRequiredService<TestTenantDbContext>().Items.CountAsync();
        }

        await using var scopeNone = _host.CreateScope(null);
        var context = scopeNone.ServiceProvider.GetRequiredService<TestTenantDbContext>();

        var act = () => context.Items.ToListAsync();
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*No tenant is bound*");
    }

    [Fact]
    public async Task Saving_an_added_entity_of_another_tenant_throws_and_writes_nothing()
    {
        await using (var scope = _host.CreateScope(TenantA))
        {
            var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();
            context.Items.Add(new TestTenantItem(Guid.CreateVersion7(), TenantB, "stolen"));

            var act = () => context.SaveChangesAsync();
            var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
            thrown.Which.Message.Should().NotContain(TenantA.ToString()).And.NotContain(TenantB.ToString());
        }

        (await _host.QueryAsync("SELECT count(*) FROM tenant_tests.items", r => r.GetInt64(0))).Single().Should().Be(3);
    }

    [Fact]
    public async Task Saving_an_added_entity_with_an_empty_tenant_throws()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();
        context.Items.Add(new TestTenantItem(Guid.CreateVersion7(), Guid.Empty, "nobody"));

        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Saving_an_entity_of_the_bound_tenant_works_synchronously_and_asynchronously()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();

        context.Items.Add(new TestTenantItem(Guid.CreateVersion7(), TenantA, "a-3"));
        await context.SaveChangesAsync();
        context.Items.Add(new TestTenantItem(Guid.CreateVersion7(), TenantA, "a-4"));
        context.SaveChanges();

        (await context.Items.CountAsync()).Should().Be(4);
    }

    [Fact]
    public async Task Changing_the_tenant_of_a_tracked_entity_throws()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();
        var item = await context.Items.FirstAsync();

        context.Entry(item).Property(i => i.TenantId).CurrentValue = TenantB;

        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Changing_the_tenant_to_the_bound_one_of_a_row_loaded_under_the_bypass_throws()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();
        var foreign = await context.AllTenants<TestTenantItem>("tenant-guard-test").SingleAsync(i => i.TenantId == TenantB);

        context.Entry(foreign).Property(i => i.TenantId).CurrentValue = TenantA;

        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*changed*");
    }

    [Fact]
    public async Task Modifying_or_deleting_a_row_loaded_under_the_bypass_for_another_tenant_throws()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();
        var foreign = await context.AllTenants<TestTenantItem>("tenant-guard-test").SingleAsync(i => i.TenantId == TenantB);

        foreign.Name = "renamed";
        var modify = () => context.SaveChangesAsync();
        await modify.Should().ThrowAsync<InvalidOperationException>();

        context.Items.Remove(foreign);
        var delete = () => context.SaveChangesAsync();
        await delete.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task The_bypass_reads_every_tenant_and_logs_the_reason_without_the_tenant_id()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();

        var all = await context.AllTenants<TestTenantItem>("tenant-test-reason").ToListAsync();

        all.Should().HaveCount(3);
        var entry = _host.Logs.Entries.Should().ContainSingle(e => e.Message.Contains("bypassed")).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Message.Should().Contain("tenant-test-reason")
            .And.NotContain(TenantA.ToString()).And.NotContain(TenantB.ToString());
        entry.Properties.Values.Select(v => v?.ToString()).Should().NotContain([TenantA.ToString(), TenantB.ToString()]);
    }

    [Fact]
    public async Task The_bypass_needs_a_reason()
    {
        await using var scope = _host.CreateScope(TenantA);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();

        var act = () => context.AllTenants<TestTenantItem>(" ");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task The_outbox_and_processed_integration_events_are_not_tenant_owned_nor_filtered()
    {
        await using var scope = _host.CreateScope(TenantA);
        var model = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>().Model;

        foreach (var type in new[] { typeof(OutboxMessage), typeof(ProcessedIntegrationEvent) })
        {
            typeof(ITenantOwned).IsAssignableFrom(type).Should().BeFalse();
            model.FindEntityType(type)!.GetDeclaredQueryFilters().Should().BeEmpty();
        }

        model.FindEntityType(typeof(TestTenantItem))!.GetDeclaredQueryFilters()
            .Should().ContainSingle().Which.Key.Should().Be(TenantQueryFilter.Name);
    }

    [Fact]
    public async Task The_outbox_can_be_read_in_a_scope_with_no_tenant()
    {
        await using var scope = _host.CreateScope(null);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();

        (await context.Set<OutboxMessage>().CountAsync()).Should().Be(0);
        (await context.Set<ProcessedIntegrationEvent>().CountAsync()).Should().Be(0);
    }

    private async Task SeedAsync(Guid tenant, params string[] names)
    {
        await using var scope = _host.CreateScope(tenant);
        var context = scope.ServiceProvider.GetRequiredService<TestTenantDbContext>();
        foreach (var name in names)
        {
            context.Items.Add(new TestTenantItem(Guid.CreateVersion7(), tenant, name));
        }

        await context.SaveChangesAsync();
    }
}
