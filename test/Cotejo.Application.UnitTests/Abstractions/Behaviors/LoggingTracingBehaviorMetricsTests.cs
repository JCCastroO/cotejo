using System.Diagnostics.Metrics;
using Cotejo.Application.Abstractions.Behaviors;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Ledger.BehaviorFixtures;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Application.UnitTests.Abstractions.Behaviors;

/// <remarks>Uses SampleQuery so its activities never reach the SampleCommand listener of the sibling test class.</remarks>
/// <summary>ADR-0010 section 8: the request duration histogram recorded by the logging/tracing behaviour.</summary>
public sealed class LoggingTracingBehaviorMetricsTests : IDisposable
{
    private const string PlantedErrorCode = "planted.error.code";
    private const string PlantedRequestValue = "planted-cpf-123.456.789-00";

    private readonly ServiceProvider _provider = new ServiceCollection().AddTestMetrics().BuildServiceProvider();
    private readonly MetricCollector<double> _durations;
    private readonly LoggingTracingBehavior<SampleQuery, Result<SampleDto>> _behavior;

    public LoggingTracingBehaviorMetricsTests()
    {
        var factory = _provider.GetRequiredService<IMeterFactory>();
        _durations = new MetricCollector<double>(
            factory, ApplicationTelemetry.MeterName, ApplicationTelemetry.RequestDurationInstrumentName);
        _behavior = new LoggingTracingBehavior<SampleQuery, Result<SampleDto>>(
            new FakeLogger<LoggingTracingBehavior<SampleQuery, Result<SampleDto>>>(), new ApplicationMetrics(factory));
    }

    public void Dispose() => _provider.Dispose();

    private ValueTask<Result<SampleDto>> RunAsync(Func<ValueTask<Result<SampleDto>>> handler) =>
        _behavior.Handle(new SampleQuery(PlantedRequestValue), (_, _) => handler(), CancellationToken.None);

    [Fact]
    public async Task Meter_AndInstrument_HaveTheAdrNameUnitAndType()
    {
        await RunAsync(() => ValueTask.FromResult(Result<SampleDto>.Success(new SampleDto("x"))));

        var instrument = _durations.Instrument;
        instrument.Should().NotBeNull();
        instrument!.Meter.Name.Should().Be("Cotejo.Application");
        instrument.Name.Should().Be("cotejo.application.request.duration");
        instrument.Unit.Should().Be("s");
        instrument.Should().BeOfType<Histogram<double>>();
        ApplicationTelemetry.MeterName.Should().Be("Cotejo.Application");
    }

    [Fact]
    public async Task Success_RecordsOneMeasurement_WithoutErrorKindTag()
    {
        await RunAsync(() => ValueTask.FromResult(Result<SampleDto>.Success(new SampleDto("x"))));

        var measurement = _durations.GetMeasurementSnapshot().Should().ContainSingle().Subject;
        measurement.Value.Should().BeGreaterThanOrEqualTo(0);
        measurement.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["cotejo.request.name"] = "SampleQuery",
            ["cotejo.module"] = "ledger",
            ["cotejo.request.outcome"] = "success",
        });
    }

    [Theory]
    [InlineData(ErrorKind.Validation)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.Unexpected)]
    public async Task Failure_RecordsOutcomeFailure_AndTheErrorKind(ErrorKind kind)
    {
        await RunAsync(() => ValueTask.FromResult(Result<SampleDto>.Failure(new Error(PlantedErrorCode, "planted message", kind))));

        var measurement = _durations.GetMeasurementSnapshot().Should().ContainSingle().Subject;
        measurement.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["cotejo.request.name"] = "SampleQuery",
            ["cotejo.module"] = "ledger",
            ["cotejo.request.outcome"] = "failure",
            ["cotejo.error.kind"] = kind.ToString(),
        });
    }

    [Fact]
    public async Task Exception_RecordsOutcomeException_WithoutErrorKind_AndRethrows()
    {
        var act = () => RunAsync(() => ValueTask.FromException<Result<SampleDto>>(new InvalidOperationException("planted exception")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => act().AsTask());
        var measurement = _durations.GetMeasurementSnapshot().Should().ContainSingle().Subject;
        measurement.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["cotejo.request.name"] = "SampleQuery",
            ["cotejo.module"] = "ledger",
            ["cotejo.request.outcome"] = "exception",
        });
    }

    [Fact]
    public async Task Cancelled_RecordsOutcomeCancelled_WithoutErrorKind_AndRethrows()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = async () => await _behavior.Handle(
            new SampleQuery(PlantedRequestValue),
            (_, _) => ValueTask.FromException<Result<SampleDto>>(new OperationCanceledException(cts.Token)),
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var measurement = _durations.GetMeasurementSnapshot().Should().ContainSingle().Subject;
        measurement.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["cotejo.request.name"] = "SampleQuery",
            ["cotejo.module"] = "ledger",
            ["cotejo.request.outcome"] = "cancelled",
        });
    }

    [Fact]
    public async Task Tags_NeverCarryErrorCodesIdsMessagesOrRequestValues()
    {
        await RunAsync(() => ValueTask.FromResult(Result<SampleDto>.Failure(Error.Conflict(PlantedErrorCode, "planted message"))));
        await RunAsync(() => ValueTask.FromResult(Result<SampleDto>.Success(new SampleDto("x"))));

        var measurements = _durations.GetMeasurementSnapshot();
        measurements.Should().HaveCount(2, "the histogram count is the request rate; there is no separate counter");
        var tags = measurements.SelectMany(m => m.Tags).ToList();
        tags.Select(t => t.Key).Distinct().Should().BeSubsetOf(
            ["cotejo.request.name", "cotejo.module", "cotejo.request.outcome", "cotejo.error.kind"]);
        tags.Select(t => t.Value?.ToString()).Should().NotContain(
            v => v!.Contains("planted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnlyOneInstrumentIsPublished_ThereIsNoSeparateCounter()
    {
        var instruments = new List<string>();
        using var factory = new TestMeterFactory();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == ApplicationTelemetry.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    instruments.Add(instrument.Name);
                }
            },
        };
        listener.Start();
        _ = new ApplicationMetrics(factory);

        instruments.Should().Equal("cotejo.application.request.duration");
    }
}
