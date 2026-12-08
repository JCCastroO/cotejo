using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Testcontainers.Keycloak;

namespace Cotejo.Identity.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one Keycloak container, importing the Development realm file the AppHost imports
/// (<c>src/Cotejo.AppHost/Keycloak/cotejo-realm.json</c>), and one Mailpit container on the same network under the
/// alias <c>mailpit</c> (the SMTP host the realm file names), for every test in <see cref="KeycloakCollection"/>.
/// </summary>
public sealed class KeycloakFixture : IAsyncLifetime
{
    /// <summary>Same tag the AppHost pins (ADR-0005, task #118). Bump both together.</summary>
    public const string Image = "quay.io/keycloak/keycloak:26.8";

    /// <summary>Same tag the AppHost pins for Mailpit (ADR-0005, task #141). Bump both together.</summary>
    public const string MailpitImage = "docker.io/axllent/mailpit:v1.34.1";

    /// <summary>The provisioner secret injected into the realm file's <c>${COTEJO_PROVISIONER_SECRET}</c> placeholder. Test-only value.</summary>
    public const string ProvisionerSecret = "DEV-ONLY-test-provisioner-secret";

    /// <summary>The onboarding secret injected into the realm file's <c>${COTEJO_ONBOARDING_SECRET}</c> placeholder. Test-only value.</summary>
    public const string OnboardingSecret = "DEV-ONLY-test-onboarding-secret";

    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(5);

    private INetwork? _network;
    private IContainer? _mailpit;
    private KeycloakContainer? _container;

    /// <summary>Keycloak base address without a realm path, e.g. <c>http://localhost:32768</c>.</summary>
    public Uri BaseAddress => new(
        (_container ?? throw new InvalidOperationException("The Keycloak container has not been started.")).GetBaseAddress());

    /// <summary>Mailpit web/API address, e.g. <c>http://localhost:32769</c>.</summary>
    public Uri MailpitAddress
    {
        get
        {
            var mailpit = _mailpit ?? throw new InvalidOperationException("The Mailpit container has not been started.");
            return new UriBuilder(Uri.UriSchemeHttp, mailpit.Hostname, mailpit.GetMappedPublicPort(8025)).Uri;
        }
    }

    public async Task InitializeAsync() =>
        await DockerGuard.StartAsync(StartAsync, StartupTimeout);

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        if (_mailpit is not null)
        {
            await _mailpit.DisposeAsync();
        }

        if (_network is not null)
        {
            await _network.DisposeAsync();
        }
    }

    private async Task<bool> StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _network = new NetworkBuilder().Build();
            await _network.CreateAsync(cancellationToken);

            _mailpit = new ContainerBuilder(MailpitImage)
                .WithNetwork(_network)
                .WithNetworkAliases("mailpit")
                .WithPortBinding(8025, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8025).ForPath("/api/v1/info")))
                .Build();
            await _mailpit.StartAsync(cancellationToken);

            _container = new KeycloakBuilder(Image)
                .WithNetwork(_network)
                .WithResourceMapping(File.ReadAllBytes(RealmFile()), "/opt/keycloak/data/import/cotejo-realm.json")
                .WithEnvironment("COTEJO_PROVISIONER_SECRET", ProvisionerSecret)
                .WithEnvironment("COTEJO_ONBOARDING_SECRET", OnboardingSecret)
                .WithCommand("--import-realm")
                .Build();
            await _container.StartAsync(cancellationToken);
            return true;
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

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
public sealed class KeycloakCollection : ICollectionFixture<KeycloakFixture>
{
    public const string Name = "Keycloak";
}
