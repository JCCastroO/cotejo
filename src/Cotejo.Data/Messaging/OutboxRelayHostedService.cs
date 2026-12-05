using Cotejo.Application.Abstractions.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Runs the <see cref="IOutboxRelay"/> in the background (ADR-0008 section 3, task #34). Registered by
/// <see cref="DependencyInjection.AddOutboxRelay"/> only when <see cref="OutboxRelayOptions.Enabled"/> is set.
/// </summary>
/// <remarks>
/// <para>
/// The first tick runs at start, then one every <see cref="OutboxRelayOptions.PollingInterval"/> on a
/// <see cref="PeriodicTimer"/> (driven by the injected <see cref="TimeProvider"/>). A tick that outlasts the
/// interval delays the next one; ticks never overlap.
/// </para>
/// <para>
/// Each tick creates a DI scope of its own, resolves <see cref="IOutboxRelay"/> from it and claims batches
/// until one is not full (fewer than <see cref="OutboxRelayOptions.BatchSize"/> messages), so a backlog
/// drains without waiting for the next tick. A tick that throws is logged and the next tick runs as usual.
/// </para>
/// <para>
/// Stopping the host cancels the running batch: messages not yet marked processed stay pending and are
/// delivered later (at least once, ADR-0008 section 4). Cancellation on stop is not an error.
/// </para>
/// </remarks>
public sealed partial class OutboxRelayHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxRelayOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxRelayHostedService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        LogStarted(settings.PollingInterval, settings.BatchSize);

        try
        {
            using var timer = new PeriodicTimer(settings.PollingInterval, timeProvider);
            do
            {
                await RunTickAsync(settings.BatchSize, stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping. A provider may surface the cancellation as another exception type.
            if (exception is not OperationCanceledException)
            {
                LogCancelledWith(exception);
            }
        }

        LogStopped();
    }

    private async Task RunTickAsync(int batchSize, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var relay = scope.ServiceProvider.GetRequiredService<IOutboxRelay>();

            int claimed;
            do
            {
                claimed = await relay.ProcessBatchAsync(stoppingToken).ConfigureAwait(false);
            }
            while (claimed >= batchSize && !stoppingToken.IsCancellationRequested);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            LogTickFailed(exception);
        }
    }

    [LoggerMessage(
        EventId = DataLogEvents.OutboxRelayStarted,
        Level = LogLevel.Information,
        Message = "Outbox relay started: polling every {PollingInterval}, batches of {BatchSize}")]
    private partial void LogStarted(TimeSpan pollingInterval, int batchSize);

    [LoggerMessage(EventId = DataLogEvents.OutboxRelayStopped, Level = LogLevel.Information, Message = "Outbox relay stopped")]
    private partial void LogStopped();

    [LoggerMessage(
        EventId = DataLogEvents.OutboxRelayCancelledWith,
        Level = LogLevel.Debug,
        Message = "Outbox relay batch ended with an exception while the host was stopping")]
    private partial void LogCancelledWith(Exception exception);

    [LoggerMessage(
        EventId = DataLogEvents.OutboxRelayTickFailed,
        Level = LogLevel.Error,
        Message = "Outbox relay tick failed; the next tick retries")]
    private partial void LogTickFailed(Exception exception);
}
