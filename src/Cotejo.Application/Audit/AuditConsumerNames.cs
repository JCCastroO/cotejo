namespace Cotejo.Application.Audit;

/// <summary>
/// The stable consumer names of the Audit module. The idempotency guard persists them, so they never change with the
/// class names (ADR-0008 section 4).
/// </summary>
public static class AuditConsumerNames
{
    /// <summary>Consumes the API credential operation events (ADR-0013 section 7).</summary>
    public const string CredentialOperations = "audit.credential-operations";

    /// <summary>Consumes the tenant onboarding events (ADR-0014 section 8).</summary>
    public const string TenantOnboarding = "audit.tenant-onboarding";
}
