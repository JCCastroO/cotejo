using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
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

    /// <summary>
    /// <c>Database:MigrateOnStartup</c> for the hosted Api. Tests that need no database (authentication) turn it
    /// off so the host starts without PostgreSQL.
    /// </summary>
    public bool MigrateOnStartup { get; init; } = true;

    /// <summary>
    /// Keeps the real active-tenant check of issue #136. Off by default: an allow-any resolver replaces it, so tests
    /// that are not about it need no tenant rows.
    /// </summary>
    public bool EnforceActiveTenant { get; init; }

    /// <summary>Extra service overrides, applied last.</summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);

        // Every test client is authenticated by default; anonymous tests use CreateAnonymousClient().
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.Create());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting("Database:SeedOnStartup", DatabaseSeedOnStartup);
        builder.UseSetting("Database:MigrateOnStartup", MigrateOnStartup ? "true" : "false");
        builder.UseSetting("Outbox:Relay:Enabled", OutboxRelayEnabled);

        // Settings in every environment, so a Production host (ADR-0011 section 9) starts too.
        builder.UseSetting("Authentication:Authority", TestTokens.Issuer);
        builder.UseSetting("Authentication:Audience", TestTokens.Audience);

        // Trust the test key instead of fetching Keycloak's metadata; the Api's own validation rules stay.
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                    new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer });
                options.TokenValidationParameters.IssuerSigningKey = TestTokens.SigningKey;
            });

            if (!EnforceActiveTenant)
            {
                services.RemoveAll<ITenantResolver>();
                services.AddScoped<ITenantResolver, AllowAnyTenantResolver>();
            }

            ConfigureServices?.Invoke(services);
        });

        // UseSetting (not ConfigureAppConfiguration) so the values are visible while Program.cs
        // runs: the Aspire client integrations read their connection string at registration time.
        foreach (var (name, connectionString) in connectionStrings)
        {
            builder.UseSetting($"ConnectionStrings:{name}", connectionString);
        }
    }
}
