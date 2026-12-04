namespace Cotejo.Api.IntegrationTests.Infrastructure;

// Pins the connection names to the AppHost resources, so the factory injects what Aspire would.
// Needs no Docker: it reads constants only.
public sealed class ApiFixtureTests
{
    [Fact]
    public void Connection_names_match_the_AppHost_resources()
    {
        ApiFixture.PostgreSqlConnectionName.Should().Be("cotejo");
        ApiFixture.RedisConnectionName.Should().Be("cache");
        ApiFixture.RabbitMqConnectionName.Should().Be("messaging");
    }

    [Fact]
    public void Images_are_pinned_to_the_AppHost_default_tags()
    {
        ApiFixture.PostgreSqlImage.Should().Be("docker.io/library/postgres:18.6");
        ApiFixture.RedisImage.Should().Be("docker.io/library/redis:8.10");
        ApiFixture.RabbitMqImage.Should().Be("docker.io/library/rabbitmq:4.4");
    }

    [Fact]
    public void Factory_runs_the_Api_in_Development_so_health_endpoints_are_mapped()
    {
        CotejoApiFactory.EnvironmentName.Should().Be("Development");
    }
}
