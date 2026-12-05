using System.Text;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Application.Abstractions.Telemetry;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Task #74, ADR-0010 section 10 (O7): classified values that reach a log parameter are erased. Every test runs
/// against the Production host, so it proves the registration in <c>Program.cs</c>, not a unit setup.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed partial class RedactionTests(ApiFixture api)
{
    private const string RawDocument = "529.982.247-25";
    private const string RawAmount = "7654321.89";
    private const string RawName = "Maria Souza Lima";
    private const string RawTenant = "d4c3b2a1-5e6f-4789-8abc-0123456789ab";

    [Fact]
    public void Redaction_is_active_in_the_Production_host()
    {
        using var host = CreateHost(out var logs);

        host.Services.GetRequiredService<IHostEnvironment>().IsProduction().Should().BeTrue();
        Log(host, logger => Messages.Registered(logger, RawDocument, RawAmount));
        var text = Describe(logs);
        text.Should().Contain("Registered", "the record was captured").And.Contain("Document=\n", "the parameter is present and erased").And.NotContain(RawDocument).And.NotContain(RawAmount);
    }

    [Fact]
    public void LoggerMessage_with_a_Personal_and_a_Financial_parameter_writes_neither_raw_value()
    {
        using var host = CreateHost(out var logs);

        Log(host, logger => Messages.Registered(logger, RawDocument, RawAmount));

        var text = Describe(logs);
        text.Should().Contain("Registered").And.Contain("Document=").And.Contain("Amount=");
        text.Should().NotContain(RawDocument).And.NotContain("52998224725").And.NotContain(RawAmount);
    }

    [Fact]
    public void LogProperties_erases_classified_properties_and_keeps_the_unclassified_ones()
    {
        using var host = CreateHost(out var logs);
        var customer = new Customer(RawName, RawTenant, "BRL", 3);

        Log(host, logger => Messages.CustomerSeen(logger, customer));

        var text = Describe(logs);
        text.Should().NotContain(RawName).And.NotContain(RawTenant);
        text.Should().Contain("customer.Currency=BRL").And.Contain("customer.Items=3");
        text.Should().Contain("customer.Name=").And.Contain("customer.TenantId=");
    }

    [Fact]
    public void Log_output_without_classified_values_is_unchanged()
    {
        using var host = CreateHost(out var logs);

        Log(host, logger => Messages.Plain(logger, "hello", 42));

        var text = Describe(logs);
        text.Should().Contain("Plain hello 42").And.Contain("Label=hello").And.Contain("Count=42");
    }

    [Fact]
    public void Development_host_also_erases_classified_values()
    {
        using var host = CreateHost(out var logs, Environments.Development);

        Log(host, logger => Messages.Registered(logger, RawDocument, RawAmount));

        Describe(logs).Should().Contain("Registered").And.Contain("Document=\n").And.NotContain(RawDocument).And.NotContain(RawAmount);
    }

    // ---- helpers

    private WebApplicationFactory<Program> CreateHost(out List<string> logs, string environment = "Production")
    {
        var captured = new List<string>();
        logs = captured;
        return api.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(new CaptureProvider(captured)));
        });
    }

    private static void Log(WebApplicationFactory<Program> host, Action<ILogger> write)
    {
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Cotejo.Tests.Redaction");
        write(logger);
    }

    private static string Describe(List<string> logs)
    {
        lock (logs)
        {
            return string.Join('\n', logs);
        }
    }

    /// <summary>Formats each record while the logging call runs, because the redacted values are only valid then.</summary>
    private sealed class CaptureProvider(List<string> sink) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => categoryName == "Cotejo.Tests.Redaction" ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = new StringBuilder(formatter(state, exception)).Append('\n');
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (var pair in pairs)
                {
                    text.Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
                }
            }

            lock (sink)
            {
                sink.Add(text.ToString());
            }
        }

        public void Dispose()
        {
        }
    }

    private static partial class Messages
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Registered {Document} {Amount}")]
        public static partial void Registered(ILogger logger, [Personal] string document, [Financial] string amount);

        [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Customer seen")]
        public static partial void CustomerSeen(ILogger logger, [LogProperties] Customer customer);

        [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Plain {Label} {Count}")]
        public static partial void Plain(ILogger logger, string label, int count);
    }

    public sealed record Customer([property: Personal] string Name, [property: Financial] string TenantId, string Currency, int Items);
}
