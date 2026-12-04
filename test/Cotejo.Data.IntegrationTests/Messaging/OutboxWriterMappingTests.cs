using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #29: how <see cref="OutboxWriter"/> maps an event onto an <see cref="OutboxMessage"/>. Enqueue
/// only adds to the change tracker, so these tests need no database (the connection string points
/// nowhere and is never opened).
/// </summary>
public sealed class OutboxWriterMappingTests : IDisposable
{
    private const string UnusedConnectionString = "Host=localhost;Port=1;Database=unused;Username=u;Password=p";

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 30, 15, 123, TimeSpan.Zero);

    private readonly IntegrationEventRegistry _registry = TestOutboxEvents.CreateRegistry();
    private readonly CotejoDbContext _context = new(new DbContextOptionsBuilder<CotejoDbContext>()
        .UseNpgsql(UnusedConnectionString, CotejoDbContextOptions.ConfigureNpgsql)
        .Options);

    public void Dispose() => _context.Dispose();

    [Fact]
    public void Enqueue_adds_one_message_mapped_from_the_event_and_the_registry()
    {
        var evt = NewEvent();
        var aggregateId = EntityId.New();
        var expected = _registry.Serialize(evt);

        CreateWriter().Enqueue(evt, "Charge", aggregateId);

        var entry = _context.ChangeTracker.Entries<OutboxMessage>().Should().ContainSingle().Subject;
        entry.State.Should().Be(EntityState.Added);
        var message = entry.Entity;
        message.Type.Should().Be(TestOutboxEvents.ChargeRecordedName);
        message.Type.Should().Be(expected.Type);
        message.Payload.Should().Be(expected.Payload);
        message.TenantId.Should().Be(evt.TenantId);
        message.AggregateType.Should().Be("Charge");
        message.AggregateId.Should().Be(aggregateId);
        message.CreatedAt.Should().Be(Now);
        message.NextAttemptAt.Should().Be(Now);
        message.CreatedAt.Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void Enqueue_uses_the_event_id_as_the_message_id()
    {
        var first = NewEvent();
        var second = NewEvent();
        var writer = CreateWriter();

        writer.Enqueue(first, "Charge", EntityId.New());
        writer.Enqueue(second, "Charge", EntityId.New());

        _context.ChangeTracker.Entries<OutboxMessage>().Select(entry => entry.Entity.Id)
            .Should().BeEquivalentTo([first.EventId, second.EventId]);
    }

    [Fact]
    public void Enqueue_of_the_same_event_twice_in_one_unit_of_work_throws_and_keeps_one_message()
    {
        var evt = NewEvent();
        var writer = CreateWriter();
        writer.Enqueue(evt, "Charge", EntityId.New());

        var act = () => writer.Enqueue(evt, "Charge", EntityId.New());

        // The writer rejects it before Add, so the unit of work stays usable.
        act.Should().Throw<InvalidOperationException>().WithMessage("*already enqueued in this unit of work*");
        SingleMessage().Id.Should().Be(evt.EventId);
    }

    [Fact]
    public void Enqueue_does_not_open_a_connection_or_save()
    {
        CreateWriter().Enqueue(NewEvent(), "Charge", EntityId.New());

        _context.Database.GetDbConnection().State.Should().Be(System.Data.ConnectionState.Closed);
        _context.ChangeTracker.Entries().Should().OnlyContain(entry => entry.State == EntityState.Added);
    }

    [Fact]
    public void Enqueue_stores_the_W3C_id_of_the_current_activity_as_traceparent()
    {
        using var activity = new Activity("outbox-writer-test");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();

        CreateWriter().Enqueue(NewEvent(), "Charge", EntityId.New());

        SingleMessage().TraceParent.Should().Be(activity.Id).And.MatchRegex("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$");
    }

    [Fact]
    public void Enqueue_stores_no_traceparent_for_a_hierarchical_activity()
    {
        using var activity = new Activity("outbox-writer-test");
        activity.SetIdFormat(ActivityIdFormat.Hierarchical);
        activity.Start();
        Activity.Current!.IdFormat.Should().Be(ActivityIdFormat.Hierarchical);

        CreateWriter().Enqueue(NewEvent(), "Charge", EntityId.New());

        SingleMessage().TraceParent.Should().BeNull();
    }

    [Fact]
    public void Enqueue_stores_no_traceparent_without_a_current_activity()
    {
        Activity.Current = null;

        CreateWriter().Enqueue(NewEvent(), "Charge", EntityId.New());

        SingleMessage().TraceParent.Should().BeNull();
    }

    [Fact]
    public void Enqueue_of_an_unregistered_event_throws_and_adds_nothing()
    {
        var act = () => CreateWriter().Enqueue(new UnregisteredEvent(EntityId.New(), Now, EntityId.New()), "Charge", EntityId.New());

        act.Should().Throw<InvalidOperationException>();
        _context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public void Enqueue_rejects_null_arguments()
    {
        var writer = CreateWriter();

        ((Action)(() => writer.Enqueue(null!, "Charge", EntityId.New()))).Should().Throw<ArgumentNullException>();
        ((Action)(() => writer.Enqueue(NewEvent(), " ", EntityId.New()))).Should().Throw<ArgumentException>();
        _context.ChangeTracker.Entries().Should().BeEmpty();
    }

    private OutboxMessage SingleMessage() =>
        _context.ChangeTracker.Entries<OutboxMessage>().Should().ContainSingle().Subject.Entity;

    private OutboxWriter CreateWriter() => new(_context, _registry, new FixedTimeProvider(Now));

    private static OutboxWriterTestChargeRecorded NewEvent() =>
        new(EntityId.New(), Now.AddMinutes(-1), EntityId.New(), "ch_42", 10m);

    private sealed record UnregisteredEvent(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId) : IIntegrationEvent;
}
