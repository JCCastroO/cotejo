using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Cotejo.Application.Abstractions.Telemetry;

/// <summary>
/// Owns the <c>Cotejo.Application</c> meter (ADR-0010 sections 6 and 8). The meter comes from
/// <see cref="IMeterFactory"/>, so tests get isolated meters. Registered as a singleton so every closed
/// generic <c>LoggingTracingBehavior</c> shares one histogram. The count of the histogram is the request rate.
/// </summary>
public sealed class ApplicationMetrics
{
    private readonly Histogram<double> _requestDuration;

    public ApplicationMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        var meter = meterFactory.Create(ApplicationTelemetry.MeterName);
        _requestDuration = meter.CreateHistogram<double>(
            ApplicationTelemetry.RequestDurationInstrumentName,
            unit: "s",
            description: "Duration of application commands and queries.");
    }

    /// <summary>
    /// Records one request. Every tag value must come from a closed set: type name, module name, outcome
    /// (<c>success</c>, <c>failure</c>, <c>exception</c>) and <c>ErrorKind</c> name. Never ids, amounts,
    /// <c>Error.Code</c> or messages. <paramref name="errorKind"/> is omitted (null) unless the result failed.
    /// </summary>
    public void RecordRequestDuration(double seconds, string requestName, string module, string outcome, string? errorKind)
    {
        var tags = new TagList
        {
            { "cotejo.request.name", requestName },
            { "cotejo.module", module },
            { "cotejo.request.outcome", outcome },
        };
        if (errorKind is not null)
        {
            tags.Add("cotejo.error.kind", errorKind);
        }

        _requestDuration.Record(seconds, tags);
    }
}
