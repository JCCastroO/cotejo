using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Domain.UnitTests.Tenancy;

/// <summary>Issue #143, ADR-0014 section 5: the onboarding request record and its request hash.</summary>
public class OnboardingRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly Cnpj ValidCnpj = Cnpj.Create("11222333000181").Value;
    private static readonly OnboardingRequestHash Hash =
        OnboardingRequestHash.Compute("Acme", ValidCnpj, "a@b.test", "Ana", "Silva");

    private static OnboardingRequest NewRequest() =>
        OnboardingRequest.Start(EntityId.New(), "cotejo-backoffice-ops", "key-1", Hash, EntityId.New(), Now, TimeSpan.FromSeconds(60)).Value;

    [Fact]
    public void Start_creates_a_pending_request_holding_the_lease()
    {
        var request = NewRequest();

        request.Status.Should().Be(OnboardingRequestStatus.Pending);
        request.LeaseUntil.Should().Be(Now.AddSeconds(60));
        request.CreatedAt.Should().Be(Now);
        request.CompletedAt.Should().BeNull();
        request.InviteSentAt.Should().BeNull();
        request.KeycloakUserId.Should().BeNull();
        request.LastErrorCode.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has\ttab")]
    [InlineData("café")]
    public void Start_rejects_a_key_that_is_empty_or_not_printable_ascii(string? key)
    {
        var result = OnboardingRequest.Start(EntityId.New(), "client", key, Hash, EntityId.New(), Now, TimeSpan.FromSeconds(60));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(OnboardingRequest.KeyInvalidCode);
        result.Error.Kind.Should().Be(ErrorKind.Validation);
    }

    [Fact]
    public void Start_accepts_a_key_of_64_characters_and_rejects_65()
    {
        OnboardingRequest.Start(EntityId.New(), "client", new string('k', 64), Hash, EntityId.New(), Now, TimeSpan.FromSeconds(60))
            .IsSuccess.Should().BeTrue();
        OnboardingRequest.Start(EntityId.New(), "client", new string('k', 65), Hash, EntityId.New(), Now, TimeSpan.FromSeconds(60))
            .IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Start_requires_a_caller_client_id()
    {
        OnboardingRequest.Start(EntityId.New(), " ", "key", Hash, EntityId.New(), Now, TimeSpan.FromSeconds(60))
            .Error.Code.Should().Be(OnboardingRequest.CallerInvalidCode);
    }

    [Fact]
    public void Complete_releases_the_lease_and_a_finished_request_cannot_change_again()
    {
        var request = NewRequest();

        request.Complete(Now.AddSeconds(3)).IsSuccess.Should().BeTrue();

        request.Status.Should().Be(OnboardingRequestStatus.Completed);
        request.CompletedAt.Should().Be(Now.AddSeconds(3));
        request.LeaseUntil.Should().BeNull();
        request.Complete(Now).Error.Code.Should().Be(OnboardingRequest.InvalidTransitionCode);
        request.Reject("x.y", Now).Error.Kind.Should().Be(ErrorKind.Conflict);
        request.MarkInviteSent(Now).IsFailure.Should().BeTrue();
        request.RecordKeycloakUser("kc").IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Reject_keeps_the_error_code_and_releases_the_lease()
    {
        var request = NewRequest();

        request.Reject("onboarding.cnpj_taken", Now.AddSeconds(1)).IsSuccess.Should().BeTrue();

        request.Status.Should().Be(OnboardingRequestStatus.Rejected);
        request.LastErrorCode.Should().Be("onboarding.cnpj_taken");
        request.LeaseUntil.Should().BeNull();
        request.Complete(Now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Progress_markers_are_recorded_and_the_first_invite_instant_is_kept()
    {
        var request = NewRequest();

        request.RecordKeycloakUser("kc-user-1").IsSuccess.Should().BeTrue();
        request.MarkInviteSent(Now.AddSeconds(2)).IsSuccess.Should().BeTrue();
        request.MarkInviteSent(Now.AddSeconds(9)).IsSuccess.Should().BeTrue();

        request.KeycloakUserId.Should().Be("kc-user-1");
        request.InviteSentAt.Should().Be(Now.AddSeconds(2));
        request.Status.Should().Be(OnboardingRequestStatus.Pending);
    }

    [Fact]
    public void Hash_is_64_lower_case_hex_and_normalizes_the_five_fields()
    {
        var canonical = OnboardingRequestHash.Compute("Acme Ltda", ValidCnpj, "ana@acme.test", "Ana", "Silva");
        var untidy = OnboardingRequestHash.Compute("  Acme Ltda ", Cnpj.Create("11.222.333/0001-81").Value, " ANA@Acme.TEST ", " Ana", "Silva ");

        canonical.Value.Should().MatchRegex("^[0-9a-f]{64}$");
        untidy.Should().Be(canonical);
    }

    [Theory]
    [InlineData("Other", "ana@acme.test", "Ana", "Silva")]
    [InlineData("Acme Ltda", "bob@acme.test", "Ana", "Silva")]
    [InlineData("Acme Ltda", "ana@acme.test", "Anna", "Silva")]
    [InlineData("Acme Ltda", "ana@acme.test", "Ana", "Souza")]
    public void Hash_changes_when_any_field_changes(string legalName, string email, string first, string last)
    {
        var baseline = OnboardingRequestHash.Compute("Acme Ltda", ValidCnpj, "ana@acme.test", "Ana", "Silva");

        OnboardingRequestHash.Compute(legalName, ValidCnpj, email, first, last).Should().NotBe(baseline);
    }

    [Fact]
    public void Hash_changes_with_the_cnpj_and_does_not_confuse_field_boundaries()
    {
        var other = Cnpj.Create("11444777000161").Value;

        OnboardingRequestHash.Compute("A", ValidCnpj, "e", "f", "l").Should()
            .NotBe(OnboardingRequestHash.Compute("A", other, "e", "f", "l"));
        OnboardingRequestHash.Compute("ab", ValidCnpj, "c", "f", "l").Should()
            .NotBe(OnboardingRequestHash.Compute("a", ValidCnpj, "bc", "f", "l"));
    }

    [Fact]
    public void Hash_round_trips_from_its_stored_value_and_rejects_malformed_values()
    {
        OnboardingRequestHash.FromStored(Hash.Value).Value.Should().Be(Hash);
        OnboardingRequestHash.FromStored("abc").IsFailure.Should().BeTrue();
        OnboardingRequestHash.FromStored(new string('G', 64)).IsFailure.Should().BeTrue();
        OnboardingRequestHash.FromStored(null).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Hash_never_prints_its_value()
    {
        Hash.ToString().Should().NotContain(Hash.Value);
    }
}
