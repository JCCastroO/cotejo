using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Data.MultiTenancy;
using Cotejo.Domain.Abstractions;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.MultiTenancy;

/// <summary>A test-only tenant-owned entity, stored in <c>tenant_tests.items</c> (created with raw SQL).</summary>
public sealed class TestTenantItem(Guid id, Guid tenantId, string name) : ITenantOwned
{
    public const string CreateTableSql =
        "CREATE SCHEMA tenant_tests; CREATE TABLE tenant_tests.items (id uuid PRIMARY KEY, tenant_id uuid NOT NULL, name text NOT NULL);";

    public Guid Id { get; private set; } = id;

    public Guid TenantId { get; private set; } = tenantId;

    public string Name { get; set; } = name;
}

/// <summary>
/// Test-only subclass of the production context that adds <see cref="TestTenantItem"/>; the base class then applies
/// the tenant filter to it.
/// </summary>
public sealed class TestTenantDbContext(DbContextOptions<TestTenantDbContext> options) : CotejoDbContext(options)
{
    public DbSet<TestTenantItem> Items => Set<TestTenantItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TestTenantItem>(item =>
        {
            item.ToTable("items", "tenant_tests");
            item.HasKey(i => i.Id);
            item.Property(i => i.Id).HasColumnName("id").ValueGeneratedNever();
            item.Property(i => i.TenantId).HasColumnName("tenant_id");
            item.Property(i => i.Name).HasColumnName("name");
        });

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>A scoped, settable <see cref="ITenantContext"/> for tests.</summary>
public sealed class SettableTenantContext : ITenantContext
{
    private Guid? _tenantId;

    public Guid TenantId => _tenantId ?? throw new InvalidOperationException("No tenant was resolved for this scope.");

    public void Set(Guid tenantId) => _tenantId = tenantId;

    public bool TryGetTenantId(out Guid tenantId)
    {
        tenantId = _tenantId.GetValueOrDefault();
        return _tenantId.HasValue;
    }
}

/// <summary>
/// A migrated database with the test table, and a service provider with a pooled <see cref="TestTenantDbContext"/>
/// bound to the scope's tenant, the way <c>AddData()</c> binds <see cref="CotejoDbContext"/>.
/// </summary>
public sealed class TenantTestHost : IAsyncDisposable
{
    private readonly MigratedDatabase _database;
    private readonly ServiceProvider _provider;

    private TenantTestHost(MigratedDatabase database, ServiceProvider provider, ListLoggerProvider logs)
    {
        _database = database;
        _provider = provider;
        Logs = logs;
    }

    public ListLoggerProvider Logs { get; }

    public static async Task<TenantTestHost> CreateAsync(string adminConnectionString)
    {
        var database = await MigratedDatabase.CreateAsync(adminConnectionString, "tenant_filter");
        await database.ExecuteAsync(TestTenantItem.CreateTableSql);

        var logs = new ListLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddScoped<SettableTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<SettableTenantContext>());
        services.AddDbContextPool<TestTenantDbContext>(
            options => options.UseNpgsql(database.ConnectionString, CotejoDbContextOptions.ConfigureNpgsql),
            poolSize: 1);
        services.AddTenantBoundDbContext<TestTenantDbContext>();
        return new TenantTestHost(database, services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }), logs);
    }

    /// <summary>A DI scope with the given tenant (or none), like a request or handler scope.</summary>
    public AsyncServiceScope CreateScope(Guid? tenantId)
    {
        var scope = _provider.CreateAsyncScope();
        if (tenantId is { } id)
        {
            scope.ServiceProvider.GetRequiredService<SettableTenantContext>().Set(id);
        }

        return scope;
    }

    public Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> read) => _database.QueryAsync(sql, read);

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _database.DisposeAsync();
    }
}
