using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>
/// One application instance for the relay tests, composed like the Api: <c>AddData()</c> (Aspire
/// pooled <see cref="CotejoDbContext"/> with retries, <see cref="IOutbox"/>, <see cref="IOutboxRelay"/>)
/// plus the dispatcher of <c>AddApplication()</c>, the test event and the handlers a test adds.
/// Two hosts on the same database behave like two Api instances: they share nothing but PostgreSQL.
/// The host is built, never started, so no hosted service runs.
/// </summary>
public sealed class RelayTestHost : IDisposable
{
    /// <summary>A clock well in the past, so messages it stamps are already due for the database's <c>now()</c>.</summary>
    public static readonly DateTimeOffset ClockNow = new(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly IHost _host;

    private RelayTestHost(IHost host, ListLoggerProvider logs)
    {
        _host = host;
        Logs = logs;
    }

    public IServiceProvider Services => _host.Services;

    public ListLoggerProvider Logs { get; }

    public IOutboxRelay Relay => Services.GetRequiredService<IOutboxRelay>();

    /// <param name="connectionString">The database, as <c>ConnectionStrings:cotejo</c>.</param>
    /// <param name="configureServices">Registers the test's handlers and singletons.</param>
    /// <param name="batchSize">Sets <c>Outbox:Relay:BatchSize</c>; <see langword="null"/> keeps the default.</param>
    /// <param name="maxAttempts">Sets <c>Outbox:Relay:MaxAttempts</c>; <see langword="null"/> keeps the default.</param>
    /// <param name="clock">The host's <see cref="TimeProvider"/>; <see langword="null"/> uses a clock frozen at <see cref="ClockNow"/>.</param>
    /// <param name="baseRetryDelay">Sets <c>Outbox:Relay:BaseRetryDelay</c> (at most the cap); <see langword="null"/> keeps the default.</param>
    /// <param name="maxRetryDelay">Sets <c>Outbox:Relay:MaxRetryDelay</c>, the backoff cap; <see langword="null"/> keeps the default 15 min.</param>
    public static RelayTestHost Create(
        string connectionString,
        Action<IServiceCollection>? configureServices = null,
        int? batchSize = null,
        int? maxAttempts = null,
        TimeProvider? clock = null,
        TimeSpan? baseRetryDelay = null,
        TimeSpan? maxRetryDelay = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        var settings = new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DependencyInjection.ConnectionName}"] = connectionString,
        };
        if (batchSize is not null)
        {
            settings[$"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BatchSize)}"] = batchSize.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (maxAttempts is not null)
        {
            settings[$"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.MaxAttempts)}"] = maxAttempts.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (baseRetryDelay is not null)
        {
            settings[$"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BaseRetryDelay)}"] = baseRetryDelay.Value.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
        }

        if (maxRetryDelay is not null)
        {
            settings[$"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.MaxRetryDelay)}"] = maxRetryDelay.Value.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
        }

        builder.Configuration.AddInMemoryCollection(settings);

        var logs = new ListLoggerProvider();
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(logs);

        builder.Services.AddSingleton<TimeProvider>(clock ?? new FixedTimeProvider(ClockNow));
        builder.AddData();
        builder.Services.AddIntegrationEventDispatcher();
        builder.Services.AddIntegrationEvent<RelayTestChargeRecorded>(RelayTestEvents.ChargeRecordedName);
        configureServices?.Invoke(builder.Services);

        return new RelayTestHost(builder.Build(), logs);
    }

    /// <summary>Writes the events to the outbox through <see cref="IOutbox"/> and commits them.</summary>
    public async Task EnqueueAsync(IEnumerable<IIntegrationEvent> events)
    {
        await using var scope = Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();
        foreach (var evt in events)
        {
            outbox.Enqueue(evt, "Charge", evt.EventId);
        }

        await scope.ServiceProvider.GetRequiredService<CotejoDbContext>().SaveChangesAsync();
    }

    /// <summary>Calls the relay until a batch claims nothing; returns the total claimed.</summary>
    public async Task<int> DrainAsync(CancellationToken cancellationToken = default)
    {
        var total = 0;
        int claimed;
        while ((claimed = await Relay.ProcessBatchAsync(cancellationToken)) > 0)
        {
            total += claimed;
        }

        return total;
    }

    public void Dispose() => _host.Dispose();
}
