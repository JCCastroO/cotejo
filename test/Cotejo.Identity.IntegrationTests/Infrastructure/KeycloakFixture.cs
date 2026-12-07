using Testcontainers.Keycloak;

namespace Cotejo.Identity.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one Keycloak container, importing the Development realm file the AppHost imports
/// (<c>src/Cotejo.AppHost/Keycloak/cotejo-realm.json</c>), for every test in <see cref="KeycloakCollection"/>.
/// </summary>
public sealed class KeycloakFixture : IAsyncLifetime
{
    /// <summary>Same tag the AppHost pins (ADR-0005, task #118). Bump both together.</summary>
    public const string Image = "quay.io/keycloak/keycloak:26.8";

    /// <summary>The provisioner secret injected into the realm file's <c>${COTEJO_PROVISIONER_SECRET}</c> placeholder. Test-only value.</summary>
    public const string ProvisionerSecret = "DEV-ONLY-test-provisioner-secret";

    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(5);

    private KeycloakContainer? _container;

    /// <summary>Keycloak base address without a realm path, e.g. <c>http://localhost:32768</c>.</summary>
    public Uri BaseAddress => new(
        (_container ?? throw new InvalidOperationException("The Keycloak container has not been started.")).GetBaseAddress());

    public async Task InitializeAsync() =>
        _container = await DockerGuard.StartAsync(StartContainerAsync, StartupTimeout);

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static async Task<KeycloakContainer> StartContainerAsync(CancellationToken cancellationToken)
    {
        var container = new KeycloakBuilder(Image)
            .WithResourceMapping(File.ReadAllBytes(RealmFile()), "/opt/keycloak/data/import/cotejo-realm.json")
            .WithEnvironment("COTEJO_PROVISIONER_SECRET", ProvisionerSecret)
            .WithCommand("--import-realm")
            .Build();

        try
        {
            await container.StartAsync(cancellationToken);
            return container;
        }
        catch
        {
            await container.DisposeAsync();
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
