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

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);

        // UseSetting (not ConfigureAppConfiguration) so the values are visible while Program.cs
        // runs: the Aspire client integrations read their connection string at registration time.
        foreach (var (name, connectionString) in connectionStrings)
        {
            builder.UseSetting($"ConnectionStrings:{name}", connectionString);
        }
    }
}
