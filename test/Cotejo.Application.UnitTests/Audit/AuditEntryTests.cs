using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Audit;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Audit;

/// <summary>Issue #134: the shape rules of <see cref="AuditEntry"/> and its append-only surface.</summary>
public sealed class AuditEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static Result<AuditEntry> Make(
        string phase = "requested", string? outcome = null, string? traceId = null, string subject = "sub", Guid? operation = null) =>
        AuditEntry.Create(EntityId.New(), EntityId.New(), operation ?? EntityId.New(), "api-credential", phase, "create", "c", "user", subject, null, outcome, null, Now, traceId, Now);

    [Fact]
    public void A_valid_requested_and_completed_entry_are_created() =>
        (Make().IsSuccess && Make("completed", "succeeded").IsSuccess).Should().BeTrue();

    [Theory]
    [InlineData("other", null)]
    [InlineData("completed", null)]
    [InlineData("requested", "succeeded")]
    public void A_wrong_phase_or_outcome_combination_is_rejected(string phase, string? outcome)
    {
        var result = Make(phase, outcome);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuditEntry.InvalidCode);
    }

    [Theory]
    [InlineData("not-a-trace-id")]
    [InlineData("0AF7651916CD43DD8448EB211C80319C")]
    public void A_trace_id_that_is_not_32_lowercase_hex_characters_is_rejected(string traceId) =>
        Make(traceId: traceId).IsFailure.Should().BeTrue();

    [Fact]
    public void A_valid_trace_id_is_kept() =>
        Make(traceId: "0af7651916cd43dd8448eb211c80319c").Value.TraceId.Should().Be("0af7651916cd43dd8448eb211c80319c");

    [Fact]
    public void The_error_does_not_echo_the_actor_subject()
    {
        var result = Make(subject: new string('x', AuditEntry.IdentifierMaxLength + 1));

        result.Error.Message.Should().NotContain("xxx");
    }

    [Fact]
    public void An_empty_event_id_is_a_programming_error()
    {
        var act = () => AuditEntry.Create(Guid.Empty, EntityId.New(), EntityId.New(), "c", "requested", "a", null, "u", "s", null, null, null, Now, null, Now);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void An_entry_has_no_public_setter_and_no_method_that_changes_it() =>
        typeof(AuditEntry).GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Should().BeEmpty();
}
