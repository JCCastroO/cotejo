using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #134, ADR-0013 resolved questions and ADR-0014 section 8: no endpoint exposes the audit trail, to a tenant or
/// to anyone else (an operator query endpoint is a later task). Same no-container setup as <see cref="PlatformPrincipalTests"/>.
/// </summary>
public sealed class AuditAccessTests : IDisposable
{
    private readonly CotejoApiFactory _factory = new(new Dictionary<string, string>
    {
        ["cotejo"] = "Host=127.0.0.1;Port=1;Database=cotejo;Username=test;Password=test;Timeout=1",
        ["cache"] = "127.0.0.1:1,abortConnect=false,connectTimeout=100",
        ["messaging"] = "amqp://test:test@127.0.0.1:1",
    })
    {
        MigrateOnStartup = false,
    };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void No_endpoint_route_mentions_the_audit_trail()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        endpoints.Should().NotBeEmpty();
        endpoints.Select(EndpointPolicyClassifier.Describe)
            .Should().NotContain(route => route.Contains("audit", StringComparison.OrdinalIgnoreCase));
    }
}
