using System.Net;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Api.IntegrationTests;

/// <summary>A failed Result returned by an endpoint inside the real pipeline (ADR-0002, ADR-0010 section 9).</summary>
[Collection(ApiCollection.Name)]
public sealed class ResultEndpointTests(ApiFixture api)
{
    [Fact]
    public async Task Failed_NotFound_result_returns_404_problem_json_with_code_detail_and_no_trace_id()
    {
        await using var host = CreateHost(out _);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ResultEndpointsStartupFilter.NotFoundPath);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(404);
        root.GetProperty("code").GetString().Should().Be(ResultEndpointsStartupFilter.NotFoundCode);
        root.GetProperty("detail").GetString().Should().Be(ResultEndpointsStartupFilter.NotFoundMessage);
        root.GetProperty("instance").GetString().Should().Be(ResultEndpointsStartupFilter.NotFoundPath);
        root.TryGetProperty("traceId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Failed_Unexpected_result_returns_500_without_the_message_and_logs_one_Error()
    {
        await using var host = CreateHost(out var logs);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ResultEndpointsStartupFilter.UnexpectedPath);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var text = await response.Content.ReadAsStringAsync();
        text.Should().NotContain(ResultEndpointsStartupFilter.SecretMessage).And.NotContain("traceId");
        JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().Should().Be(ResultEndpointsStartupFilter.UnexpectedCode);
        var error = logs.GetSnapshot().Where(r => r.Level >= LogLevel.Error).Should().ContainSingle().Subject;
        error.Message.Should().Contain(ResultEndpointsStartupFilter.SecretMessage);
    }

    [Fact]
    public async Task Successful_result_returns_200_with_the_value()
    {
        await using var host = CreateHost(out _);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ResultEndpointsStartupFilter.OkPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("\"hello\"");
    }

    private WebApplicationFactory<Program> CreateHost(out FakeLogCollector logs)
    {
        var collector = FakeLogCollector.Create(new FakeLogCollectorOptions());
        logs = collector;

        var factory = api.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new ResultEndpointsStartupFilter());
                services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug)
                    .Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider>(new FakeLoggerProvider(collector))));
            });
        });

        _ = factory.Server;
        collector.Clear();
        return factory;
    }
}
