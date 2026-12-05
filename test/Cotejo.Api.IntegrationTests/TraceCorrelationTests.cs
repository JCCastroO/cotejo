using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Task #67, ADR-0010 sections 9 and 10: the trace id lives in the structured logs and spans only; an external
/// <c>traceparent</c>/<c>tracestate</c>/<c>baggage</c> never chooses or joins our trace; outgoing calls still propagate.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TraceCorrelationTests(ApiFixture api)
{
    private const string ClientTraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string ClientSpanId = "b7ad6b7169203331";
    private const string ClientTraceParent = $"00-{ClientTraceId}-{ClientSpanId}-01";
    private const string ClientTraceState = "vendor=client-state-9d1c";
    private const string ClientBaggage = "client-key=client-value-5e2b";

    private static readonly string[] TraceHeaders = ["traceparent", "tracestate", "traceresponse", "X-Trace-Id", "Request-Id"];

    [Fact]
    public async Task Log_record_written_during_a_request_carries_that_requests_trace_and_span_id()
    {
        var logs = new List<LogRecord>();
        await using var host = CreateHost(out _, logs);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ProbeFilter.Path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var probe = (await response.Content.ReadFromJsonAsync<ProbeResult>())!;
        var record = logs.Should().ContainSingle(r => r.Body == ProbeFilter.LogMessage || r.FormattedMessage == ProbeFilter.LogMessage).Subject;
        record.TraceId.ToHexString().Should().Be(probe.TraceId);
        record.SpanId.ToHexString().Should().Be(probe.SpanId);
        record.TraceId.ToHexString().Should().NotBe("00000000000000000000000000000000");
    }

    [Fact]
    public void Console_logger_includes_scopes_in_Development()
    {
        // The activity-tracking scope (TraceId/SpanId) is only visible on the console when scopes are on (ADR-0010 O9).
        using var host = CreateHost(out _);
        var configuration = host.Services.GetRequiredService<IConfiguration>();

        configuration["Logging:Console:IncludeScopes"].Should().Be("True");
    }

    [Fact]
    public async Task Incoming_trace_context_is_ignored_the_server_span_is_a_new_root_trace()
    {
        var spans = new List<Activity>();
        await using var host = CreateHost(out var tracer, spans: spans);
        using var client = host.CreateClient();
        using var request = ClientRequest(ProbeFilter.Path);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var probe = (await response.Content.ReadFromJsonAsync<ProbeResult>())!;
        tracer().ForceFlush().Should().BeTrue();

        var server = spans.Should().ContainSingle(a => a.Kind == ActivityKind.Server && a.TraceId.ToHexString() == probe.TraceId).Subject;
        server.TraceId.ToHexString().Should().NotBe(ClientTraceId);
        server.ParentSpanId.Should().Be(default(ActivitySpanId), "no parent: a new root trace");
        server.ParentId.Should().BeNull();
        server.Links.Should().BeEmpty("the client value is not kept as a link");
        var everything = server.TagObjects.Select(t => $"{t.Key}={t.Value}")
            .Concat(server.Baggage.Select(b => $"{b.Key}={b.Value}"))
            .Append(server.TraceStateString ?? string.Empty);
        string.Join('\n', everything).Should().NotContain(ClientTraceId).And.NotContain(ClientSpanId)
            .And.NotContain("client-state").And.NotContain("client-value");
        server.TraceStateString.Should().BeNullOrEmpty();
        spans.Should().NotContain(a => a.TraceId.ToHexString() == ClientTraceId);
    }

    [Fact]
    public async Task Incoming_baggage_is_ignored()
    {
        await using var host = CreateHost(out _);
        using var client = host.CreateClient();
        using var request = ClientRequest(ProbeFilter.Path);

        using var response = await client.SendAsync(request);

        var probe = (await response.Content.ReadFromJsonAsync<ProbeResult>())!;
        probe.OtelBaggageCount.Should().Be(0);
        probe.ActivityBaggageCount.Should().Be(0);
    }

    [Fact]
    public async Task Outgoing_HttpClient_call_still_propagates_our_own_trace_context()
    {
        await using var target = await CaptureServer.StartAsync();
        await using var host = CreateHost(out _);
        using var client = host.CreateClient();
        using var request = ClientRequest($"{OutboundFilter.Path}?url={Uri.EscapeDataString(target.Url)}");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var probe = (await response.Content.ReadFromJsonAsync<ProbeResult>())!;
        target.TraceParent.Should().NotBeNull("outgoing HttpClient propagation stays on");
        var parts = target.TraceParent!.Split('-');
        parts[1].Should().Be(probe.TraceId, "the outgoing call continues our own (new) trace");
        parts[1].Should().NotBe(ClientTraceId);
        target.Baggage.Should().BeNull();
    }

    [Theory]
    [InlineData(ProbeFilter.Path)]
    [InlineData("/api/v1/does-not-exist")]
    [InlineData(ThrowingEndpointsStartupFilter.ThrowPath)]
    public async Task Responses_carry_no_trace_header(string path)
    {
        await using var host = CreateHost(out _);
        using var client = host.CreateClient();
        using var request = ClientRequest(path);

        using var response = await client.SendAsync(request);

        var headerNames = response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key));
        headerNames.Should().NotContain(TraceHeaders, "ADR-0010 O1: no trace identifier reaches the client");
    }

    private static HttpRequestMessage ClientRequest(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", ClientTraceParent);
        request.Headers.Add("tracestate", ClientTraceState);
        request.Headers.Add("baggage", ClientBaggage);
        return request;
    }

    private WebApplicationFactory<Program> CreateHost(
        out Func<TracerProvider> tracer, List<LogRecord>? logs = null, List<Activity>? spans = null)
    {
        var factory = api.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter, ProbeFilter>();
            services.AddSingleton<IStartupFilter, ThrowingEndpointsStartupFilter>();
            services.AddSingleton<IStartupFilter, OutboundFilter>();
            if (logs is not null)
            {
                services.Configure<OpenTelemetryLoggerOptions>(o => o.AddInMemoryExporter(logs));
            }

            if (spans is not null)
            {
                services.ConfigureOpenTelemetryTracerProvider(b => b.AddInMemoryExporter(spans));
            }
        }));

        tracer = () => factory.Services.GetRequiredService<TracerProvider>();
        return factory;
    }

    private sealed record ProbeResult(string TraceId, string SpanId, int OtelBaggageCount, int ActivityBaggageCount);

    private static ProbeResult Probe()
    {
        var activity = Activity.Current!;
        return new ProbeResult(
            activity.TraceId.ToHexString(), activity.SpanId.ToHexString(),
            Baggage.Current.Count, activity.Baggage.Count());
    }

    /// <summary>Mapped after the Api pipeline: logs once and reports the current trace.</summary>
    private sealed class ProbeFilter : IStartupFilter
    {
        public const string Path = "/__test/trace-probe";
        public const string LogMessage = "trace-probe-log-message";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet(Path, (ILogger<ProbeFilter> logger) =>
            {
#pragma warning disable CA1848, CA2254
                logger.LogInformation(LogMessage);
#pragma warning restore CA1848, CA2254
                return Results.Json(Probe());
            }));
        };
    }

    /// <summary>Calls <c>url</c> with a factory-made HttpClient from inside the request.</summary>
    private sealed class OutboundFilter : IStartupFilter
    {
        public const string Path = "/__test/outbound";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet(Path, async (string url, IHttpClientFactory factory) =>
            {
                using var http = factory.CreateClient();
                using var _ = await http.GetAsync(url);
                return Results.Json(Probe());
            }));
        };
    }

    /// <summary>A real loopback Kestrel server (so the runtime HttpClient diagnostics handler runs) capturing trace headers.</summary>
    private sealed class CaptureServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private CaptureServer(WebApplication app, string url)
        {
            _app = app;
            Url = url;
        }

        public string Url { get; }

        public string? TraceParent { get; private set; }

        public string? Baggage { get; private set; }

        public static async Task<CaptureServer> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            CaptureServer? server = null;
            app.MapGet("/capture", (HttpContext context) =>
            {
                server!.TraceParent = context.Request.Headers["traceparent"].FirstOrDefault();
                server.Baggage = context.Request.Headers["baggage"].FirstOrDefault();
                return Results.Ok();
            });
            await app.StartAsync();
            var address = app.Urls.First();
            server = new CaptureServer(app, $"{address}/capture");
            return server;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
