using System.Diagnostics.Metrics;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Task #63: ServiceDefaults exports every <c>Cotejo.*</c> meter (wildcard, so it references no Cotejo project, ADR-0004)
/// and nothing else that is custom.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class MeterExportTests(ApiFixture api)
{
    [Fact]
    public void Cotejo_meter_is_exported()
    {
        var exported = new List<Metric>();
        using var factory = CreateFactory(exported);
        using var provider = factory.Services.GetRequiredService<MeterProvider>();

        using var meter = new Meter($"Cotejo.Test.{Guid.NewGuid():N}");
        var counter = meter.CreateCounter<long>("cotejo.test.count");
        counter.Add(3);
        provider.ForceFlush().Should().BeTrue();

        var metric = exported.Should().ContainSingle(m => m.MeterName == meter.Name).Subject;
        var sum = 0L;
        foreach (var point in metric.GetMetricPoints())
        {
            sum += point.GetSumLong();
        }

        sum.Should().Be(3);
    }

    [Fact]
    public void Other_meter_is_not_exported()
    {
        var exported = new List<Metric>();
        using var factory = CreateFactory(exported);
        using var provider = factory.Services.GetRequiredService<MeterProvider>();

        using var meter = new Meter($"Other.X.{Guid.NewGuid():N}");
        meter.CreateCounter<long>("other.count").Add(1);
        provider.ForceFlush().Should().BeTrue();

        exported.Should().NotContain(m => m.MeterName == meter.Name);
    }

    private WebApplicationFactory<Program> CreateFactory(List<Metric> exported) =>
        api.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureOpenTelemetryMeterProvider(b => b.AddInMemoryExporter(exported))));
}
