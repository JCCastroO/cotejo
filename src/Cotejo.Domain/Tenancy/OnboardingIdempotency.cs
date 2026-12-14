using Cotejo.Domain.Results;

namespace Cotejo.Domain.Tenancy;

/// <summary>What to do with an onboarding call, given the stored request for its key (ADR-0014 section 5).</summary>
public enum OnboardingIdempotencyOutcome
{
    /// <summary>No stored request for the key: run the flow from the idempotency check on (CNPJ check next).</summary>
    New,

    /// <summary>Completed or Rejected with the same hash: return the recorded result or error.</summary>
    Replay,

    /// <summary>Pending with an expired lease and the same hash: take the lease and resume.</summary>
    Resume,

    /// <summary>Pending with a live lease and the same hash: 409 <c>onboarding.in_progress</c>.</summary>
    InProgress,

    /// <summary>The key was used with a different request: 409 <c>onboarding.idempotency_key_reused</c>.</summary>
    KeyReused,
}

/// <summary>The decision, with the error to return for <see cref="OnboardingIdempotencyOutcome.InProgress"/> and <see cref="OnboardingIdempotencyOutcome.KeyReused"/>.</summary>
/// <param name="Outcome">What to do.</param>
/// <param name="Error">The 409 error; <see langword="null"/> for the other outcomes.</param>
/// <param name="RetryAfter">For <see cref="OnboardingIdempotencyOutcome.InProgress"/>, the time left on the lease (for <c>Retry-After</c>).</param>
public sealed record OnboardingIdempotencyDecision(OnboardingIdempotencyOutcome Outcome, Error? Error = null, TimeSpan? RetryAfter = null);

/// <summary>The retry table of ADR-0014 section 5, as a pure function.</summary>
public static class OnboardingIdempotency
{
    /// <summary>Error code of a key reused with a different request.</summary>
    public const string KeyReusedCode = "onboarding.idempotency_key_reused";

    /// <summary>Error code of a request still being processed by a live lease.</summary>
    public const string InProgressCode = "onboarding.in_progress";

    /// <summary>
    /// Decides what to do with a call whose hash is <paramref name="requestHash"/>, given the stored request for the
    /// same caller and key (<see langword="null"/> when there is none). A different hash is always
    /// <see cref="OnboardingIdempotencyOutcome.KeyReused"/>, whatever the status.
    /// </summary>
    public static OnboardingIdempotencyDecision Decide(OnboardingRequest? existing, OnboardingRequestHash requestHash, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requestHash);

        if (existing is null)
        {
            return new OnboardingIdempotencyDecision(OnboardingIdempotencyOutcome.New);
        }

        if (existing.RequestHash != requestHash)
        {
            return new OnboardingIdempotencyDecision(
                OnboardingIdempotencyOutcome.KeyReused,
                Error.Conflict(KeyReusedCode, "The Idempotency-Key was already used with a different request."));
        }

        if (existing.Status != OnboardingRequestStatus.Pending)
        {
            return new OnboardingIdempotencyDecision(OnboardingIdempotencyOutcome.Replay);
        }

        if (existing.LeaseUntil is { } leaseUntil && leaseUntil > now)
        {
            return new OnboardingIdempotencyDecision(
                OnboardingIdempotencyOutcome.InProgress,
                Error.Conflict(InProgressCode, "The onboarding request is still being processed. Retry later."),
                leaseUntil - now);
        }

        return new OnboardingIdempotencyDecision(OnboardingIdempotencyOutcome.Resume);
    }
}
