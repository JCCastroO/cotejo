using System.Net;
using Cotejo.Api.IntegrationTests.Infrastructure;

namespace Cotejo.Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class HealthEndpointTests(ApiFixture api)
{
    [Fact]
    public async Task Get_health_returns_200_Healthy_when_PostgreSQL_Redis_and_RabbitMQ_are_reachable()
    {
        using var client = api.Factory.CreateAnonymousClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }
}
