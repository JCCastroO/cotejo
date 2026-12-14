using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Tenancy;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #136, ADR-0014 sections 10 and 11: a token's tenant must be an active Tenant, for user and service tokens;
/// platform tokens skip the check; a registry that cannot be read fails closed with 503. The registry is an in-memory
/// stand-in, except in the 503 test, where it is the real repository over an unreachable database.
/// </summary>
public sealed class ActiveTenantCheckTests : IDisposable
{
    private static readonly Guid ActiveId = Guid.Parse(TestTokens.DefaultTenantId);
    private static readonly Guid SuspendedId = Guid.Parse("00000000-5eed-0000-0000-0000000000b2");
    private static readonly Guid PendingId = Guid.Parse("00000000-5eed-0000-0000-0000000000c3");
    private static readonly Guid UnknownId = Guid.Parse("00000000-5eed-0000-0000-0000000000d4");

    private readonly Dictionary<string, string> _connectionStrings = new()
    {
        ["cotejo"] = "Host=127.0.0.1;Port=1;Database=cotejo;Username=test;Password=test;Timeout=1;Command Timeout=1",
        ["cache"] = "127.0.0.1:1,abortConnect=false,connectTimeout=100",
        ["messaging"] = "amqp://test:test@127.0.0.1:1",
    };

    private readonly Dictionary<Guid, Tenant> _registry = [];
    private readonly MovableClock _clock = new();
    private readonly CotejoApiFactory _factory;

    public ActiveTenantCheckTests()
    {
        _registry[ActiveId] = Make(ActiveId, TenantStatus.Active);
        _registry[SuspendedId] = Make(SuspendedId, TenantStatus.Suspended);
        _registry[PendingId] = Make(PendingId, TenantStatus.Pending);

        _factory = new CotejoApiFactory(_connectionStrings)
        {
            MigrateOnStartup = false,
            EnforceActiveTenant = true,
            ConfigureServices = services =>
            {
                services.RemoveAll<ITenantRepository>();
                services.AddScoped<ITenantRepository>(_ => new FakeRegistry(_registry));
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(_clock);
            },
        };
    }

    public void Dispose() => _factory.Dispose();

    private static Tenant Make(Guid id, TenantStatus status)
    {
        var tenant = Tenant.Create(id, "Fake Ltda", Cnpj.Create("11.222.333/0001-81").Value, DateTimeOffset.UnixEpoch).Value;
        if (status != TenantStatus.Pending)
        {
            tenant.Activate(DateTimeOffset.UnixEpoch);
        }

        if (status == TenantStatus.Suspended)
        {
            tenant.Suspend();
        }

        return tenant;
    }

    private static string Token(Guid tenant, string kind) => kind == "service"
        ? TestTokens.Create(tenantId: tenant.ToString("D"), principalType: "service", roles: ["integration"])
        : TestTokens.Create(tenantId: tenant.ToString("D"));

    [Theory]
    [InlineData("user")]
    [InlineData("service")]
    public async Task Active_tenant_reaches_the_handler_for_user_and_service_tokens(string kind)
    {
        const string path = PrincipalEndpointsStartupFilter.TenantActorPath;
        using var client = ClientWith(_factory, Token(ActiveId, kind));

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("user", "unknown")]
    [InlineData("service", "unknown")]
    [InlineData("user", "suspended")]
    [InlineData("service", "suspended")]
    [InlineData("user", "pending")]
    [InlineData("service", "pending")]
    public async Task Unknown_suspended_and_pending_tenants_get_403_tenant_inactive_for_user_and_service(string kind, string state)
    {
        var tenant = state switch { "unknown" => UnknownId, "suspended" => SuspendedId, _ => PendingId };
        const string path = PrincipalEndpointsStartupFilter.TenantActorPath;
        using var client = ClientWith(_factory, Token(tenant, kind));

        using var response = await client.GetAsync(path);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.tenant_inactive", tenant);
    }

    [Fact]
    public async Task Tenant_suspended_while_its_answer_is_cached_is_rejected_once_the_ttl_has_passed()
    {
        var clock = _clock;
        using var client = ClientWith(_factory, Token(ActiveId, "user"));

        (await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath)).StatusCode.Should().Be(HttpStatusCode.OK);

        _registry[ActiveId].Suspend();
        clock.Advance(TimeSpan.FromSeconds(29));
        (await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath)).StatusCode.Should().Be(
            HttpStatusCode.OK, "the answer is cached for 30 s on this instance");

        clock.Advance(TimeSpan.FromSeconds(2));
        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);
        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.tenant_inactive", ActiveId);
    }

    [Fact]
    public async Task Admin_of_a_pending_tenant_who_completed_the_invite_is_rejected_until_the_tenant_is_activated()
    {
        // The admin has a valid tenant-admin user token (password set through the invite), but the tenant is Pending.
        var token = TestTokens.Create(tenantId: PendingId.ToString("D"), roles: ["tenant-admin"]);
        using var client = ClientWith(_factory, token);

        using var before = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);
        await AssertProblemAsync(before, HttpStatusCode.Forbidden, "auth.tenant_inactive", PendingId);

        _registry[PendingId].Activate(DateTimeOffset.UnixEpoch);
        _clock.Advance(TimeSpan.FromSeconds(6)); // past the 5 s negative cache

        using var after = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);
        after.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Platform_token_skips_the_check_and_never_reads_the_registry()
    {
        var reads = 0;
        using var factory = new CotejoApiFactory(_connectionStrings)
        {
            MigrateOnStartup = false,
            EnforceActiveTenant = true,
            ConfigureServices = services =>
            {
                services.RemoveAll<ITenantRepository>();
                services.AddScoped<ITenantRepository>(_ => new FakeRegistry(_registry, () => reads++));
            },
        };
        using var client = ClientWith(factory, TestTokens.CreatePlatform());

        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.PlatformActorPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        reads.Should().Be(0);
    }

    [Fact]
    public async Task Unreadable_registry_fails_closed_with_503()
    {
        // The real repository over a database that is not there.
        using var factory = new CotejoApiFactory(_connectionStrings) { MigrateOnStartup = false, EnforceActiveTenant = true };
        using var client = ClientWith(factory, Token(ActiveId, "user"));

        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "auth.tenant_registry_unavailable", ActiveId);
    }

    private static HttpClient ClientWith(CotejoApiFactory factory, string token, Action<IServiceCollection>? more = null)
    {
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            PrincipalEndpointsStartupFilter.AddServices(services);
            more?.Invoke(services);
        }));
        var client = host.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, Guid tenant)
    {
        response.StatusCode.Should().Be(status);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        body.RootElement.GetProperty("code").GetString().Should().Be(code);
        text.Should().NotContain(tenant.ToString("D"), "the tenant id is never echoed");
    }

    private sealed class MovableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FakeRegistry(Dictionary<Guid, Tenant> rows, Action? onRead = null) : ITenantRepository
    {
        public Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            onRead?.Invoke();
            return Task.FromResult(rows.GetValueOrDefault(id));
        }

        public void Add(Tenant tenant) => throw new NotSupportedException();

        public Task<Tenant?> FindByCnpjAsync(Cnpj cnpj, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Tenant>> ListAsync(int skip, int take, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Remove(Tenant tenant) => throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
