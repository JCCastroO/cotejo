namespace Cotejo.Domain.Tenancy;

/// <summary>Lifecycle of an <see cref="OnboardingRequest"/> (ADR-0014 section 5).</summary>
public enum OnboardingRequestStatus
{
    /// <summary>Started and not finished; resumable once its lease has expired.</summary>
    Pending,

    /// <summary>Finished successfully; a retry with the same key and request replays the result.</summary>
    Completed,

    /// <summary>Finished with an error code (for example <c>onboarding.cnpj_taken</c>); a retry replays it.</summary>
    Rejected,
}
