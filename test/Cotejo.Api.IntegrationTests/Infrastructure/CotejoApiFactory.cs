using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real Api in memory with the connection strings the AppHost would inject
/// (<c>ConnectionStrings:&lt;resource name&gt;</c>), pointing at the test containers.
/// </summary>
/// <param name="connectionStrings">Connection strings keyed by AppHost resource name.</param>
public sealed class CotejoApiFactory(IReadOnlyDictionary<string, string> connectionStrings)
    : WebApplicationFactory<Program>
{
    /// <summary>
    /// <c>MapDefaultEndpoints</c> maps <c>/health</c> and <c>/alive</c> only in Development, so the
    /// environment is set explicitly instead of relying on the WebApplicationFactory default.
    /// </summary>
    public const string EnvironmentName = "Development";

    /// <summary>
    /// <c>Outbox:Relay:Enabled</c> for the hosted Api: off explicitly, whatever <c>appsettings.json</c>
    /// says, so tests are deterministic; relay tests call <c>IOutboxRelay</c> directly (ADR-0008 section 3).
    /// </summary>
    public const string OutboxRelayEnabled = "false";

    /// <summary>
    /// <c>Database:SeedOnStartup</c> for the hosted Api: off explicitly, because the factory runs as
    /// Development and <c>appsettings.Development.json</c> turns seeding on (ADR-0008 section 9).
    /// </summary>
    public const string DatabaseSeedOnStartup = "false";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting("Database:SeedOnStartup", DatabaseSeedOnStartup);
        builder.UseSetting("Outbox:Relay:Enabled", OutboxRelayEnabled);

        // UseSetting (not ConfigureAppConfiguration) so the values are visible while Program.cs
        // runs: the Aspire client integrations read their connection string at registration time.
        foreach (var (name, connectionString) in connectionStrings)
        {
            builder.UseSetting($"ConnectionStrings:{name}", connectionString);
        }
    }
}
