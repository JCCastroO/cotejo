namespace Cotejo.Application.Tenancy.Platform;

/// <summary>
/// A completed onboarding: the tenant is Active and its admin was invited. The endpoint maps it to 201 with
/// <c>status = active</c> and <c>adminInvitation = sent</c>; <see cref="Replayed"/> adds the header
/// <c>Idempotent-Replayed: true</c> (ADR-0014 sections 5 and 7).
/// </summary>
/// <param name="TenantId">The new tenant.</param>
/// <param name="Replayed"><see langword="true"/> when a retry with the same key got the recorded result.</param>
public sealed record OnboardTenantResult(Guid TenantId, bool Replayed);
