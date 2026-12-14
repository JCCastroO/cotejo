using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy.Onboarding;

/// <summary>
/// Port to the identity provider for the first <c>tenant-admin</c> of a tenant (ADR-0014 sections 5 to 7).
/// Implemented by <c>Cotejo.Identity</c> with the <c>cotejo-onboarding</c> client. Every outcome is a
/// <see cref="Result{T}"/>; no identity-provider type crosses it. The adapter changes only users that carry the
/// request's <c>cotejo.onboarding_id</c>, never changes an existing user's <c>tenant_id</c>, and assigns no role
/// other than <c>tenant-admin</c>. Failures: <see cref="ErrorKind.Unavailable"/> when the provider cannot be
/// reached or the outcome stays unknown, <see cref="ErrorKind.Unexpected"/> otherwise. A step that fails is safe
/// to call again; unsafe HTTP calls are never retried inside the adapter.
/// </summary>
public interface ITenantAdminProvisioner
{
    /// <summary>Error code of <see cref="ErrorKind.Conflict"/> when another user already holds the e-mail.</summary>
    public const string AdminEmailTakenCode = "onboarding.admin_email_taken";

    /// <summary>
    /// Creates the user with the required actions <c>UPDATE_PASSWORD</c> and <c>VERIFY_EMAIL</c>, or adopts the one
    /// a previous attempt of the same onboarding created. When the e-mail belongs to a user whose
    /// <c>cotejo.onboarding_id</c> differs, the result is <see cref="ErrorKind.Conflict"/> with
    /// <see cref="AdminEmailTakenCode"/>.
    /// </summary>
    Task<Result<TenantAdminUser>> CreateOrAdoptAsync(TenantAdminRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Assigns the client role <c>cotejo-api.tenant-admin</c>. Repeating it has no further effect.
    /// <see cref="ErrorKind.NotFound"/> when the user is absent or was not created by <paramref name="onboardingId"/>.
    /// </summary>
    Task<Result> AssignTenantAdminRoleAsync(string userId, Guid onboardingId, CancellationToken cancellationToken);

    /// <summary>
    /// Sends the invite (set password and verify e-mail) through the identity provider; the link lives for
    /// <c>Onboarding:InviteLinkLifetime</c>. Each successful call sends one e-mail, so the caller records that it
    /// was sent and does not call again. <see cref="ErrorKind.NotFound"/> as for <see cref="AssignTenantAdminRoleAsync"/>.
    /// </summary>
    Task<Result> SendInviteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken);

    /// <summary>Reads the user (resend invite checks <see cref="TenantAdminUser.EmailVerified"/>). <see cref="ErrorKind.NotFound"/> when absent.</summary>
    Task<Result<TenantAdminUser>> GetAsync(string userId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the user, when an onboarding is abandoned, only when it was created by
    /// <paramref name="onboardingId"/>. <see cref="ErrorKind.NotFound"/> when absent or not created by it.
    /// </summary>
    Task<Result> DeleteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken);
}
