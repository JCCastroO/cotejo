using System.Diagnostics.Metrics;

namespace Cotejo.Data.IntegrationTests.Infrastructure;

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
