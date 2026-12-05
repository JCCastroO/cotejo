using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #33: a failed delivery is retried with backoff (<c>attempts</c>, <c>last_error</c>,
/// <c>next_attempt_at</c>) and dead-lettered (<c>dead_at</c>) at the configured max attempts.
/// </summary>
/// <remarks>
/// The default host clock is frozen at <see cref="RelayTestHost.ClockNow"/> (year 2000), so
/// <c>next_attempt_at = clock + backoff</c> is still in the database's past and a failed message is due
/// again on the next batch: tests can drive retries without waiting.
/// </remarks>
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgresOutboxRelayRetryTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "outbox_retry");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public void Retry_defaults_are_10_attempts_with_a_5_second_base_and_a_15_minute_cap()
    {
        var options = new OutboxRelayOptions();

        options.MaxAttempts.Should().Be(10);
        options.BaseRetryDelay.Should().Be(TimeSpan.FromSeconds(5));
        options.MaxRetryDelay.Should().Be(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task A_failed_delivery_increments_attempts_records_the_exception_and_schedules_the_next_attempt_with_backoff()
    {
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(settings)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>());
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        var first = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        first.Attempts.Should().Be(1);
        first.ProcessedAt.Should().BeNull();
        first.DeadAt.Should().BeNull();
        first.NextAttemptAt.Should().Be(RelayTestHost.ClockNow + TimeSpan.FromSeconds(5), "backoff(1) is the 5 s base delay");
        first.LastError.Should()
            .Contain(ThrowingChargeHandler.Name)
            .And.Contain(typeof(RelayTestHandlerException).FullName!)
            .And.Contain(ThrowingChargeSettings.DefaultMessage);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        var second = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        second.Attempts.Should().Be(2);
        second.ProcessedAt.Should().BeNull();
        second.DeadAt.Should().BeNull();
        second.NextAttemptAt.Should().Be(RelayTestHost.ClockNow + TimeSpan.FromSeconds(10), "backoff(2) doubles the base delay");
    }

    [Fact]
    public async Task Last_error_is_truncated_to_2000_characters()
    {
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" }, Message = new string('x', 5_000) };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(settings)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>());
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);

        var state = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        state.LastError.Should().HaveLength(PostgresOutboxRelay.MaxLastErrorLength);
        state.LastError.Should().StartWith($"{ThrowingChargeHandler.Name}: {typeof(RelayTestHandlerException).FullName}: xxx");
        PostgresOutboxRelay.MaxLastErrorLength.Should().Be(2000);
    }

    [Fact]
    public async Task A_failed_message_is_not_claimed_again_before_its_backoff_elapses()
    {
        // A clock close to real time (a minute behind, so the enqueued row is due for the database's now()
        // even with a little clock skew) and a 10-minute backoff that puts the retry well in the future.
        // Whole seconds: timestamptz keeps microseconds, DateTimeOffset ticks are 100 ns.
        var utcNow = DateTimeOffset.UtcNow;
        var clockNow = new DateTimeOffset(utcNow.Ticks - (utcNow.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero).AddMinutes(-1);
        var backoff = TimeSpan.FromMinutes(10);
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(
            services => services
                .AddSingleton(journal)
                .AddSingleton(settings)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>(),
            clock: new FixedTimeProvider(clockNow),
            baseRetryDelay: backoff);
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0, "next_attempt_at is now + backoff(1), in the future");

        journal.Deliveries.Should().HaveCount(1);
        var state = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        state.NextAttemptAt.Should().Be(clockNow + backoff);
        state.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task At_the_max_attempts_the_message_is_dead_lettered_and_never_claimed_again()
    {
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(
            services => services
                .AddSingleton(journal)
                .AddSingleton(settings)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>(),
            maxAttempts: 3);
        var evt = NewEvent("ch_fail");
        await host.EnqueueAsync([evt]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);
        (await _database.ReadOutboxStatesAsync()).Single().DeadAt.Should().BeNull("2 attempts are below the max of 3");
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        var dead = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        dead.Attempts.Should().Be(3);
        dead.DeadAt.Should().Be(RelayTestHost.ClockNow);
        dead.ProcessedAt.Should().BeNull();
        dead.LastError.Should().Contain(typeof(RelayTestHandlerException).FullName!);
        host.Logs.Entries.Should().Contain(entry =>
            entry.Category == typeof(PostgresOutboxRelay).FullName
            && entry.Level == LogLevel.Error
            && entry.Message.Contains(evt.EventId.ToString(), StringComparison.Ordinal)
            && entry.Message.Contains("dead-lettered", StringComparison.Ordinal));

        settings.FailingChargeIds.Clear();
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0, "a dead message is never claimed again");
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0);
        journal.Deliveries.Should().HaveCount(3);
        (await _database.ReadOutboxStatesAsync()).Single().ProcessedAt.Should().BeNull();
    }

    [Fact]
    public async Task One_failing_message_does_not_stop_the_rest_of_the_batch()
    {
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(settings)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>());
        RelayTestChargeRecorded before = NewEvent("ch_ok_1"), failing = NewEvent("ch_fail"), after = NewEvent("ch_ok_2");
        await host.EnqueueAsync([before, failing, after]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(3);

        journal.EventsOf(ThrowingChargeHandler.Name).Should().BeEquivalentTo([before, failing, after]);
        var states = await _database.ReadOutboxStatesAsync();
        var failed = states.Single(state => state.Id == failing.EventId);
        failed.ProcessedAt.Should().BeNull();
        failed.Attempts.Should().Be(1);
        failed.LastError.Should().NotBeNullOrEmpty();
        states.Where(state => state.Id != failing.EventId).Should().HaveCount(2).And.OnlyContain(state =>
            state.ProcessedAt == RelayTestHost.ClockNow && state.Attempts == 0 && state.LastError == null && state.DeadAt == null);
    }

    [Theory]
    [InlineData("nul")]
    [InlineData("lone-high-surrogate")]
    [InlineData("lone-low-surrogate")]
    [InlineData("reversed-pair")]
    [InlineData("valid-pair-and-nul")]
    public async Task An_error_with_text_PostgreSQL_rejects_is_cleaned_and_does_not_roll_back_the_batch(string caseName)
    {
        // Built from char codes here: xUnit would mangle lone surrogates while serializing theory data.
        const char Nul = (char)0x0000, Replacement = (char)0xFFFD, High = (char)0xD83D, Low = (char)0xDE00;
        var (message, expected) = caseName switch
        {
            "nul" => ($"before{Nul}after", $"before{Replacement}after"),
            "lone-high-surrogate" => ($"lone {High} high", $"lone {Replacement} high"),
            "lone-low-surrogate" => ($"lone {Low} low", $"lone {Replacement} low"),
            "reversed-pair" => ($"reversed {Low}{High} pair", $"reversed {Replacement}{Replacement} pair"),
            "valid-pair-and-nul" => ($"pair {High}{Low} kept{Nul}", $"pair {High}{Low} kept{Replacement}"),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, null),
        };
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" }, Message = message };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(settings)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>());
        RelayTestChargeRecorded good = NewEvent("ch_ok"), failing = NewEvent("ch_fail");
        await host.EnqueueAsync([good, failing]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(2);

        var states = await _database.ReadOutboxStatesAsync();
        var failed = states.Single(state => state.Id == failing.EventId);
        failed.Attempts.Should().Be(1);
        failed.ProcessedAt.Should().BeNull();
        failed.LastError.Should().Be($"{ThrowingChargeHandler.Name}: {typeof(RelayTestHandlerException).FullName}: {expected}");
        states.Single(state => state.Id == good.EventId).ProcessedAt.Should().Be(RelayTestHost.ClockNow);
    }

    [Fact]
    public async Task Truncation_does_not_leave_half_of_a_surrogate_pair()
    {
        var journal = new DeliveryJournal();
        var prefix = $"{ThrowingChargeHandler.Name}: {typeof(RelayTestHandlerException).FullName}: ";
        // The pair starts at the last character kept: cutting at 2000 would leave its high half alone.
        var message = new string('x', PostgresOutboxRelay.MaxLastErrorLength - prefix.Length - 1) + (char)0xD83D + "" + (char)0xDE00 + "tail";
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" }, Message = message };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(settings)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>());
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);

        var state = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        state.LastError.Should().HaveLength(PostgresOutboxRelay.MaxLastErrorLength - 1);
        state.LastError.Should().EndWith("x");
    }

    [Fact]
    public async Task Next_attempt_at_uses_the_capped_backoff()
    {
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(
            services => services
                .AddSingleton(journal)
                .AddSingleton(settings)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>(),
            maxRetryDelay: TimeSpan.FromSeconds(8));
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        (await _database.ReadOutboxStatesAsync()).Single().NextAttemptAt.Should().Be(RelayTestHost.ClockNow + TimeSpan.FromSeconds(5));

        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        (await _database.ReadOutboxStatesAsync()).Single().NextAttemptAt.Should().Be(
            RelayTestHost.ClockNow + TimeSpan.FromSeconds(8), "backoff(2) would be 10 s but the cap is 8 s");

        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        var state = (await _database.ReadOutboxStatesAsync()).Single();
        state.Attempts.Should().Be(3);
        state.NextAttemptAt.Should().Be(RelayTestHost.ClockNow + TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task With_max_attempts_1_the_first_failure_dead_letters_the_message()
    {
        var journal = new DeliveryJournal();
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(
            services => services
                .AddSingleton(journal)
                .AddSingleton(settings)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>(),
            maxAttempts: 1);
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        var dead = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        dead.Attempts.Should().Be(1);
        dead.DeadAt.Should().Be(RelayTestHost.ClockNow);
        dead.ProcessedAt.Should().BeNull();
        dead.LastError.Should().Contain(typeof(RelayTestHandlerException).FullName!);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0);
        journal.Deliveries.Should().HaveCount(1);
    }

    private RelayTestHost CreateHost(
        Action<IServiceCollection>? configureServices = null,
        int? maxAttempts = null,
        TimeProvider? clock = null,
        TimeSpan? baseRetryDelay = null,
        TimeSpan? maxRetryDelay = null) =>
        RelayTestHost.Create(
            _database.ConnectionString,
            configureServices,
            maxAttempts: maxAttempts,
            clock: clock,
            baseRetryDelay: baseRetryDelay,
            maxRetryDelay: maxRetryDelay);

    private static RelayTestChargeRecorded NewEvent(string chargeId) => RelayTestEvents.NewChargeRecorded(chargeId, 1m);
}
