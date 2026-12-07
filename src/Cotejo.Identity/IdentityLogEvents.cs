namespace Cotejo.Identity;

/// <summary>
/// Event ids of <c>Cotejo.Identity</c> log messages, kept in one place so duplicates are visible in review
/// (ADR-0010 section 3 and ADR-0013 section 4: range 6000-6999). Provisioner token 6000-6099.
/// </summary>
internal static class IdentityLogEvents
{
    public const int ProvisionerTokenAcquired = 6000;

    public const int ProvisionerTokenRequestFailed = 6001;

    public const int ProvisionerTokenResponseInvalid = 6002;
}
