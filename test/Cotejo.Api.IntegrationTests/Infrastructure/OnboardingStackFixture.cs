using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.Keycloak;
using Testcontainers.PostgreSql;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// The stack of the onboarding end-to-end test: PostgreSQL, a real Keycloak importing the Development realm file, a Mailpit
/// on the same network under the alias <c>mailpit</c> (the SMTP host the realm file names), and the real Api validating
/// real Keycloak tokens. Redis and RabbitMQ are not needed by onboarding and point nowhere.
/// </summary>
public sealed class OnboardingStackFixture : IAsyncLifetime
{
    public const string KeycloakImage = "quay.io/keycloak/keycloak:26.8";
    public const string MailpitImage = "docker.io/axllent/mailpit:v1.34.1";
    public const string ProvisionerSecret = "DEV-ONLY-test-provisioner-secret";
    public const string OnboardingSecret = "DEV-ONLY-test-onboarding-secret";
    public const string BackOfficeClientId = "cotejo-backoffice-dev";
    public const string BackOfficeSecret = "DEV-ONLY-backoffice-dev-secret";

    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(5);

    private INetwork? _network;
    private IContainer? _mailpit;
    private KeycloakContainer? _keycloak;
    private PostgreSqlContainer? _postgres;
    private WebApplicationFactory<Program>? _api;

    public Uri KeycloakAddress => new((_keycloak ?? throw NotStarted()).GetBaseAddress());

    public Uri MailpitAddress
    {
        get
        {
            var mailpit = _mailpit ?? throw NotStarted();
            return new UriBuilder(Uri.UriSchemeHttp, mailpit.Hostname, mailpit.GetMappedPublicPort(8025)).Uri;
        }
    }

    public WebApplicationFactory<Program> Api => _api ?? throw NotStarted();

    public async Task InitializeAsync()
    {
        using var timeout = new CancellationTokenSource(StartupTimeout);
        try
        {
            _network = new NetworkBuilder().Build();
            await _network.CreateAsync(timeout.Token);

            _postgres = new PostgreSqlBuilder(ApiFixture.PostgreSqlImage).WithDatabase(ApiFixture.PostgreSqlConnectionName).Build();
            _mailpit = new ContainerBuilder(MailpitImage)
                .WithNetwork(_network)
                .WithNetworkAliases("mailpit")
                .WithPortBinding(8025, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8025).ForPath("/api/v1/info")))
                .Build();
            _keycloak = new KeycloakBuilder(KeycloakImage)
                .WithNetwork(_network)
                .WithResourceMapping(File.ReadAllBytes(RealmFile()), "/opt/keycloak/data/import/cotejo-realm.json")
                .WithEnvironment("COTEJO_PROVISIONER_SECRET", ProvisionerSecret)
                .WithEnvironment("COTEJO_ONBOARDING_SECRET", OnboardingSecret)
                .WithCommand("--import-realm")
                .Build();

            await DockerGuard.StartAsync(
                async token =>
                {
                    await Task.WhenAll(_postgres.StartAsync(token), _mailpit.StartAsync(token), _keycloak.StartAsync(token));
                    return true;
                },
                StartupTimeout,
                KeycloakImage);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }

        var keycloakAddress = KeycloakAddress.ToString().TrimEnd('/');
        _api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(CotejoApiFactory.EnvironmentName);
            builder.UseSetting("Database:SeedOnStartup", "false");
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Outbox:Relay:Enabled", "false");
            builder.UseSetting("Authentication:Authority", $"{keycloakAddress}/realms/cotejo");
            builder.UseSetting("Authentication:Audience", "cotejo-api");
            builder.UseSetting("Authentication:RequireHttpsMetadata", "false");
            builder.UseSetting("Identity:BaseAddress", keycloakAddress);
            builder.UseSetting("Identity:ProvisionerClientSecret", ProvisionerSecret);
            builder.UseSetting("Identity:OnboardingClientSecret", OnboardingSecret);
            builder.UseSetting($"ConnectionStrings:{ApiFixture.PostgreSqlConnectionName}", _postgres!.GetConnectionString());
            builder.UseSetting($"ConnectionStrings:{ApiFixture.RedisConnectionName}", "127.0.0.1:1,abortConnect=false,connectTimeout=100");
            builder.UseSetting($"ConnectionStrings:{ApiFixture.RabbitMqConnectionName}", "amqp://test:test@127.0.0.1:1");
        });
    }

    public async Task DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        foreach (var resource in new IAsyncDisposable?[] { _keycloak, _mailpit, _postgres, _network })
        {
            if (resource is not null)
            {
                await resource.DisposeAsync();
            }
        }
    }

    private static InvalidOperationException NotStarted() => new("The onboarding stack has not been started.");

    private static string RealmFile()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Cotejo.AppHost", "Keycloak", "cotejo-realm.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("The Development realm file src/Cotejo.AppHost/Keycloak/cotejo-realm.json was not found above the test output.");
    }
}

[CollectionDefinition(Name)]
public sealed class OnboardingStackCollection : ICollectionFixture<OnboardingStackFixture>
{
    public const string Name = "OnboardingStack";
}
