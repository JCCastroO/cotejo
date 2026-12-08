namespace Cotejo.Application.Tenancy.Onboarding;

/// <summary>
/// What the identity provider needs to create the first <c>tenant-admin</c> of a new tenant (ADR-0014 sections 5
/// and 7). The e-mail and names are Personal (ADR-0010): they go to the identity provider only, so
/// <see cref="ToString"/> prints nothing but the type name.
/// </summary>
/// <param name="TenantId">The tenant id Cotejo generated; set once as the user's <c>tenant_id</c> and never changed.</param>
/// <param name="OnboardingId">The onboarding request id; marks the user as created by this onboarding.</param>
/// <param name="Email">The admin e-mail, also the username; compared lower-case.</param>
/// <param name="FirstName">The admin first name.</param>
/// <param name="LastName">The admin last name.</param>
public sealed record TenantAdminRequest(Guid TenantId, Guid OnboardingId, string Email, string FirstName, string LastName)
{
    /// <inheritdoc />
    public override string ToString() => nameof(TenantAdminRequest);
}
