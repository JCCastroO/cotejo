using Cotejo.Application.Tenancy;
using Cotejo.Application.Abstractions.Telemetry;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Cotejo.Api.Http;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Application.Abstractions.Behaviors;
using Cotejo.Data;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Results;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Task #71, ADR-0010 section 10 (O6, O7 baseline): sensitive data is kept out by never capturing it. Proves it for
/// EF Core/Npgsql spans and logs, the ASP.NET Core and HttpClient instrumentation, the mediator behaviour and the
/// error contract. Sensitive here: document numbers, monetary amounts and tenant ids.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SensitiveDataTests(ApiFixture api)
{
    private const string PlantedDocumentNumber = "529.982.247-25";
    private const decimal PlantedAmount = 7654321.89m;
    private static readonly Guid PlantedTenantId = Guid.Parse("d4c3b2a1-5e6f-4789-8abc-0123456789ab");
    private const string PlantedSubject = "b7e1c0de-1f2a-4b3c-8d4e-5f6a7b8c9d0e";

    private const string SecretQueryValue = "secret-query-value-91ac";
    private const string SecretAuthorization = "Bearer secret-bearer-token-77e1";
    private const string SecretCookie = "session=secret-cookie-value-3b8d";

    // Every textual shape a planted value can take.
    private static readonly string[] PlantedValues =
    [
        PlantedDocumentNumber,
        "52998224725",
        "7654321.89",
        "7654321,89",
        PlantedTenantId.ToString("D"),
        PlantedTenantId.ToString("N"),
        PlantedTenantId.ToString("D").ToUpperInvariant(),
    ];

    private static readonly string[] SecretValues =
    [
        SecretQueryValue, "secret-bearer-token-77e1", "secret-cookie-value-3b8d",
    ];

    // ---- Acceptance: Development-only EF switches are covered by Cotejo.Data.IntegrationTests (DependencyInjectionTests).

    [Fact]
    public async Task Npgsql_span_of_an_EF_query_has_parameter_placeholders_and_never_the_values()
    {
        var logs = new List<LogRecord>();
        var spans = new List<Activity>();
        await using var host = CreateHost(logs: logs, spans: spans);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(DbFilter.Path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Flush(host);
        var database = Snapshot(spans).Where(a => a.GetTagItem("db.query.text") is string).ToList();
        database.Should().NotBeEmpty("the Npgsql instrumentation must have produced a span for the query");
        var query = database.Single(a => ((string)a.GetTagItem("db.query.text")!).Contains("outbox_messages", StringComparison.Ordinal));
        ((string)query.GetTagItem("db.query.text")!).Should().Contain("@tenantId", "values travel as named parameters, not in the text");
        query.TagObjects.Select(t => t.Key).Should().NotContain(key => key.StartsWith("db.query.parameter", StringComparison.Ordinal));
        AssertNoPlantedValue("spans", Describe(spans));
        AssertNoPlantedValue("logs", Describe(logs));
    }

    [Fact]
    public async Task AspNetCore_span_redacts_query_string_values_and_captures_no_Authorization_or_cookie_header()
    {
        var spans = new List<Activity>();
        await using var host = CreateHost(spans: spans);
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{HttpFilter.Path}?token={SecretQueryValue}");
        request.Headers.TryAddWithoutValidation("Authorization", SecretAuthorization);
        request.Headers.TryAddWithoutValidation("Cookie", SecretCookie);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Flush(host);
        var server = Snapshot(spans).Should().ContainSingle(a => a.Kind == ActivityKind.Server).Subject;
        ((string)server.GetTagItem("url.query")!).Should().Contain("token=Redacted").And.NotContain(SecretQueryValue);
        server.TagObjects.Select(t => t.Key).Should().NotContain(key => key.StartsWith("http.request.header.", StringComparison.Ordinal))
            .And.NotContain(key => key.StartsWith("http.response.header.", StringComparison.Ordinal));
        AssertNoSecret("spans", Describe(spans));
    }

    [Fact]
    public async Task HttpClient_span_redacts_query_string_values_and_captures_no_Authorization_or_cookie_header()
    {
        var spans = new List<Activity>();
        await using var target = await CaptureServer.StartAsync();
        await using var host = CreateHost(spans: spans);
        using var client = host.CreateClient();

        using var response = await client.GetAsync($"{OutboundFilter.Path}?url={Uri.EscapeDataString(target.Url)}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        target.ReceivedAuthorization.Should().Be(SecretAuthorization, "the request really carried the header");
        Flush(host);
        var outgoing = Snapshot(spans).Should().ContainSingle(a => a.Kind == ActivityKind.Client && a.GetTagItem("url.full") is string).Subject;
        ((string)outgoing.GetTagItem("url.full")!).Should().EndWith("/capture?*", "the whole query string is redacted").And.NotContain(SecretQueryValue);
        outgoing.TagObjects.Select(t => t.Key).Should().NotContain(key => key.StartsWith("http.request.header.", StringComparison.Ordinal))
            .And.NotContain(key => key.StartsWith("http.response.header.", StringComparison.Ordinal));
        AssertNoSecret("spans", Describe(spans));
    }

    [Fact]
    public void No_instrumentation_enrichment_is_configured_so_no_header_can_be_copied_into_a_span()
    {
        using var host = CreateHost();
        var aspNetCore = host.Services.GetRequiredService<IOptionsMonitor<AspNetCoreTraceInstrumentationOptions>>().CurrentValue;
        var httpClient = host.Services.GetRequiredService<IOptionsMonitor<HttpClientTraceInstrumentationOptions>>().CurrentValue;

        aspNetCore.EnrichWithHttpRequest.Should().BeNull();
        aspNetCore.EnrichWithHttpResponse.Should().BeNull();
        aspNetCore.EnrichWithException.Should().BeNull();
        httpClient.EnrichWithHttpRequestMessage.Should().BeNull();
        httpClient.EnrichWithHttpResponseMessage.Should().BeNull();
        httpClient.EnrichWithException.Should().BeNull();
    }

    [Fact]
    public void EF_Core_command_logging_is_Warning_outside_Development_and_Information_in_Development()
    {
        const string category = "Microsoft.EntityFrameworkCore.Database.Command";
        using var production = CreateHost(environment: Environments.Production);
        using var development = CreateHost();

        production.Services.GetRequiredService<IHostEnvironment>().IsProduction().Should().BeTrue();
        var productionLogger = production.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);
        productionLogger.IsEnabled(LogLevel.Information).Should().BeFalse();
        productionLogger.IsEnabled(LogLevel.Warning).Should().BeTrue();
        development.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category)
            .IsEnabled(LogLevel.Information).Should().BeTrue();
    }

    [Theory]
    [InlineData("ok", HttpStatusCode.NoContent)]
    [InlineData("unexpected", HttpStatusCode.InternalServerError)]
    [InlineData("throw", HttpStatusCode.InternalServerError)]
    public async Task Planted_document_number_amount_and_tenant_id_never_reach_logs_scopes_spans_or_the_response(
        string mode, HttpStatusCode expectedStatus)
    {
        var logs = new List<LogRecord>();
        var spans = new List<Activity>();
        await using var host = CreateHost(logs: logs, spans: spans);
        using var client = host.CreateClient();

        using var response = await client.PostAsJsonAsync(
            $"{PlantedFilter.PathPrefix}{mode}", new PlantedBody(PlantedDocumentNumber, PlantedAmount, PlantedTenantId));

        response.StatusCode.Should().Be(expectedStatus);
        var body = await response.Content.ReadAsStringAsync();
        if (mode != "ok")
        {
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        }

        Flush(host);
        // The capture works: the behaviour's own records and span are present before asserting absence.
        Describe(logs).Should().Contain("RequestName").And.Contain("RecordPayment");
        Snapshot(spans).Should().Contain(a => a.OperationName == "RecordPayment");
        AssertNoPlantedValue("log records and scopes", Describe(logs));
        AssertNoPlantedValue("span tags", Describe(spans));
        AssertNoPlantedValue("response body", body);
        AssertNoPlantedValue("response headers", string.Join('\n', response.Headers.Select(h => $"{h.Key}={string.Join(',', h.Value)}")));
    }

    // ---- Task #119: the token, its sub and its tenant_id claim (ADR-0011 section 2: sub is Personal, tenant_id is Financial)

    [Theory]
    [InlineData("ok", HttpStatusCode.NoContent, false)]
    [InlineData("unexpected", HttpStatusCode.InternalServerError, false)]
    [InlineData("throw", HttpStatusCode.InternalServerError, false)]
    [InlineData("forbidden", HttpStatusCode.Forbidden, false)]
    [InlineData("bad-signature", HttpStatusCode.Unauthorized, true)]
    [InlineData("expired", HttpStatusCode.Unauthorized, true)]
    public async Task Planted_token_sub_and_tenant_id_claim_never_reach_logs_scopes_spans_or_ProblemDetails(
        string mode, HttpStatusCode expectedStatus, bool invalidToken)
    {
        var logs = new List<LogRecord>();
        var spans = new List<Activity>();
        var tenant = PlantedTenantId.ToString("D");
        var token = mode switch
        {
            "bad-signature" => TestTokens.Create(subject: PlantedSubject, tenantId: tenant, key: TestTokens.OtherKey),
            "expired" => TestTokens.Create(
                subject: PlantedSubject, tenantId: tenant,
                notBefore: DateTime.UtcNow.AddMinutes(-20), expires: DateTime.UtcNow.AddMinutes(-10)),
            _ => TestTokens.Create(subject: PlantedSubject, tenantId: tenant, roles: ["viewer"]),
        };
        await using var host = CreateHost(logs: logs, spans: spans);
        using var client = host.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = mode switch
        {
            "forbidden" => await client.GetAsync(AuthEndpointsStartupFilter.RolePath),
            "bad-signature" or "expired" => await client.GetAsync(AuthEndpointsStartupFilter.ProtectedPath),
            _ => await client.PostAsJsonAsync(
                $"{PlantedFilter.PathPrefix}{mode}", new PlantedBody(PlantedDocumentNumber, PlantedAmount, PlantedTenantId)),
        };

        response.StatusCode.Should().Be(expectedStatus);
        var body = await response.Content.ReadAsStringAsync();
        if (expectedStatus != HttpStatusCode.NoContent)
        {
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        }

        if (invalidToken)
        {
            response.Headers.WwwAuthenticate.Select(h => h.ToString()).Should().ContainSingle().Which.Should().Be("Bearer");
        }

        Flush(host);
        var spanText = Describe(spans);
        spanText.Should().Contain("/__test/", "the server span of the request was captured");
        var segments = token.Split('.');
        string[] planted = [token, segments[1], segments[2], PlantedSubject, tenant, tenant.ToUpperInvariant(), PlantedTenantId.ToString("N")];
        foreach (var (where, text) in new[]
        {
            ("log records and scopes", Describe(logs)),
            ("span tags", spanText),
            ("response body", body),
            ("response headers", string.Join('\n', response.Headers.Select(h => $"{h.Key}={string.Join(',', h.Value)}"))),
        })
        {
            foreach (var value in planted)
            {
                text.Should().NotContain(value, $"the planted token, sub or tenant_id must not appear in {where}");
            }
        }
    }

    // ---- Issue #131: the API credential secret and label (ADR-0013 sections 4 and 6: label is Personal, secret never logged)

    private const string PlantedLabel = "Planted Label 5530";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Planted_credential_secret_and_label_never_reach_logs_scopes_spans_or_the_failure_response(bool providerFails)
    {
        var logs = new List<LogRecord>();
        var spans = new List<Activity>();
        var identity = new FakeIdentity
        {
            CreateFailure = providerFails ? Error.Unexpected("identity.unexpected_response", "failed") : null,
        };
        await using var host = CreateHost(logs: logs, spans: spans, identity: identity);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", TestTokens.Create(roles: ["tenant-admin"]));

        using var created = await client.PostAsJsonAsync("/api/v1/api-credentials", new { label = PlantedLabel });
        using var listed = await client.GetAsync("/api/v1/api-credentials");

        created.StatusCode.Should().Be(providerFails ? HttpStatusCode.InternalServerError : HttpStatusCode.Created);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        Flush(host);
        var spanText = Describe(spans);
        spanText.Should().Contain("CreateApiCredentialCommand", "the mediator span of the request was captured");
        var capturedLogs = Describe(logs);
        capturedLogs.Should().Contain("CreateApiCredentialCommand");
        foreach (var (where, text) in new[] { ("log records and scopes", capturedLogs), ("span tags", spanText) })
        {
            text.Should().NotContain(FakeIdentity.Secret, $"the secret must not appear in {where}")
                .And.NotContain(PlantedLabel, $"the label is Personal and must not appear in {where}");
        }

        if (providerFails)
        {
            (await created.Content.ReadAsStringAsync()).Should().NotContain(FakeIdentity.Secret).And.NotContain(PlantedLabel);
        }
    }

    // ---- Issue #132: the rotated secret

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Planted_rotated_secret_never_reaches_logs_scopes_spans_or_the_failure_response(bool providerFails)
    {
        var logs = new List<LogRecord>();
        var spans = new List<Activity>();
        var identity = new FakeIdentity
        {
            RotateFailure = providerFails ? Error.Unexpected("identity.unexpected_response", "failed") : null,
        };
        var clientId = CredentialClientId.Generate();
        identity.Add(Guid.Parse(TestTokens.DefaultTenantId), new CredentialSummary(clientId, "ERP", DateTimeOffset.UtcNow));
        await using var host = CreateHost(logs: logs, spans: spans, identity: identity);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", TestTokens.Create(roles: ["tenant-admin"]));

        using var rotated = await client.PostAsync($"/api/v1/api-credentials/{clientId}/rotate", content: null);

        rotated.StatusCode.Should().Be(providerFails ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
        if (!providerFails)
        {
            (await rotated.Content.ReadAsStringAsync()).Should().Contain(FakeIdentity.Secret, "the secret is returned once, by the response");
        }

        Flush(host);
        var spanText = Describe(spans);
        spanText.Should().Contain("RotateApiCredentialCommand", "the mediator span of the request was captured");
        var capturedLogs = Describe(logs);
        capturedLogs.Should().Contain("RotateApiCredentialCommand");
        foreach (var (where, text) in new[] { ("log records and scopes", capturedLogs), ("span tags", spanText) })
        {
            text.Should().NotContain(FakeIdentity.Secret, $"the rotated secret must not appear in {where}");
        }

        if (providerFails)
        {
            (await rotated.Content.ReadAsStringAsync()).Should().NotContain(FakeIdentity.Secret);
        }
    }

    // ---- helpers

    private static void AssertNoPlantedValue(string where, string text)
    {
        foreach (var value in PlantedValues)
        {
            text.Should().NotContain(value, $"the planted value must not appear in {where}");
        }
    }

    private static void AssertNoSecret(string where, string text)
    {
        foreach (var value in SecretValues)
        {
            text.Should().NotContain(value, $"the secret must not appear in {where}");
        }
    }

    private static void Flush(WebApplicationFactory<Program> host) =>
        host.Services.GetRequiredService<TracerProvider>().ForceFlush().Should().BeTrue();

    private static List<Activity> Snapshot(List<Activity> spans)
    {
        lock (spans)
        {
            return [.. spans];
        }
    }

    private static string Describe(List<Activity> spans)
    {
        var text = new StringBuilder();
        foreach (var span in Snapshot(spans))
        {
            text.Append(span.DisplayName).Append(' ').Append(span.StatusDescription).Append('\n');
            foreach (var tag in span.TagObjects)
            {
                text.Append(tag.Key).Append('=').Append(tag.Value).Append('\n');
            }

            foreach (var baggage in span.Baggage)
            {
                text.Append(baggage.Key).Append('=').Append(baggage.Value).Append('\n');
            }

            foreach (var evt in span.Events)
            {
                text.Append(evt.Name).Append('\n');
                foreach (var tag in evt.Tags)
                {
                    text.Append(tag.Key).Append('=').Append(tag.Value).Append('\n');
                }
            }
        }

        return text.ToString();
    }

    private static string Describe(List<LogRecord> logs)
    {
        var text = new StringBuilder();
        lock (logs)
        {
            foreach (var record in logs)
            {
                text.Append(record.CategoryName).Append(' ').Append(record.Body).Append(' ').Append(record.FormattedMessage).Append('\n');
                text.Append(record.Exception).Append('\n');
                foreach (var attribute in record.Attributes ?? [])
                {
                    text.Append(attribute.Key).Append('=').Append(attribute.Value).Append('\n');
                }

                record.ForEachScope(
                    static (scope, builder) =>
                    {
                        foreach (var item in scope)
                        {
                            builder.Append(item.Key).Append('=').Append(item.Value).Append('\n');
                        }
                    },
                    text);
            }
        }

        return text.ToString();
    }

    private WebApplicationFactory<Program> CreateHost(
        List<LogRecord>? logs = null, List<Activity>? spans = null, string? environment = null, FakeIdentity? identity = null)
    {
        return api.Factory.WithWebHostBuilder(builder =>
        {
            if (environment is not null)
            {
                builder.UseEnvironment(environment);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IStartupFilter, HttpFilter>();
                services.AddSingleton<IStartupFilter, OutboundFilter>();
                services.AddSingleton<IStartupFilter, DbFilter>();
                services.AddSingleton<IStartupFilter, PlantedFilter>();
                services.AddSingleton<IStartupFilter, AuthEndpointsStartupFilter>();
                if (identity is not null)
                {
                    FakeIdentity.Install(services, identity);
                }

                if (logs is not null)
                {
                    services.Configure<OpenTelemetryLoggerOptions>(o => o.AddInMemoryExporter(logs));
                }

                if (spans is not null)
                {
                    services.ConfigureOpenTelemetryTracerProvider(b => b.AddInMemoryExporter(spans));
                }
            });
        });
    }

    private sealed record PlantedBody(string DocumentNumber, decimal Amount, Guid TenantId);

    /// <summary>A request that carries all three sensitive values, as a real payment command would.</summary>
    private sealed record RecordPayment(string DocumentNumber, decimal Amount, Guid TenantId) : IRequest<Result>;

    /// <summary>Mapped after the Api pipeline (so inside the real exception handler); answers 200 to anything.</summary>
    private sealed class HttpFilter : IStartupFilter
    {
        public const string Path = "/__test/sensitive/http";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet(Path, () => Results.Ok()).AllowAnonymous());
        };
    }

    /// <summary>Calls <c>url?token=...</c> with an Authorization header from inside the request.</summary>
    private sealed class OutboundFilter : IStartupFilter
    {
        public const string Path = "/__test/sensitive/outbound";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet(Path, async (string url, IHttpClientFactory factory) =>
            {
                using var http = factory.CreateClient();
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{url}?token={SecretQueryValue}");
                request.Headers.TryAddWithoutValidation("Authorization", SecretAuthorization);
                request.Headers.TryAddWithoutValidation("Cookie", SecretCookie);
                using var _ = await http.SendAsync(request);
                return Results.Ok();
            }));
        };
    }

    /// <summary>Runs a real EF query whose filter values are the planted tenant id and a planted text.</summary>
    private sealed class DbFilter : IStartupFilter
    {
        public const string Path = "/__test/sensitive/db";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet(Path, async (CotejoDbContext db) =>
            {
                var tenantId = PlantedTenantId;
                var type = PlantedDocumentNumber;
                var count = await db.Set<OutboxMessage>()
                    .Where(m => m.TenantId == tenantId && m.Type == type)
                    .CountAsync();
                return Results.Ok(count);
            }));
        };
    }

    /// <summary>
    /// <c>POST prefix{ok|unexpected|throw}</c>: runs the real <see cref="LoggingTracingBehavior{TMessage, TResponse}"/>
    /// around a handler for <see cref="RecordPayment"/>, then maps the result at the edge. The handler's own error
    /// text is generic, as ADR-0010 requires; the values travel only in the request.
    /// </summary>
    private sealed class PlantedFilter : IStartupFilter
    {
        public const string PathPrefix = "/__test/sensitive/planted/";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapPost(
                PathPrefix + "{mode}",
                async (string mode, PlantedBody body, ILogger<LoggingTracingBehavior<RecordPayment, Result>> logger, ApplicationMetrics metrics, CancellationToken ct) =>
                {
                    var behavior = new LoggingTracingBehavior<RecordPayment, Result>(logger, metrics);
                    var result = await behavior.Handle(
                        new RecordPayment(body.DocumentNumber, body.Amount, body.TenantId),
                        (_, _) => mode switch
                        {
                            "unexpected" => ValueTask.FromResult(Result.Failure(Error.Unexpected("payment.broken", "Payment processing failed."))),
                            "throw" => throw new InvalidOperationException("Payment handler failed."),
                            _ => ValueTask.FromResult(Result.Success()),
                        },
                        ct);
                    return result.ToHttpResult();
                }));
        };
    }

    /// <summary>A real loopback Kestrel server (so the runtime HttpClient diagnostics handler runs).</summary>
    private sealed class CaptureServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private CaptureServer(WebApplication app, string url)
        {
            _app = app;
            Url = url;
        }

        public string Url { get; }

        public string? ReceivedAuthorization { get; private set; }

        public static async Task<CaptureServer> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            CaptureServer? server = null;
            app.MapGet("/capture", (HttpContext context) =>
            {
                server!.ReceivedAuthorization = context.Request.Headers.Authorization.FirstOrDefault();
                return Results.Ok();
            });
            await app.StartAsync();
            server = new CaptureServer(app, $"{app.Urls.First()}/capture");
            return server;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
