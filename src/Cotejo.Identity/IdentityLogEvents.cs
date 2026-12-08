namespace Cotejo.Identity;

/// <summary>
/// Event ids of <c>Cotejo.Identity</c> log messages, kept in one place so duplicates are visible in review
/// (ADR-0010 section 3 and ADR-0013 section 4: range 6000-6999). Provisioner token 6000-6099, client management 6100-6199, tenant admin provisioning 6200-6299.
/// </summary>
internal static class IdentityLogEvents
{
    public const int ProvisionerTokenAcquired = 6000;

    public const int ProvisionerTokenRequestFailed = 6001;

    public const int ProvisionerTokenResponseInvalid = 6002;

    public const int AdminClientNotConfigured = 6003;

    // Client management (Admin API) 6100-6199.
    public const int AdminApiTransportFailed = 6100;

    public const int AdminApiUnexpectedStatus = 6101;

    public const int CreateOutcomeUnknown = 6102;

    public const int CreateRecovered = 6103;

    // Tenant admin provisioning (onboarding) 6200-6299.
    public const int AdminCreateOutcomeUnknown = 6200;

    public const int AdminCreateRecovered = 6201;

    public const int AdminAdopted = 6202;
}
