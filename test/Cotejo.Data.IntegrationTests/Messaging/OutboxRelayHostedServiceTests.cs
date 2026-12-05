using System.Collections.Concurrent;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #34: <see cref="OutboxRelayHostedService"/> runs the relay on a <see cref="PeriodicTimer"/>, one DI
/// scope per tick, and is registered by <c>AddOutboxRelay()</c> only when <c>Outbox:Relay:Enabled</c> is
/// <see langword="true"/>. The relay is a fake here, so these tests need no Docker.
/// </summary>
public sealed class OutboxRelayHostedServiceTests
{
    private const string ConnectionString = "Host=localhost;Port=5432;Database=cotejo;Username=cotejo;Password=not-a-secret";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Relay_is_disabled_by_default_and_polls_every_second()
    {
        var options = new OutboxRelayOptions();

        options.Enabled.Should().BeFalse();
        options.PollingInterval.Should().Be(TimeSpan.FromSeconds(1));
        OutboxRelayOptions.DefaultPollingInterval.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void AddOutboxRelay_registers_no_hosted_service_unless_enabled(string? enabled)
    {
        var builder = CreateBuilder(enabled is null ? [] : new() { ["Outbox:Relay:Enabled"] = enabled });
        builder.AddData();

        var returned = builder.AddOutboxRelay();

        returned.Should().BeSameAs(builder);
        builder.Services.Should().NotContain(descriptor => descriptor.ImplementationType == typeof(OutboxRelayHostedService));
    }

    [Fact]
    public void AddOutboxRelay_registers_the_hosted_service_when_enabled()
    {
        var builder = CreateBuilder(new() { ["Outbox:Relay:Enabled"] = "true" });
        builder.AddData();

        builder.AddOutboxRelay();

        using var provider = builder.Services.BuildServiceProvider();
        provider.GetServices<IHostedService>().OfType<OutboxRelayHostedService>().Should().ContainSingle();
    }

    [Fact]
    public void AddOutboxRelay_registers_the_hosted_service_once_when_called_twice()
    {
        var builder = CreateBuilder(new() { ["Outbox:Relay:Enabled"] = "true" });
        builder.AddData();

        builder.AddOutboxRelay();
        builder.AddOutboxRelay();

        using var provider = builder.Services.BuildServiceProvider();
        provider.GetServices<IHostedService>().OfType<OutboxRelayHostedService>().Should().ContainSingle();
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:01")]
    public void A_non_positive_polling_interval_fails_validation(string interval)
    {
        var builder = CreateBuilder(new() { ["Outbox:Relay:PollingInterval"] = interval });
        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        var resolve = () => provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>().WithMessage("*PollingInterval*");
    }

    [Fact]
    public async Task Each_tick_resolves_the_relay_from_a_new_scope_and_runs_it()
    {
        var calls = new RelayCalls();
        using var host = BuildHost(calls, interval: "00:00:00.050");

        await host.StartAsync();
        await calls.WaitForAsync(3);
        await host.StopAsync();

        var observed = calls.Calls.ToList();
        observed.Should().HaveCountGreaterThanOrEqualTo(3);
        observed.Select(call => call.RelayInstance).Should().OnlyHaveUniqueItems("the scoped relay is resolved in a new scope per tick");
        // Every scope is disposed: the earlier ones when their tick ended, the last one at the latest on stop.
        observed.Should().OnlyContain(call => call.RelayInstance.Disposed, "each tick's scope is disposed when the tick ends");
    }

    [Fact]
    public async Task A_full_batch_is_followed_by_another_in_the_same_tick()
    {
        var calls = new RelayCalls();
        calls.Results.Enqueue(2); // batch size 2: full, so the tick drains another batch
        calls.Results.Enqueue(1); // not full: the tick ends
        using var host = BuildHost(calls, interval: "01:00:00", batchSize: 2);

        await host.StartAsync();
        await calls.WaitForAsync(2);
        await Task.Delay(200);
        await host.StopAsync();

        calls.Calls.Should().HaveCount(2, "the first tick runs at start, the next one only after an hour");
        calls.Calls.Select(call => call.RelayInstance).Distinct().Should().ContainSingle("both batches belong to the same tick and scope");
    }

    [Fact]
    public async Task A_failing_tick_is_logged_and_the_next_tick_still_runs()
    {
        var calls = new RelayCalls();
        calls.Failures.Enqueue(new InvalidOperationException("database is down"));
        var logs = new ListLoggerProvider();
        using var host = BuildHost(calls, interval: "00:00:00.050", logs: logs);

        await host.StartAsync();
        await calls.WaitForAsync(2);
        await host.StopAsync();

        logs.Entries.Should().Contain(entry =>
            entry.Category == typeof(OutboxRelayHostedService).FullName
            && entry.Level == LogLevel.Error
            && entry.Exception is InvalidOperationException
            && entry.Exception.Message == "database is down");
    }

    [Fact]
    public async Task Stopping_the_host_cancels_a_running_batch_cleanly()
    {
        var calls = new RelayCalls { BlockUntilCancelled = true };
        var logs = new ListLoggerProvider();
        using var host = BuildHost(calls, interval: "00:00:00.050", logs: logs);
        var service = host.Services.GetServices<IHostedService>().OfType<OutboxRelayHostedService>().Single();

        await host.StartAsync();
        await calls.WaitForAsync(1);
        var stop = () => host.StopAsync();

        await stop.Should().CompleteWithinAsync(WaitTimeout);
        service.ExecuteTask.Should().NotBeNull();
        service.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue("cancellation on stop is not an error");
        calls.ObservedCancellation.Should().BeTrue();
        logs.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Error);
    }

    private static HostApplicationBuilder CreateBuilder(Dictionary<string, string?> settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        settings[$"ConnectionStrings:{DependencyInjection.ConnectionName}"] = ConnectionString;
        builder.Configuration.AddInMemoryCollection(settings);
        return builder;
    }

    private static IHost BuildHost(RelayCalls calls, string interval, int? batchSize = null, ListLoggerProvider? logs = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Outbox:Relay:Enabled"] = "true",
            ["Outbox:Relay:PollingInterval"] = interval,
        };
        if (batchSize is not null)
        {
            settings["Outbox:Relay:BatchSize"] = batchSize.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var builder = CreateBuilder(settings);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.AddData();
        builder.Services.AddSingleton(calls);
        builder.Services.AddScoped<IOutboxRelay, RecordingRelay>();
        builder.AddOutboxRelay();
        return builder.Build();
    }

    private sealed record RelayCall(RecordingRelay RelayInstance);

    private sealed class RelayCalls
    {
        private readonly ConcurrentQueue<RelayCall> _calls = new();

        public ConcurrentQueue<int> Results { get; } = new();

        public ConcurrentQueue<Exception> Failures { get; } = new();

        public bool BlockUntilCancelled { get; init; }

        public volatile bool ObservedCancellation;

        public IReadOnlyList<RelayCall> Calls => [.. _calls];

        public void Record(RecordingRelay relay) => _calls.Enqueue(new RelayCall(relay));

        public async Task WaitForAsync(int count)
        {
            using var timeout = new CancellationTokenSource(WaitTimeout);
            while (_calls.Count < count)
            {
                await Task.Delay(10, timeout.Token);
            }
        }
    }

    /// <summary>A scoped fake relay: records each call and whether its scope was disposed.</summary>
    private sealed class RecordingRelay(RelayCalls calls) : IOutboxRelay, IDisposable
    {
        public volatile bool Disposed;

        public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
        {
            calls.Record(this);
            if (calls.Failures.TryDequeue(out var failure))
            {
                throw failure;
            }

            if (calls.BlockUntilCancelled)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    calls.ObservedCancellation = true;
                    throw;
                }
            }

            return calls.Results.TryDequeue(out var claimed) ? claimed : 0;
        }

        public void Dispose() => Disposed = true;
    }
}
