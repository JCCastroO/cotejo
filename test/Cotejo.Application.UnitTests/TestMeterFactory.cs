using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests;

/// <summary>Minimal <see cref="IMeterFactory"/> whose meters are scoped to the instance, so tests stay isolated.</summary>
public sealed class TestMeterFactory : IMeterFactory
{
    private readonly List<Meter> _meters = [];

    public Meter Create(MeterOptions options)
    {
        var meter = new Meter(options.Name, options.Version, options.Tags, scope: this);
        lock (_meters)
        {
            _meters.Add(meter);
        }

        return meter;
    }

    public void Dispose()
    {
        lock (_meters)
        {
            foreach (var meter in _meters)
            {
                meter.Dispose();
            }

            _meters.Clear();
        }
    }
}

public static class TestMeterFactoryExtensions
{
    /// <summary>Registers a <see cref="TestMeterFactory"/>, standing in for the host's <c>AddMetrics()</c>.</summary>
    public static IServiceCollection AddTestMetrics(this IServiceCollection services) =>
        services.AddSingleton<IMeterFactory, TestMeterFactory>();
}
