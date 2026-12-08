namespace Cotejo.Identity;

/// <summary>Which Keycloak service-account client an Admin API token is requested for.</summary>
internal enum AdminClientKind
{
    /// <summary><c>cotejo-provisioner</c>: manages API credential clients (ADR-0011 section 5).</summary>
    Provisioner,

    /// <summary><c>cotejo-onboarding</c>: manages users only (ADR-0014 section 6).</summary>
    Onboarding,
}
