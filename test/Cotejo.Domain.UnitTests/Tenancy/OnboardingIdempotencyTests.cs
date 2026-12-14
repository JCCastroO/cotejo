using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Domain.UnitTests.Tenancy;

/// <summary>Issue #143, ADR-0014 section 5: the retry table for an onboarding call with a stored Idempotency-Key.</summary>
public class OnboardingIdempotencyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    private static readonly Cnpj ValidCnpj = Cnpj.Create("11222333000181").Value;

    private static readonly OnboardingRequestHash Hash = HashOf("Acme Ltda");
    private static readonly OnboardingRequestHash OtherHash = HashOf("Other Ltda");

    private static OnboardingRequestHash HashOf(string legalName) =>
        OnboardingRequestHash.Compute(legalName, ValidCnpj, "admin@acme.test", "Ana", "Silva");

    private static OnboardingRequest Pending(OnboardingRequestHash? hash = null) =>
        OnboardingRequest.Start(EntityId.New(), "cotejo-backoffice-ops", "key-1", hash ?? Hash, EntityId.New(), Now, Lease).Value;

    private static OnboardingRequest Completed()
    {
        var request = Pending();
        request.Complete(Now.AddSeconds(5)).IsSuccess.Should().BeTrue();
        return request;
    }

    private static OnboardingRequest Rejected()
    {
        var request = Pending();
        request.Reject("onboarding.cnpj_taken", Now.AddSeconds(5)).IsSuccess.Should().BeTrue();
        return request;
    }

    [Fact]
    public void No_stored_request_is_new()
    {
        OnboardingIdempotency.Decide(null, Hash, Now).Outcome.Should().Be(OnboardingIdempotencyOutcome.New);
    }

    [Fact]
    public void Completed_with_the_same_hash_is_a_replay()
    {
        var decision = OnboardingIdempotency.Decide(Completed(), Hash, Now.AddHours(1));

        decision.Outcome.Should().Be(OnboardingIdempotencyOutcome.Replay);
        decision.Error.Should().BeNull();
    }

    [Fact]
    public void Rejected_with_the_same_hash_is_a_replay()
    {
        OnboardingIdempotency.Decide(Rejected(), Hash, Now.AddHours(1)).Outcome
            .Should().Be(OnboardingIdempotencyOutcome.Replay);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Completed")]
    [InlineData("Rejected")]
    public void A_different_hash_is_key_reused_in_every_status(string status)
    {
        var request = status switch
        {
            "Completed" => Completed(),
            "Rejected" => Rejected(),
            _ => Pending(),
        };

        var decision = OnboardingIdempotency.Decide(request, OtherHash, Now.AddSeconds(1));

        decision.Outcome.Should().Be(OnboardingIdempotencyOutcome.KeyReused);
        decision.Error.Should().NotBeNull();
        decision.Error!.Code.Should().Be("onboarding.idempotency_key_reused");
        decision.Error.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public void Pending_with_a_live_lease_is_in_progress_with_the_time_left()
    {
        var decision = OnboardingIdempotency.Decide(Pending(), Hash, Now.AddSeconds(45));

        decision.Outcome.Should().Be(OnboardingIdempotencyOutcome.InProgress);
        decision.Error!.Code.Should().Be("onboarding.in_progress");
        decision.Error.Kind.Should().Be(ErrorKind.Conflict);
        decision.RetryAfter.Should().Be(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void Pending_with_an_expired_lease_is_resumed_and_the_lease_instant_itself_is_expired()
    {
        OnboardingIdempotency.Decide(Pending(), Hash, Now + Lease + TimeSpan.FromSeconds(1)).Outcome
            .Should().Be(OnboardingIdempotencyOutcome.Resume);
        OnboardingIdempotency.Decide(Pending(), Hash, Now + Lease).Outcome
            .Should().Be(OnboardingIdempotencyOutcome.Resume);
    }
}
