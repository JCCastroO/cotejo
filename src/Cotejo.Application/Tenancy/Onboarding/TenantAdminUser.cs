namespace Cotejo.Application.Tenancy.Onboarding;

/// <summary>
/// A tenant admin user as the identity provider holds it. The id is the identity provider's user id (Personal,
/// ADR-0010), so <see cref="ToString"/> prints nothing but the type name.
/// </summary>
/// <param name="UserId">The identity provider's user id.</param>
/// <param name="TenantId">The user's <c>tenant_id</c>, <see langword="null"/> when absent or malformed.</param>
/// <param name="OnboardingId">The user's <c>cotejo.onboarding_id</c>, <see langword="null"/> when absent or malformed.</param>
/// <param name="EmailVerified">Whether the admin verified the e-mail address, that is, used the invite link.</param>
public sealed record TenantAdminUser(string UserId, Guid? TenantId, Guid? OnboardingId, bool EmailVerified = false)
{
    /// <inheritdoc />
    public override string ToString() => nameof(TenantAdminUser);
}
