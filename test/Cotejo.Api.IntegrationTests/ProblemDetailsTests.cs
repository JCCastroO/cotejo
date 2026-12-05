using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Api.IntegrationTests;

/// <summary>ADR-0010 sections 5 and 9: ProblemDetails at the edge, one Error log, no trace id to the client.</summary>
[Collection(ApiCollection.Name)]
public sealed class ProblemDetailsTests(ApiFixture api)
{
    private static readonly string[] TraceHeaders = ["traceparent", "tracestate", "traceresponse", "X-Trace-Id", "Request-Id"];

    private static readonly string[] ExceptionLeaks =
        [ThrowingEndpointsStartupFilter.SecretMessage, nameof(InvalidOperationException), "System.", " at Cotejo", "StackTrace"];

    [Fact]
    public async Task Unhandled_exception_returns_500_problem_json_with_code_unexpected_and_no_trace_id()
    {
        await using var host = CreateHost(out _, out _);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ThrowingEndpointsStartupFilter.ThrowPath);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(500);
        root.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("type").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("instance").GetString().Should().Be(ThrowingEndpointsStartupFilter.ThrowPath);
        root.GetProperty("code").GetString().Should().Be("unexpected");
        root.TryGetProperty("traceId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Unhandled_exception_response_in_Development_never_contains_the_exception_message_type_or_stack()
    {
        await using var host = CreateHost(out _, out _);
        host.Services.GetRequiredService<IHostEnvironment>().IsDevelopment().Should().BeTrue();
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ThrowingEndpointsStartupFilter.ThrowPath);

        var text = await response.Content.ReadAsStringAsync()
            + string.Join('\n', response.Headers.Select(h => $"{h.Key}: {string.Join(',', h.Value)}"));
        foreach (var leak in ExceptionLeaks)
        {
            text.Should().NotContain(leak);
        }
    }

    [Fact]
    public async Task Unhandled_exception_is_logged_at_Error_exactly_once_across_all_categories_with_route_status_code_and_trace()
    {
        await using var host = CreateHost(out var logs, out var filter);
        Activity? requestActivity = null;
        filter.OnRequest = _ => requestActivity = Activity.Current;
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ThrowingEndpointsStartupFilter.ThrowPath);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var errors = logs.GetSnapshot().Where(r => r.Level >= LogLevel.Error).ToList();
        errors.Should().ContainSingle("the global handler is the single owner (framework log suppressed)");
        var error = errors.Single();
        error.Id.Id.Should().BeInRange(1000, 1999);
        error.Category.Should().Contain("UnhandledExceptionHandler");
        error.Exception.Should().BeOfType<InvalidOperationException>();
        error.Message.Should().Contain(ThrowingEndpointsStartupFilter.ThrowPath).And.Contain("500").And.Contain("unexpected");

        // TraceId/SpanId of the request span: exported natively by OTel log records; in-process the
        // host's activity tracking exposes the same values as scopes.
        requestActivity.Should().NotBeNull();
        var scopeValues = error.Scopes.SelectMany(ScopePairs).ToDictionary(p => p.Key, p => p.Value?.ToString());
        scopeValues["TraceId"].Should().Be(requestActivity!.TraceId.ToHexString());
        scopeValues["SpanId"].Should().Be(requestActivity.SpanId.ToHexString());
    }

    [Fact]
    public async Task Client_aborted_OperationCanceledException_is_logged_at_Debug_only_without_500_or_Error_log()
    {
        await using var host = CreateHost(out var logs, out _);
        using var client = host.CreateClient();

        try
        {
            using var response = await client.GetAsync(ThrowingEndpointsStartupFilter.CancelledByClientPath);
            response.StatusCode.Should().NotBe(HttpStatusCode.InternalServerError);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // The aborted TestServer request may surface as a client-side failure; the logs decide.
        }

        // The aborted client returns before the server finishes unwinding: wait for the Debug record.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!logs.GetSnapshot().Any(IsAbortRecord) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        var records = logs.GetSnapshot();
        records.Where(r => r.Level >= LogLevel.Error).Should().BeEmpty();
        records.Count(IsAbortRecord).Should().Be(1);
        records.Any(r => r.Category?.StartsWith("Cotejo.Api", StringComparison.Ordinal) == true).Should().BeFalse("our handler is not involved in a client abort");
    }

    [Fact]
    public async Task OperationCanceledException_without_client_abort_returns_500_problem_json()
    {
        await using var host = CreateHost(out var logs, out _);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ThrowingEndpointsStartupFilter.CancelledWithoutAbortPath);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        logs.GetSnapshot().Where(r => r.Level >= LogLevel.Error).Should().ContainSingle();
    }

    [Fact]
    public async Task Unknown_route_under_api_v1_returns_404_problem_json_without_trace_id()
    {
        await using var host = CreateHost(out _, out _);
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/api/v1/does-not-exist");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetInt32().Should().Be(404);
        body.RootElement.TryGetProperty("traceId", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(ThrowingEndpointsStartupFilter.ThrowPath)]
    [InlineData("/api/v1/does-not-exist")]
    [InlineData("/health")]
    public async Task No_response_carries_a_trace_header(string path)
    {
        await using var host = CreateHost(out _, out _);
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");

        using var response = await client.SendAsync(request);

        var headerNames = response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key));
        headerNames.Should().NotContain(TraceHeaders, "ADR-0010 O1: no trace identifier reaches the client");
    }

    private WebApplicationFactory<Program> CreateHost(out FakeLogCollector logs, out ThrowingEndpointsStartupFilter filter)
    {
        var collector = FakeLogCollector.Create(new FakeLogCollectorOptions());
        var startupFilter = new ThrowingEndpointsStartupFilter();
        logs = collector;
        filter = startupFilter;

        var factory = api.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(startupFilter);
                services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddFilter("Cotejo.Api", LogLevel.Debug).AddFilter("Microsoft.AspNetCore", LogLevel.Debug)
                    .Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider>(new FakeLoggerProvider(collector))));
            });
        });

        // Start the host now and drop what startup logged (e.g. EF migration records), so the tests
        // count only what the request produced.
        _ = factory.Server;
        collector.Clear();

        return factory;
    }

    private static bool IsAbortRecord(FakeLogRecord r) =>
        r.Level == LogLevel.Debug
        && r.Category == "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware"
        && r.Message.Contains("aborted by the client", StringComparison.Ordinal);

    private static IEnumerable<KeyValuePair<string, object?>> ScopePairs(object? scope) =>
        scope is IEnumerable<KeyValuePair<string, object?>> pairs ? pairs : [];
}
