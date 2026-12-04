using Cotejo.Cache.IntegrationTests.Infrastructure;
using StackExchange.Redis;

namespace Cotejo.Cache.IntegrationTests;

[Collection(RedisCollection.Name)]
public sealed class RedisSmokeTests(RedisFixture redis)
{
    [Fact]
    public async Task Container_round_trips_one_key_with_SET_and_GET()
    {
        await using var connection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        var database = connection.GetDatabase();
        var key = new RedisKey($"smoke:{Guid.NewGuid():N}");

        var stored = await database.StringSetAsync(key, "cotejo");
        var value = await database.StringGetAsync(key);

        stored.Should().BeTrue();
        value.ToString().Should().Be("cotejo");
    }

    [Fact]
    public async Task Container_runs_the_pinned_Redis_version()
    {
        await using var connection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        var server = connection.GetServer(connection.GetEndPoints().Single());

        server.Version.Should().BeGreaterThanOrEqualTo(new Version(8, 10))
            .And.BeLessThan(new Version(8, 11));
    }
}
