using System.Text.Json;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Application.Reconciliation.IntegrationEvents;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging;

/// <summary>
/// Issue #27: payload serialization through <see cref="IntegrationEventRegistry"/> (ADR-0008 sections
/// 6 and 8): the outbox stores the event name in <c>type</c> and the System.Text.Json payload in
/// <c>payload</c>.
/// </summary>
public sealed class IntegrationEventSerializationTests
{
    private const string ChargeRecorded = "ledger.charge-recorded.v1";
    private const string RunCompleted = "reconciliation.run-completed.v1";

    private static readonly TestChargeRecorded SampleCharge = new(
        Guid.Parse("01938a5e-7c1b-7d2e-8f00-0123456789ab"),
        new DateTimeOffset(2026, 12, 4, 13, 45, 30, 123, TimeSpan.Zero).AddTicks(4567),
        Guid.Parse("01938a5e-7c1b-7d2e-8f00-ba9876543210"),
        "ch_42",
        1234.56m);

    private static IntegrationEventRegistry CreateRegistry()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<TestChargeRecorded>(ChargeRecorded);
        registry.Register<TestRunCompleted>(RunCompleted);
        return registry;
    }

    [Fact]
    public void Round_trip_gives_an_equal_value()
    {
        var registry = CreateRegistry();

        var serialized = registry.Serialize(SampleCharge);
        var result = registry.Deserialize(serialized.Type, serialized.Payload);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<TestChargeRecorded>().Which.Should().Be(SampleCharge);
    }

    [Fact]
    public void Round_trip_works_for_every_registered_event_type()
    {
        var registry = CreateRegistry();
        var run = new TestRunCompleted(Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid());

        var serialized = registry.Serialize(run);
        var result = registry.Deserialize(serialized.Type, serialized.Payload);

        serialized.Type.Should().Be(RunCompleted);
        result.Value.Should().Be(run);
    }

    [Fact]
    public void Serialized_type_is_the_registered_name_without_any_CLR_namespace()
    {
        var registry = CreateRegistry();

        var serialized = registry.Serialize(SampleCharge);

        serialized.Type.Should().Be(ChargeRecorded);
        serialized.Type.Should().NotContain(typeof(TestChargeRecorded).Namespace!)
            .And.NotContain(nameof(TestChargeRecorded))
            .And.NotContain("Cotejo");
        serialized.Payload.Should().NotContain("Cotejo")
            .And.NotContain(nameof(TestChargeRecorded))
            .And.NotContain("$type");
    }

    [Fact]
    public void Serialize_writes_the_event_members_as_a_plain_json_object()
    {
        var registry = CreateRegistry();

        var serialized = registry.Serialize(SampleCharge);

        using var document = JsonDocument.Parse(serialized.Payload);
        document.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().BeEquivalentTo("eventId", "occurredAt", "tenantId", "chargeId", "amount");
    }

    [Fact]
    public void OccurredAt_round_trips_with_offset_zero()
    {
        var registry = CreateRegistry();
        var brasilia = TimeSpan.FromHours(-3);
        var occurredAt = new DateTimeOffset(2026, 12, 4, 10, 45, 30, brasilia);
        var charge = SampleCharge with { OccurredAt = occurredAt };

        var serialized = registry.Serialize(charge);
        var result = registry.Deserialize(serialized.Type, serialized.Payload);

        using var document = JsonDocument.Parse(serialized.Payload);
        document.RootElement.GetProperty("occurredAt").GetString().Should().EndWith("+00:00");
        var roundTripped = result.Value.Should().BeOfType<TestChargeRecorded>().Subject.OccurredAt;
        roundTripped.Offset.Should().Be(TimeSpan.Zero);
        roundTripped.UtcDateTime.Should().Be(occurredAt.UtcDateTime);
        roundTripped.ToString("O").Should().Be("2026-12-04T13:45:30.0000000+00:00");
    }

    [Fact]
    public void OccurredAt_written_with_another_offset_is_read_back_with_offset_zero()
    {
        var registry = CreateRegistry();
        var payload = """
            {"eventId":"01938a5e-7c1b-7d2e-8f00-0123456789ab","occurredAt":"2026-12-04T10:45:30-03:00",
             "tenantId":"01938a5e-7c1b-7d2e-8f00-ba9876543210"}
            """;

        var result = registry.Deserialize(RunCompleted, payload);

        var occurredAt = result.Value.OccurredAt;
        occurredAt.Offset.Should().Be(TimeSpan.Zero);
        occurredAt.Should().Be(new DateTimeOffset(2026, 12, 4, 13, 45, 30, TimeSpan.Zero));
    }

    [Fact]
    public void Serializer_options_are_one_shared_read_only_instance()
    {
        var options = IntegrationEventRegistry.SerializerOptions;

        options.Should().BeSameAs(IntegrationEventRegistry.SerializerOptions);
        options.IsReadOnly.Should().BeTrue("a caller must not change how every payload is written");
    }

    [Fact]
    public void Serialize_uses_the_shared_options()
    {
        var registry = CreateRegistry();

        var serialized = registry.Serialize(SampleCharge);

        serialized.Payload.Should().Be(
            JsonSerializer.Serialize(SampleCharge, IntegrationEventRegistry.SerializerOptions));
    }

    [Fact]
    public void Deserialize_of_an_unknown_name_returns_an_UnknownType_failure()
    {
        var registry = CreateRegistry();

        var result = registry.Deserialize("ledger.charge-refunded.v1", "{}");

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        result.Error.Code.Should().Be("IntegrationEvents.UnknownType");
        result.Error.Message.Should().Contain("ledger.charge-refunded.v1");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("{\"eventId\":\"not-a-guid\",\"occurredAt\":\"2026-12-04T13:45:30+00:00\",\"tenantId\":\"01938a5e-7c1b-7d2e-8f00-ba9876543210\"}")]
    [InlineData("{\"eventId\":\"01938a5e-7c1b-7d2e-8f00-0123456789ab\",\"occurredAt\":\"yesterday\",\"tenantId\":\"01938a5e-7c1b-7d2e-8f00-ba9876543210\"}")]
    [InlineData("{\"eventId\":\"01938a5e-7c1b-7d2e-8f00-0123456789ab\",\"occurredAt\":\"2026-12-04T13:45:30+00:00\"}")]
    public void Deserialize_of_an_undeserializable_payload_returns_a_failure_not_an_exception(string payload)
    {
        var registry = CreateRegistry();

        Result<IIntegrationEvent>? result = null;
        var deserialize = () => result = registry.Deserialize(RunCompleted, payload);

        deserialize.Should().NotThrow();
        result!.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        result.Error.Code.Should().Be("IntegrationEvents.InvalidPayload");
        result.Error.Message.Should().Contain(RunCompleted);
    }

    [Fact]
    public void Deserialize_of_a_payload_with_a_missing_reference_member_returns_a_failure()
    {
        var registry = CreateRegistry();
        var payload = """
            {"eventId":"01938a5e-7c1b-7d2e-8f00-0123456789ab","occurredAt":"2026-12-04T13:45:30+00:00",
             "tenantId":"01938a5e-7c1b-7d2e-8f00-ba9876543210","amount":10}
            """;

        var result = registry.Deserialize(ChargeRecorded, payload);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("IntegrationEvents.InvalidPayload");
    }

    [Fact]
    public void Deserialize_ignores_members_it_does_not_know_so_adding_an_optional_member_is_not_breaking()
    {
        var registry = CreateRegistry();
        var payload = """
            {"eventId":"01938a5e-7c1b-7d2e-8f00-0123456789ab","occurredAt":"2026-12-04T13:45:30+00:00",
             "tenantId":"01938a5e-7c1b-7d2e-8f00-ba9876543210","addedLater":"x"}
            """;

        var result = registry.Deserialize(RunCompleted, payload);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Serialize_of_an_unregistered_event_type_fails_fast()
    {
        var registry = new IntegrationEventRegistry();

        var serialize = () => registry.Serialize(SampleCharge);

        serialize.Should().Throw<InvalidOperationException>().WithMessage("*TestChargeRecorded*not registered*");
    }
}
